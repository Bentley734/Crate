using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Crate
{
    // Only public properties cross the WebView bridge. Raw Plex objects stay in the host.
    internal sealed class Entry
    {
        public string id { get; set; }
        public string kind { get; set; }
        public string name { get; set; }
        public string artist { get; set; }
        public string album { get; set; }
        public string art { get; set; }
        public string format { get; set; }
        public int number { get; set; }
        public int year { get; set; }
        public int count { get; set; }
        public int albums { get; set; }
        public long seconds { get; set; }
        public long size { get; set; }
        internal Track Track;
        internal Playlist Playlist;
        internal string[] Folders;
        internal List<Entry> Children;
    }

    internal sealed class Page
    {
        public Entry parent { get; set; }
        public Entry[] items { get; set; }
        public int total { get; set; }
        public int offset { get; set; }
        public string note { get; set; }
        public string path { get; set; }

        public static Page Of(List<Entry> rows, Entry parent, string query, string sort, int offset)
        {
            IEnumerable<Entry> results = rows;
            if (!string.IsNullOrWhiteSpace(query))
            {
                var words = query.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                results = results.Where(r => {
                    var haystack = r.name + " " + r.artist + " " + r.album;
                    return words.All(w => CultureInfo.CurrentCulture.CompareInfo.IndexOf(
                        haystack, w, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0);
                });
            }
            var cmp = StringComparer.CurrentCultureIgnoreCase;
            if (sort != "order")
            {
                var grouped = results.OrderBy(x => x.kind == "folder" || x.kind == "localFolder" ? 0 : 1);
                results = sort switch
                {
                    "artist" => grouped.ThenBy(x => x.artist, cmp).ThenBy(x => x.name, cmp),
                    "year" => grouped.ThenByDescending(x => x.year).ThenBy(x => x.name, cmp),
                    "size" => grouped.ThenByDescending(x => x.size).ThenBy(x => x.name, cmp),
                    "reverse" => grouped.ThenByDescending(x => x.name, cmp),
                    _ => grouped.ThenBy(x => x.name, cmp)
                };
            }
            var matches = results as List<Entry> ?? results.ToList();
            const int limit = 100;
            if (offset >= matches.Count || offset < 0) offset = 0;
            return new Page { parent = parent, items = matches.Skip(offset).Take(limit).ToArray(),
                              total = matches.Count, offset = offset };
        }
    }

    internal sealed class Catalog
    {
        readonly string prefix = Guid.NewGuid().ToString("N").Substring(0, 12);
        readonly Dictionary<string, Entry> index = new();
        readonly Dictionary<string, string> artIds = new();
        readonly Dictionary<string, List<Entry>> tabs = new()
        {
            ["tracks"] = new(), ["albums"] = new(), ["artists"] = new(),
            ["playlists"] = new(), ["folders"] = new()
        };
        readonly List<string> artPaths = new();
        readonly string rootCaption;
        int hidden;
        public string PlaylistError;
        public int Total => tabs["tracks"].Count;

        Entry Add(string kind, string name, List<Entry> list)
        {
            var e = new Entry { id = prefix + "-" + index.Count, kind = kind, name = name };
            index.Add(e.id, e);
            list.Add(e);
            return e;
        }

        string Art(string path)
        {
            if (string.IsNullOrEmpty(path) || path.StartsWith("demo-")) return path;
            if (!artIds.TryGetValue(path, out string key))
            {
                artIds[path] = key = prefix + "-" + artPaths.Count;
                artPaths.Add(path);
            }
            return key;
        }

        public string ArtPath(string key)
        {
            return key.StartsWith(prefix + "-", StringComparison.Ordinal)
                && int.TryParse(key.Substring(prefix.Length + 1), out int i)
                && i >= 0 && i < artPaths.Count ? artPaths[i] : null;
        }

        void AddTrack(Track t, List<Entry> list, int position = 0)
        {
            var e = Add("track", t.Title, list);
            e.Track = t;
            e.artist = t.Artist;
            e.album = t.Album;
            e.seconds = t.Duration;
            e.format = t.Extension;
            e.size = t.Size;
            e.art = Art(t.Thumb);
            e.number = position > 0 ? position : t.Number;
            e.year = t.Year;
        }

        public Catalog(List<Track> library, string[] roots, List<Playlist> playlists)
        {
            foreach (var t in library) AddTrack(t, tabs["tracks"]);
            var tracks = tabs["tracks"];
            foreach (var group in tracks.GroupBy(x => x.Track.ArtistId != "" ? "id:" + x.Track.ArtistId :
                "name:" + AlbumArtist(x.Track)))
            {
                var first = group.First().Track;
                var artist = Add("artist", AlbumArtist(first), tabs["artists"]);
                artist.art = Art(first.ArtistThumb == "" ? first.Thumb : first.ArtistThumb);
                artist.Children = new();
                foreach (var record in group.GroupBy(x => x.Track.AlbumId != "" ? "id:" + x.Track.AlbumId :
                    "name:" + x.album + "|" + x.year))
                {
                    var t = record.First();
                    var album = Add("album", t.album, tabs["albums"]);
                    album.Children = record.OrderBy(x => x.Track.Disc).ThenBy(x => x.number).ToList();
                    album.artist = artist.name;
                    album.art = t.art;
                    album.year = t.year;
                    album.count = album.Children.Count;
                    album.seconds = album.Children.Sum(x => x.seconds);
                    album.size = album.Children.Sum(x => x.size);
                    artist.Children.Add(album);
                    artist.count += album.count;
                    artist.seconds += album.seconds;
                    artist.size += album.size;
                }
                artist.albums = artist.Children.Count;
            }
            foreach (var p in playlists)
            {
                var e = Add("playlist", p.Title, tabs["playlists"]);
                e.Playlist = p;
                e.art = Art(p.Thumb);
                e.count = p.Count;
            }
            rootCaption = BuildFolders(library, roots ?? Array.Empty<string>());
        }

        static string AlbumArtist(Track t) => string.IsNullOrWhiteSpace(t.AlbumArtist) ? t.Artist : t.AlbumArtist;
        static string Normalized(string path) => path.Replace('\\', '/').TrimEnd('/');

        // Plex paths describe a different filesystem. Never resolve them on this PC.
        string BuildFolders(List<Track> tracks, string[] roots)
        {
            var known = roots.Where(x => !string.IsNullOrWhiteSpace(x)).OrderByDescending(x => x.Length).ToList();
            var folders = new Dictionary<string, Entry>(StringComparer.Ordinal);
            var files = new HashSet<string>(StringComparer.Ordinal);
            foreach (var t in tracks)
            {
                var path = Normalized(t.File ?? "");
                if (path.Length == 0 || !path.Contains("/")) { hidden++; continue; }
                bool windows = t.File.Contains("\\") || path.Length > 1 && path[1] == ':';
                string unique = windows ? path.ToUpperInvariant() : path;
                if (!files.Add(unique)) continue;
                var root = known.FirstOrDefault(r => path.StartsWith(Normalized(r) + "/",
                    windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
                string relative = root == null ? path : path.Substring(Normalized(root).Length);
                var parts = relative.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0 || parts.Length > 256 || parts.Any(p => p == "." || p == ".."))
                { hidden++; continue; }
                var list = tabs["folders"];
                var names = new List<string>();
                if (root != null && known.Count > 1) names.Add(root);
                names.AddRange(parts.Take(parts.Length - 1));
                string parent = "";
                foreach (var name in names)
                {
                    string key = parent + "\0" + (windows ? name.ToUpperInvariant() : name);
                    if (!folders.TryGetValue(key, out var folder))
                    {
                        folders[key] = folder = Add("folder", name, list);
                        folder.Children = new();
                    }
                    folder.count++;
                    folder.size += t.Size;
                    list = folder.Children;
                    parent = folder.id;
                }
                var file = Add("file", parts.Last(), list);
                file.Track = t;
                file.size = t.Size;
                file.Folders = names.Select(x => x.Contains("/") || x.Contains("\\")
                    ? Normalized(x).Split('/').Last() : x).ToArray();
            }
            return known.Count == 1 ? known[0] : "";
        }

        public Entry Find(string id)
        {
            if (id == null || !index.TryGetValue(id, out var row))
                throw new UserError("This selection changed. Open it again.");
            return row;
        }

        public void SetPlaylist(Entry entry, List<Track> items)
        {
            if (entry.Children != null) return;
            entry.Children = new();
            foreach (var t in items) AddTrack(t, entry.Children, entry.Children.Count + 1);
            entry.count = items.Count;
            entry.size = items.Sum(t => t.Size);
            entry.seconds = items.Sum(t => (long)t.Duration);
        }

        public Page Browse(string tab, Entry parent, string query, string sort, int offset)
        {
            if (!tabs.TryGetValue(tab, out var root)) throw new UserError("Choose a library view.");
            if (parent != null && (parent.Children == null || (tab == "folders") != (parent.kind == "folder")))
                throw new UserError("Open this item from the correct library view.");
            var page = Page.Of(parent?.Children ?? root, parent, query, sort, offset);
            if (tab == "folders")
            {
                page.path = rootCaption;
                if (hidden != 0) page.note = $"Plex did not provide a usable path for {hidden:N0} track(s).";
            }
            if (tab == "playlists") page.note = PlaylistError;
            return page;
        }

        public static IEnumerable<DownloadItem> Expand(Entry row)
        {
            if (row.Track != null)
            {
                yield return new DownloadItem { Track = row.Track, Folders = row.Folders };
            }
            else if (row.Playlist != null)
            {
                foreach (var track in row.Children)
                    yield return new DownloadItem { Track = track.Track, Playlist = row.name, Position = track.number };
            }
            else
            {
                foreach (var child in row.Children)
                    foreach (var item in Expand(child)) yield return item;
            }
        }
    }
}
