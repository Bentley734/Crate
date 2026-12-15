using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Crate;

internal static class CatalogTests
{
    static void Check(bool condition, string reason)
    {
        if (!condition) throw new Exception("Catalog: " + reason);
    }

    static void ExpectError(Action action, string reason)
    {
        try { action(); }
        catch (UserError) { return; }
        throw new Exception("Catalog: " + reason);
    }

    static Track Song(string file, string title = "Metadata title", int number = 1, int disc = 1) => new()
    {
        File = file, Title = title, Number = number, Disc = disc, Album = "Metadata album",
        Artist = "Mélodie", AlbumArtist = "Metadata ensemble", ArtistId = "31", AlbumId = "41",
        Thumb = "/library/metadata/41/thumb", ArtistThumb = "/library/metadata/31/thumb",
        Part = "/library/parts/50/file.flac", Year = 1997, Extension = "flac", Size = 12, Duration = 60
    };

    static Page View(Catalog library, string tab, Entry parent = null, string query = "",
        string sort = "name", int offset = 0) => library.Browse(tab, parent, query, sort, offset);

    static void CheckFolderPage(Page page)
    {
        var json = new JavaScriptSerializer().Serialize(page);
        Check(!json.Contains("Metadata") && !json.Contains("Mélodie")
            && !json.Contains("/library/") && !json.Contains("Track\""), "folder data leaked tags or Plex objects");
        Check(page.items.All(r => string.IsNullOrEmpty(r.artist) && string.IsNullOrEmpty(r.album) &&
            string.IsNullOrEmpty(r.art) && r.number == 0 && r.seconds == 0 && r.year == 0),
            "folder view contains track details");
    }

