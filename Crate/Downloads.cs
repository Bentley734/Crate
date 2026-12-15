using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Crate
{
    internal sealed class DownloadItem
    {
        public Track Track;
        public string Playlist;
        public int Position;
        public string[] Folders;
    }

    internal sealed class DownloadQueue : IDisposable
    {
        sealed class Job
        {
            public readonly string Id = Guid.NewGuid().ToString("N");
            public string Title, Destination, Status = "queued", Current = "", Error = "";
            public int Total, Done, Existing, Failed;
            public double Fraction;
            public Queue<DownloadItem> Remaining;
            public Dictionary<string, int> PlaylistSizes;
            public Func<Track, Stream, Action<long>, CancellationToken, Task> Copy;
            public CancellationTokenSource Cancellation;
            public bool Active => Status == "queued" || Status == "running";
        }

        readonly object gate = new();
        readonly List<Job> jobs = new();
        Task worker = Task.CompletedTask;
        bool processing, closed;

        public event Action Changed;
        public bool Busy { get { lock (gate) return jobs.Any(j => j.Active); } }

        public object Snapshot()
        {
            lock (gate)
                return jobs.AsEnumerable().Reverse().Select(j => new
                {
                    id = j.Id, title = j.Title, destination = j.Destination, status = j.Status,
                    total = j.Total, done = j.Done, existing = j.Existing, failed = j.Failed,
                    current = j.Current, progress = (j.Done + j.Fraction) / j.Total, error = j.Error
                }).ToArray();
        }

        public string Enqueue(string title, string destination, List<DownloadItem> items,
                              Func<Track, Stream, Action<long>, CancellationToken, Task> copy)
        {
            if (items == null || items.Count == 0 || items.Any(i => i?.Track == null))
                throw new UserError("Select at least one track to download.");
            if (string.IsNullOrWhiteSpace(destination) || !Path.IsPathRooted(destination))
                throw new UserError("Choose a download folder.");
            var job = new Job
            {
                Title = title, Destination = Path.GetFullPath(destination), Total = items.Count,
                // Keep numbered filenames stable when several playlists are downloaded together.
                PlaylistSizes = items.Where(i => i.Playlist != null).GroupBy(i => i.Playlist)
                    .ToDictionary(g => g.Key, g => g.Max(i => i.Position)),
                Remaining = new Queue<DownloadItem>(items), Copy = copy ?? throw new ArgumentNullException(nameof(copy))
            };
            lock (gate)
            {
                if (closed) throw new ObjectDisposedException(nameof(DownloadQueue));
                jobs.Add(job);
                StartWorker();
            }
            Changed?.Invoke();
            return job.Id;
        }

        public void Retry(string id)
        {
            lock (gate)
            {
                var job = jobs.Find(j => j.Id == id);
                if (closed || job == null || job.Active || job.Remaining.Count == 0) return;
                job.Status = "queued";
                job.Error = "";
                job.Failed = 0;
                StartWorker();
            }
            Changed?.Invoke();
        }

        public void Cancel(string id)
        {
            CancellationTokenSource active;
            lock (gate)
            {
                var job = jobs.Find(j => j.Id == id);
                if (job == null || !job.Active) return;
                if (job.Status == "queued") job.Status = "canceled";
                active = job.Cancellation;
            }
            RequestCancellation(active);
            Changed?.Invoke();
        }

        static void RequestCancellation(CancellationTokenSource active)
        {
            // The worker may have finished since the lock was released.
            try { active?.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        public void ClearFinished()
        {
            lock (gate) jobs.RemoveAll(j => !j.Active);
            Changed?.Invoke();
        }

        public Task StopAsync()
        {
            CancellationTokenSource active;
            lock (gate)
            {
                closed = true;
                active = jobs.Find(j => j.Status == "running")?.Cancellation;
                foreach (var j in jobs.Where(j => j.Status != "running"))
                {
                    if (j.Status == "queued") j.Status = "canceled";
                    j.Copy = null;
                    j.Remaining.Clear();
                }
            }
            RequestCancellation(active);
            return worker;
        }

        public void Dispose() => _ = StopAsync();

        // Called with the lock held. The idle transition uses the same lock so no enqueue is missed.
        void StartWorker()
        {
            if (processing) return;
            processing = true;
            worker = Task.Run(Run);
        }

        async Task Run()
        {
            while (true)
            {
                Job job;
                using var cancellation = new CancellationTokenSource();
                lock (gate)
                {
                    job = jobs.Find(j => j.Status == "queued");
                    if (job == null) { processing = false; return; }
                    job.Status = "running";
                    job.Cancellation = cancellation;
                }
                Changed?.Invoke();
                var timer = Stopwatch.StartNew();
                // Failed items return to the end of the queue for the next manual retry.
                int count = job.Remaining.Count;
                for (int i = 0; i < count && !cancellation.IsCancellationRequested; i++)
                {
                    var item = job.Remaining.Peek();
                    try
                    {
                        int playlistSize = item.Playlist == null ? 0 : job.PlaylistSizes[item.Playlist];
                        var (directory, filename) = DownloadFiles.Prepare(job.Destination, item, playlistSize);
                        lock (gate) job.Current = filename;
                        if (i == 0 || timer.ElapsedMilliseconds >= 150)
                        {
                            Changed?.Invoke();
                            timer.Restart();
                        }
                        void Progress(long bytes)
                        {
                            if (item.Track.Size <= 0 || timer.ElapsedMilliseconds < 150) return;
                            lock (gate) job.Fraction = Math.Max(0, Math.Min(0.999, (double)bytes / item.Track.Size));
                            Changed?.Invoke();
                            timer.Restart();
                        }
                        bool existing = await DownloadFiles.Save(directory, filename, item.Track, job.Copy,
                            Progress, cancellation.Token).ConfigureAwait(false);
                        job.Remaining.Dequeue();
                        lock (gate)
                        {
                            job.Done++;
                            if (existing) job.Existing++;
                            job.Fraction = 0;
                        }
                    }
                    catch (Exception ex)
                    {
                        if (cancellation.IsCancellationRequested) break;
                        job.Remaining.Enqueue(job.Remaining.Dequeue());
                        lock (gate)
                        {
                            job.Fraction = 0;
                            job.Failed++;
                            if (job.Error.Length == 0)
                                job.Error = ex is UserError ? ex.Message :
                                    ex is IOException || ex is UnauthorizedAccessException
                                        ? "Check your download folder, free space and connection."
                                        : "The download failed. Check your Plex connection and retry.";
                        }
                    }
                }
                lock (gate)
                {
                    job.Status = job.Remaining.Count == 0 ? "completed" :
                        cancellation.IsCancellationRequested ? "canceled" : "failed";
                    job.Current = "";
                    job.Fraction = 0;
                    job.Cancellation = null;
                    if (closed || job.Remaining.Count == 0)
                    {
                        job.Copy = null;
                        job.Remaining.Clear();
                    }
                }
                Changed?.Invoke();
            }
        }
    }

    internal static class DownloadFiles
    {
        static readonly char[] Invalid = Path.GetInvalidFileNameChars();
        static readonly Regex Device = new(@"^(CON(IN\$|OUT\$)?|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³]) *(?:\.|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly HashSet<string> Audio = new(StringComparer.OrdinalIgnoreCase)
        {
            "mp3", "flac", "wav", "wave", "wma", "m4a", "m4b", "m4p", "mp4", "ogg", "oga", "oggflac",
            "opus", "aac", "alac", "aiff", "aif", "aifc", "ape", "wv", "mpc", "mp2", "mpa", "mka", "au",
            "dff", "dsf", "dts", "ac3", "eac3", "amr", "tta", "caf", "ra", "tak", "webm", "ofr", "spx"
        };

        static string Clean(string value, int limit)
        {
            var chars = (value ?? "").Take(limit).Select(c => Array.IndexOf(Invalid, c) < 0 ? c : '_').ToArray();
            if (chars.Length > 0 && char.IsHighSurrogate(chars[chars.Length - 1])) chars[chars.Length - 1] = '_';
            string result = new string(chars).TrimEnd(' ', '.');
            if (result.Length == 0) return "_";
            if (Device.IsMatch(result)) result = "_" + result.Substring(0, Math.Min(result.Length, limit - 1)).TrimEnd(' ', '.');
            return result;
        }

        static string First(params string[] values) => values.First(s => !string.IsNullOrWhiteSpace(s));

        public static (string directory, string filename) Prepare(string root, DownloadItem item, int playlistSize)
        {
            var track = item.Track;
            var parts = item.Playlist != null ? new[] { "Playlists", item.Playlist } :
                item.Folders ?? new[] { First(track.AlbumArtist, track.Artist, "Unknown artist"), First(track.Album, "Unknown album") };
            // Fit both the final path and the same-directory temporary file on legacy Windows.
            // Budget the shortest components first, leaving the most space for long names.
            int budget = 258 - root.Length - parts.Length - 32;
            if (budget < parts.Length) throw new UserError("Choose a shorter download folder path.");
            var names = new string[parts.Length];
            int remaining = parts.Length;
            foreach (int i in Enumerable.Range(0, parts.Length).OrderBy(i => parts[i]?.Length))
            {
                names[i] = Clean(parts[i], budget / remaining--);
                budget -= names[i].Length;
            }
            string directory = root;
            Directory.CreateDirectory(root);
            foreach (string name in names)
            {
                directory = Path.Combine(directory, name);
                if ((Directory.CreateDirectory(directory).Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new UserError("A download subfolder is a link. Choose a different destination.");
            }

            string original = (track.File ?? "").Replace('\\', '/').Split('/').Last();
            int dot = original.LastIndexOf('.');
            string ext = dot >= 0 ? original.Substring(dot + 1) : "";
            string stem = dot > 0 ? original.Substring(0, dot) : original;
            if (!Audio.Contains(ext)) ext = Audio.Contains(track.Extension) ? track.Extension : "audio";
            string prefix = item.Playlist == null ? "" : item.Position.ToString(CultureInfo.InvariantCulture)
                .PadLeft(Math.Max(2, playlistSize.ToString(CultureInfo.InvariantCulture).Length), '0') + " - ";
            string filename = Clean(prefix + First(stem, track.Title, "Track"), 258 - directory.Length - ext.Length - 2) + "." + ext;
            return (directory, filename);
        }

        public static async Task<bool> Save(string directory, string filename, Track track,
            Func<Track, Stream, Action<long>, CancellationToken, Task> copy, Action<long> progress, CancellationToken token)
        {
            string temp = Path.Combine(directory, "." + Guid.NewGuid().ToString("N").Substring(0, 16) + ".partial");
            bool created = false;
            try
            {
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
                {
                    created = true;
                    await copy(track, output, progress, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    if (output.Length == 0 || (track.Size > 0 && output.Length != track.Size))
                        throw new UserError("Plex returned an incomplete file. Retry this download.");
                }
                string extension = Path.GetExtension(filename);
                string stem = Path.GetFileNameWithoutExtension(filename);
                for (int n = 1; ; n++)
                {
                    token.ThrowIfCancellationRequested();
                    string suffix = n == 1 ? "" : " (" + n.ToString(CultureInfo.InvariantCulture) + ")";
                    string name = Clean(stem, 257 - directory.Length - extension.Length - suffix.Length) + suffix + extension;
                    string path = Path.Combine(directory, name);
                    if (File.Exists(path))
                    {
                        if (Identical(temp, path, token)) return true;
                        continue;
                    }
                    if (Directory.Exists(path)) continue;
                    try { File.Move(temp, path); }
                    catch (IOException) when (File.Exists(path)) { continue; }
                    created = false;
                    return false;
                }
            }
            finally
            {
                if (created) File.Delete(temp);
            }
        }

        static bool Identical(string temp, string path, CancellationToken token)
        {
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false;
                using var a = File.OpenRead(temp);
                using var b = File.OpenRead(path);
                if (a.Length != b.Length) return false;
                var left = new byte[65536];
                var right = new byte[left.Length];
                int length;
                while ((length = a.Read(left, 0, left.Length)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    if (b.Read(right, 0, length) != length) return false;
                    for (int i = 0; i < length; i++) if (left[i] != right[i]) return false;
                }
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }
}
