using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Crate
{
    internal static class DownloadTests
    {
        static void Check(bool ok, string reason)
        {
            if (!ok) throw new Exception("Downloads: " + reason);
        }

        static DownloadItem Item(string file) => new()
        {
            Track = new Track { File = file, Title = "Title", Artist = "Guest", AlbumArtist = "Ensemble", Album = "Album", Size = 3 }
        };

        static Task Copy(Track track, Stream stream, Action<long> progress, CancellationToken token)
        {
            stream.Write(new byte[] { 1, 2, 3 }, 0, 3);
            progress(3);
            return Task.CompletedTask;
        }

        static Dictionary<string, object>[] View(DownloadQueue queue)
        {
            var json = new JavaScriptSerializer();
            return json.Deserialize<Dictionary<string, object>[]>(json.Serialize(queue.Snapshot()));
        }

        static async Task Idle(DownloadQueue queue)
        {
            for (int i = 0; i < 500 && queue.Busy; ++i) await Task.Delay(10);
            Check(!queue.Busy, "worker did not finish");
        }

        public static async Task Run()
        {
            string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "Crate-" + Guid.NewGuid().ToString("N"))).FullName;
            using var queue = new DownloadQueue();
            try
            {
                var source = Item(@"D:\Music\Artist\01 - Song.FLAC");
                string album = Directory.CreateDirectory(Path.Combine(root, "Ensemble", "Album")).FullName;
                string original = Path.Combine(album, "01 - Song.FLAC");
                File.WriteAllBytes(original, new byte[] { 1, 2, 4 });
                queue.Enqueue("Album", root, new() { source, source }, Copy);
                await Idle(queue);
                var result = View(queue).Single();
                Check((int)result["existing"] == 1 && (int)result["done"] == 2, "reuse matching copies");
                Check(File.ReadAllBytes(original)[2] == 4 && File.ReadAllBytes(Path.Combine(album, "01 - Song (2).FLAC"))[2] == 3,
                    "preserve existing files even when byte counts match");

                var list = Enumerable.Range(1, 2).Select(index => new DownloadItem
                {
                    Track = Item("/music/song.ogg").Track, Playlist = "A: B", Position = index
                }).ToList();
                list.Add(new DownloadItem { Track = source.Track, Playlist = "Long mix", Position = 1 });
                list.Add(new DownloadItem { Track = source.Track, Playlist = "Long mix", Position = 100 });
                queue.Enqueue("Playlist", root, list, Copy);
                var relative = Item("/music/alt/not-metadata.mp3");
                relative.Folders = new[] { "alt", "drums" };
                var loose = Item("plain.m4a");
                loose.Folders = Array.Empty<string>();
                var dangerous = Item("../NUL.cmd");
                dangerous.Folders = new[] { "..", @"C:\Windows", "CON." };
                var longName = Item(new string('a', 300) + ".flac");
                longName.Track.Album = new string('b', 300);
                queue.Enqueue("Folder", root, new() { relative, loose, dangerous, longName }, Copy);
                await Idle(queue);
                Check(View(queue).All(row => (string)row["status"] == "completed"), "save all valid paths including long names");
                Check(File.Exists(Path.Combine(root, "Playlists", "A_ B", "01 - song.ogg")) &&
                      File.Exists(Path.Combine(root, "Playlists", "A_ B", "02 - song.ogg")) &&
                      File.Exists(Path.Combine(root, "Playlists", "Long mix", "001 - 01 - Song.FLAC")),
                      "playlist order, duplicates and independent numbering");
                Check(File.Exists(Path.Combine(root, "alt", "drums", "not-metadata.mp3")) &&
                      File.Exists(Path.Combine(root, "plain.m4a")), "preserve folder hierarchy");
                Check(File.Exists(Path.Combine(root, "_", "C__Windows", "_CON", "_NUL.audio")), "neutralize unsafe path components");
                queue.ClearFinished();
                Check(View(queue).Length == 0 && File.Exists(original), "clear history without deleting files");

                int attempts = 0;
                string retry = queue.Enqueue("Retry", root, new() { Item("bad.mp3"), Item("good.mp3") },
                    (track, stream, progress, token) =>
                    {
                        if (++attempts == 1) { stream.WriteByte(2); return Task.CompletedTask; }
                        return Copy(track, stream, progress, token);
                    });
                await Idle(queue);
                result = View(queue).Single();
                Check((string)result["status"] == "failed" && (int)result["done"] == 1 &&
                      !File.Exists(Path.Combine(album, "bad.mp3")) && File.Exists(Path.Combine(album, "good.mp3")), "reject truncated files and continue");
                queue.Retry(retry);
                await Idle(queue);
                Check(attempts == 3 && (int)View(queue).Single()["done"] == 2, "only retry missing tracks");

                var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                async Task Wait(Track track, Stream stream, Action<long> progress, CancellationToken token)
                {
                    stream.WriteByte(4);
                    started.TrySetResult(true);
                    await Task.Delay(Timeout.Infinite, token);
                }
                string active = queue.Enqueue("Active", root, new() { Item("cancel.ogg") }, Wait);
                Check(await Task.WhenAny(started.Task, Task.Delay(5000)) == started.Task, "start active transfer");
                string queued = queue.Enqueue("Queued", root, new() { Item("queued.ogg") }, Copy);
                queue.Cancel(queued);
                queue.Cancel(active);
                await Idle(queue);
                Check(View(queue).Take(2).All(j => (string)j["status"] == "canceled"), "cancel active and queued transfers");
                Check(!File.Exists(Path.Combine(album, "cancel.ogg")) && !File.Exists(Path.Combine(album, "queued.ogg")),
                    "never commit canceled files");
                queue.Retry(queued);
                await Idle(queue);
                Check(File.Exists(Path.Combine(album, "queued.ogg")), "retry a canceled transfer");

                started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                queue.Enqueue("Closing", root, new() { Item("closing.mp3") }, Wait);
                Check(await Task.WhenAny(started.Task, Task.Delay(5000)) == started.Task, "start final transfer");
                await queue.StopAsync();
                Check(!queue.Busy && !Directory.EnumerateFiles(root, "*.partial", SearchOption.AllDirectories).Any(),
                    "shutdown waits for partial file cleanup");
            }
            finally
            {
                await queue.StopAsync();
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