    static void WindowsPaths()
    {
        var first = Song(@"D:\Music\Unsorted\Raw 01.FLAC");
        var second = Song("d:/MUSIC/unsorted/subfolder/Raw 02.FLAC");
        var duplicate = Song(@"D:\MUSIC\UNSORTED\raw 01.flac");
        var library = new Catalog(new() { first, second, duplicate, Song(@"D:\Music\a-b.mp3"),
            Song(""), Song("no-path.flac"), Song(@"D:\Music\..\bad.flac") }, new[] { @"D:\Music\" }, new());
        var root = View(library, "folders");
        CheckFolderPage(root);
        Check(root.path == @"D:\Music\" && root.total == 2 && !string.IsNullOrWhiteSpace(root.note),
            "root path, missing path warning or duplicate handling");
        var folder = library.Find(root.items[0].id);
        Check(folder.kind == "folder" && folder.name == "Unsorted" && folder.count == 2 && folder.size == 24,
            "Windows directory grouping, count or total size");
        Check(root.items[1].kind == "file" && root.items[1].name == "a-b.mp3" &&
            Catalog.Expand(root.items[1]).Single().Folders.Length == 0, "file directly in the library root");
        var sub = View(library, "folders", folder);
        CheckFolderPage(sub);
        Check(sub.items.First().name == "subfolder" && sub.items.Last().name == "Raw 01.FLAC",
            "subfolders first and original spelling");
        Check(View(library, "folders", folder, "Metadata").total == 0 &&
            View(library, "folders", folder, "raw flac").items.Single().name == "Raw 01.FLAC",
            "folder search used metadata or ignored filenames");
        var file = View(library, "folders", sub.items.First());
        CheckFolderPage(file);
        Check(file.items.Single().name == "Raw 02.FLAC", "nested filename");
        var selections = Catalog.Expand(folder).ToList();
        Check(selections.Select(s => s.Track).SequenceEqual(new[] { first, second }) &&
            selections[0].Folders.SequenceEqual(new[] { "Unsorted" }) &&
            string.Join("/", selections[1].Folders).Equals("Unsorted/subfolder", StringComparison.OrdinalIgnoreCase),
            "folder download lost the original hierarchy");
        Check(Catalog.Expand(file.items.Single()).Single().Track == second, "file selection");
        Check(library.Total == 7, "tracks without usable file paths must stay in the music library");
    }

    static void MultipleRoots()
    {
        var library = new Catalog(new() { Song("/audio/Tape/one.aif"), Song("/audio/tape/one.aif"),
            Song("/audio/backup/one.aif"), Song(@"\\NAS\Records\A\one.aif") },
            new[] { "/audio", "/audio/backup", @"\\NAS\Records" }, new());
        var roots = View(library, "folders");
        CheckFolderPage(roots);
        Check(roots.total == 3, "multiple source locations merged");
        var audio = roots.items.Single(r => r.name == "/audio");
        var children = View(library, "folders", audio);
        Check(children.total == 2 && children.items.Select(r => r.name).Distinct().Count() == 2,
            "Unix paths must remain case-sensitive");
        var backup = roots.items.Single(r => r.name == "/audio/backup");
        Check(View(library, "folders", backup).items.Single().name == "one.aif" &&
            Catalog.Expand(backup).Single().Folders.SequenceEqual(new[] { "backup" }),
            "nested library roots use the longest match");
        var network = roots.items.Single(r => r.name == @"\\NAS\Records");
        Check(Catalog.Expand(network).Single().Folders.SequenceEqual(new[] { "Records", "A" }),
            "UNC share retained the full server path in the download");
        var unknown = new Catalog(new() { Song("/mnt/Audio/raw.aac") }, null, new());
        var parent = View(unknown, "folders").items.Single();
        Check(parent.name == "mnt" && View(unknown, "folders", parent).items.Single().name == "Audio",
            "full hierarchy without configured roots");
        ExpectError(() => unknown.Find(audio.id), "selection from a previous library survived a library switch");
    }

    static void Music()
    {
        var first = Song("one.flac", "Été");
        var second = Song("two.flac", "Bravo", 2);
        var third = Song("three.flac", "Alpha", 1, 2);
        var another = Song("four.flac", "Encore");
        another.AlbumId = "42";
        another.Year = 2020;
        var guest = Song("five.flac", "Guest");
        guest.ArtistId = guest.AlbumId = guest.AlbumArtist = "";
        guest.Artist = "Solo";
        var library = new Catalog(new() { third, second, first, another, guest }, null,
            new() { new Playlist { Id = "101", Title = "Mixtape", Count = 3 } });
        var performers = View(library, "artists");
        var ensemble = performers.items.Single(r => r.name == "Metadata ensemble");
        Check(performers.total == 2 && performers.items.Any(r => r.name == "Solo") && ensemble.albums == 2 &&
            ensemble.count == 4 && ensemble.seconds == 240 && ensemble.size == 48, "artist grouping and totals");
        var albums = View(library, "artists", ensemble, sort: "year");
        Check(albums.items.First().year == 2020 && View(library, "albums").total == 3,
            "different releases with the same name must stay separate");
        var record = albums.items.Last();
        var order = View(library, "albums", record, sort: "order").items;
        var expected = new[] { first, second, third };
        Check(order.Select(r => r.Track).SequenceEqual(expected) &&
            Catalog.Expand(record).Select(i => i.Track).SequenceEqual(expected), "disc and track order");
        Check(Catalog.Expand(ensemble).Select(i => i.Track).SequenceEqual(expected.Append(another)),
            "artist download skipped a release or included an unrelated track");
        var result = View(library, "tracks", query: "ete melodie ALBUM").items.Single();
        Check(Catalog.Expand(result).Single().Track == first && library.ArtPath(result.art) == first.Thumb &&
            library.ArtPath(ensemble.art) == first.ArtistThumb, "accent-insensitive search, track selection or artwork");
        var json = new JavaScriptSerializer().Serialize(result);
        Check(!json.Contains("one.flac") && !json.Contains("/library/"), "raw path or part escaped to the UI");

        var mix = View(library, "playlists").items.Single();
        library.SetPlaylist(mix, new() { second, first, second });
        var list = View(library, "playlists", mix, sort: "order");
        Check(list.items.Select(r => r.Track).SequenceEqual(new[] { second, first, second }) &&
            list.items.Select(r => r.id).Distinct().Count() == 3 && mix.count == 3 && mix.seconds == 180,
            "playlist order or repeated occurrences");
        var downloads = Catalog.Expand(mix).ToList();
        Check(downloads.All(i => i.Playlist == "Mixtape") && downloads.Select(i => i.Position).SequenceEqual(new[] { 1, 2, 3 }) &&
            downloads.Select(i => i.Track).SequenceEqual(new[] { second, first, second }), "playlist download order");
    }

    static void Paging()
    {
        var tracks = Enumerable.Range(1, 205).Select(i => Song("", $"Song {i:D3}")).Reverse().ToList();
        var library = new Catalog(tracks, null, new());
        var start = View(library, "tracks");
        var middle = View(library, "tracks", offset: 100);
        var last = View(library, "tracks", offset: 200);
        Check(start.total == 205 && start.items.Length == 100 && middle.items.Length == 100 &&
            middle.offset == 100 && last.items.Length == 5 && last.items.Last().name == "Song 205" &&
            start.items.Concat(middle.items).Concat(last.items).Select(i => i.id).Distinct().Count() == 205,
            "pagination lost or repeated tracks");
        var filtered = View(library, "tracks", query: "Song 20", sort: "reverse", offset: 200);
        Check(filtered.offset == 0 && filtered.total == 8 && filtered.items.First().name == "Song 205",
            "stale page offset after search");
        Check(View(library, "tracks", query: "Missing").total == 0, "no-results view");
    }

    static void Local()
    {
        string root = Path.Combine(Path.GetTempPath(), "CrateBrowse-" + Guid.NewGuid().ToString("N"));
        string nested = Path.Combine(root, "Music", "Rough mixes");
        Directory.CreateDirectory(nested);
        string file = Path.Combine(nested, "take-01.FLAC"), text = Path.Combine(root, "art notes.txt");
        try
        {
            File.WriteAllText(file, "Metadata title");
            File.WriteAllText(text, "notes");
            var start = LocalFolders.Browse(root, "", "", "name", 0);
            CheckFolderPage(start);
            Check(start.path == root && start.total == 2 && start.items[0].kind == "localFolder" &&
                start.items[1].name == "art notes.txt", "local files should include non-audio files");
            var child = LocalFolders.Browse(root, start.items[0].id, "", "name", 0).items.Single();
            Check(child.name == "Rough mixes" && child.id == @"Music\Rough mixes", "local navigation");
            var selected = LocalFolders.Browse(root, child.id, "take", "name", 0);
            CheckFolderPage(selected);
            var row = selected.items.Single();
            Check(selected.path == nested && row.kind == "localFile" && row.name == "take-01.FLAC" &&
                row.size == new FileInfo(file).Length && LocalFolders.Resolve(root, row.id) == file,
                "local file name, path or length");
            Check(LocalFolders.Browse(root, child.id, "Metadata", "name", 0).total == 0, "local search read file data");
            foreach (string path in new[] { "..", @"Music\..\..", @"Music\.\", "../", @"\root", @"D:\Music", @"Music\\child" })
                ExpectError(() => LocalFolders.Resolve(root, path), "invalid local navigation accepted");
            ExpectError(() => LocalFolders.Resolve("", ""), "empty root");
        }
        finally
        {
            File.Delete(file);
            File.Delete(text);
            Directory.Delete(nested);
            Directory.Delete(Path.Combine(root, "Music"));
            Directory.Delete(root);
        }
    }

    public static Task Run()
    {
        WindowsPaths();
        MultipleRoots();
        Music();
        Paging();
        Local();
        return Task.CompletedTask;
    }
}
