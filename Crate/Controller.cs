using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Crate;

internal sealed class Controller : IDisposable
{
    sealed class Request
    {
        public string type { get; set; }
        public string tab { get; set; }
        public string id { get; set; } = "";
        public string[] ids { get; set; }
        public string query { get; set; }
        public string sort { get; set; }
        public int offset { get; set; }
        public int seq { get; set; }
        public bool enabled { get; set; }
    }

    readonly Form owner;
    readonly Action<object> send;
    readonly Preferences prefs;
    readonly PlexClient plex;
    readonly UpdateService updates;
    readonly System.Windows.Forms.Timer updateTimer = new() { Interval = 24 * 60 * 60 * 1000 };
    readonly DownloadQueue queue = new();
    readonly Dictionary<string, string> jobFolders = new();
    readonly Dictionary<string, Task<byte[]>> artwork = new();
    readonly SemaphoreSlim artSlots = new(5);
    readonly Dictionary<string, Task<List<Track>>> pendingPlaylists = new();
    CancellationTokenSource session = new();
    List<Server> servers = new();
    List<Section> sections = new();
    Catalog catalog;
    Server server;
    Section section;
    string account, local, stage = "welcome", message = "", code = "";
    bool demo, closed;
    int preparing;

    public Controller(Form owner, Action<object> send, bool demo)
    {
        this.owner = owner;
        this.send = send;
        this.demo = demo;
        prefs = Preferences.Read();
        plex = new PlexClient(prefs.Client);
        updates = new UpdateService(
#if TESTS
            new ReleaseClient(new UpdateTests.Handler { Version = UpdateTests.Next }),
#else
            new ReleaseClient(),
#endif
            prefs, send, () => Busy,
            (release, bytes) => UpdateInstaller.Begin(release, bytes, this.demo));
        updateTimer.Tick += async (_, _) => await updates.CheckAsync(automatic: true);
        queue.Changed += () => {
            if (closed) return;
            try { owner.BeginInvoke((Action)QueueState); }
            catch (InvalidOperationException) when (closed || owner.IsDisposed) { }
        };
    }

    public bool Busy => preparing > 0 || queue.Busy;
    public bool ApplyingUpdate => updates.Installing && !updates.ReadyToRestart;

    void QueueState()
    {
        if (!closed) send(new { type = "queue", jobs = queue.Snapshot() });
    }

    void Notice(string text) => send(new { type = "notice", text });

    void State(string next, string text = "", string pin = "")
    {
        stage = next;
        message = text;
        code = pin;
        send(new { type = "state", stage, message, code, demo, connected = account != null,
            destination = prefs.Destination, local, servers = servers.Select(s => new { id = s.Id, name = s.Name }).ToArray(),
            sections = sections.Select(s => new { id = s.Id, name = s.Name }).ToArray(),
            server = server?.Id, section = section?.Id, total = catalog?.Total ?? 0 });
    }

    static string Explain(Exception ex) => ex switch
    {
        UserError => ex.Message,
        UnauthorizedAccessException => "Windows denied access. Choose a folder you can access.",
        DirectoryNotFoundException => "This folder is no longer available. Choose another folder.",
        IOException => "Couldn’t read or write the file. Check your connection and folder access.",
        _ => "Crate couldn’t complete that action. Please try again."
    };

    void Save()
    {
        try { prefs.Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { Notice("Windows couldn’t save your preferences. They’ll last until Crate closes."); }
    }

    CancellationToken Reset()
    {
        session.Cancel();
        session.Dispose();
        session = new();
        catalog = null;
        artwork.Clear();
        pendingPlaylists.Clear();
        return session.Token;
    }

    async Task Connect(Request request)
    {
        string action = request.type;
        if ((action is "signout" or "demo" or "link") && Busy)
            throw new UserError("Finish or cancel downloads before switching accounts.");
        if (action == "signout" && !demo)
        {
            Preferences.SaveAccount(null);
            account = null;
            prefs.Server = prefs.Section = "";
            Save();
        }
        var ct = Reset();
        try
        {
            if (action is "signout" or "cancelLink")
            {
                demo = false;
                queue.ClearFinished();
                jobFolders.Clear();
                servers.Clear();
                sections.Clear();
                server = null;
                section = null;
                State("welcome");
                return;
            }
            if (action == "demo" || demo)
            {
                demo = true;
                server = new Server { Id = "sample", Name = "Sample library" };
                section = new Section { Id = "sample", Name = "Music", Roots = new[] { SampleLibrary.Root } };
                servers = new() { server };
                sections = new() { section };
                catalog = new Catalog(SampleLibrary.Tracks(), section.Roots, SampleLibrary.Playlists());
                State("library");
                return;
            }
            if (action == "init") account = Preferences.LoadAccount();
            if (action == "link")
            {
                State("loading", "Requesting a Plex code…");
                var pin = new Progress<string>(value => {
                    if (!ct.IsCancellationRequested && account == null) State("pin", "", value);
                });
                string result = await plex.LinkAsync(((IProgress<string>)pin).Report, ct);
                ct.ThrowIfCancellationRequested();
                account = result;
                try { Save(); Preferences.SaveAccount(account); }
                catch (Exception e) when (e is IOException or CryptographicException or UnauthorizedAccessException)
                { Notice("Windows couldn’t save this sign-in. It will last until Crate closes."); }
            }
            if (account == null) { State("welcome"); return; }
            if (action != "section")
            {
                section = null;
                sections.Clear();
                server = null;
                if (action != "server")
                {
                    State("loading", "Finding your Plex servers…");
                    var found = await plex.ServersAsync(account, ct);
                    ct.ThrowIfCancellationRequested();
                    servers = found;
                }
                if (servers.Count == 0) throw new UserError("No secure Plex servers found. Check that your server is online and supports HTTPS.");
                string id = action == "server" ? request.id : prefs.Server;
                server = servers.FirstOrDefault(x => x.Id == id) ?? (servers.Count == 1 ? servers[0] : null);
                if (server == null) { State("choose", "Choose a server"); return; }
                State("loading", "Finding music libraries…");
                var libraries = await plex.SectionsAsync(server, ct);
                ct.ThrowIfCancellationRequested();
                sections = libraries;
            }
            if (sections.Count == 0) throw new UserError("No music libraries found on this server.");
            string sectionId = action == "section" ? request.id : prefs.Server == server.Id ? prefs.Section : "";
            section = sections.FirstOrDefault(x => x.Id == sectionId) ?? (sections.Count == 1 ? sections[0] : null);
            if (section == null) { State("choose", "Choose a music library"); return; }
            State("loading", "Reading your music library…");
            var progress = new Progress<int>(n => {
                if (!ct.IsCancellationRequested && stage == "loading") State("loading", $"Indexing {n:N0} tracks…");
            });
            var tracks = await plex.TracksAsync(server, section, ((IProgress<int>)progress).Report, ct);
            ct.ThrowIfCancellationRequested();
            var playlists = new List<Playlist>();
            string warning = null;
            try { playlists = await plex.PlaylistsAsync(server, ct); }
            catch (Exception e) when (e is IOException or UserError)
            { warning = "Playlists could not be loaded. " + Explain(e); }
            ct.ThrowIfCancellationRequested();
            var roots = section.Roots;
            var loaded = await Task.Run(() => new Catalog(tracks, roots, playlists), ct);
            ct.ThrowIfCancellationRequested();
            catalog = loaded;
            catalog.PlaylistError = warning;
            prefs.Server = server.Id;
            prefs.Section = section.Id;
            Save();
            State("library");
        }
        catch (Exception) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { State("error", Explain(ex)); }
    }

    async Task<Entry> Resolve(string id, CancellationToken ct)
    {
        if (catalog == null) throw new UserError("Open a music library first.");
        var row = catalog.Find(id);
        if (row.Playlist != null && row.Children == null)
        {
            if (!pendingPlaylists.TryGetValue(id, out var task))
                pendingPlaylists[id] = task = demo ? Task.FromResult(SampleLibrary.Items(row.Playlist)) :
                    plex.PlaylistTracksAsync(server, row.Playlist, ct);
            try
            {
                var tracks = await task;
                ct.ThrowIfCancellationRequested();
                catalog.SetPlaylist(row, tracks);
            }
            finally { pendingPlaylists.Remove(id); }
        }
        return row;
    }

    async Task List(Request r)
    {
        Page page;
        if (r.tab == "local")
        {
            var root = local;
            page = await Task.Run(() => LocalFolders.Browse(root, r.id, r.query, r.sort, r.offset));
        }
        else
        {
            if (catalog == null) throw new UserError("Choose a music library first.");
            var ct = session.Token;
            var parent = r.id == "" ? null : await Resolve(r.id, ct);
            ct.ThrowIfCancellationRequested();
            var source = catalog;
            page = await Task.Run(() => source.Browse(r.tab, parent, r.query, r.sort, r.offset), ct);
            ct.ThrowIfCancellationRequested();
        }
        send(new { type = "page", r.seq, page });
    }

    async Task Download(Request r)
    {
        if (r.ids == null || r.ids.Length == 0) return;
        var ct = session.Token;
        var source = server;
        var destination = prefs.Destination;
        preparing++;
        try
        {
            var rows = new List<Entry>();
            foreach (string id in r.ids.Distinct())
            {
                var resolving = Resolve(id, ct);
                if (!resolving.IsCompleted) Notice("Reading playlist tracks from Plex…");
                rows.Add(await resolving);
                ct.ThrowIfCancellationRequested();
            }
            var items = rows.SelectMany(Catalog.Expand).ToList();
            if (items.Count == 0) throw new UserError("There are no tracks to download here.");
            string title = rows.Count == 1 ? rows[0].name : $"{rows.Count:N0} selections";
            string job = queue.Enqueue(title, destination, items, demo ? SampleLibrary.CopyAsync :
                (track, stream, progress, token) => plex.CopyPartAsync(source, track, stream, progress, token));
            jobFolders[job] = destination;
            send(new { type = "queued", count = items.Count });
        }
        finally { preparing--; }
    }

    void Open(string folder, bool select = false)
    {
        if (select ? !File.Exists(folder) : !Directory.Exists(folder))
            throw new UserError("This location is unavailable.");
        Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
            (select ? "/select," : "") + "\"" + folder + "\"") { UseShellExecute = false });
    }

    public async Task HandleAsync(string json)
    {
        Request r = null;
        try
        {
            r = new JavaScriptSerializer().Deserialize<Request>(json);
            if (closed || r == null || updates.Installing) return;
            switch (r.type)
            {
                case "init":
                    UpdateInstaller.ConfirmStartup();
                    updates.Publish();
                    if (Host.SmokeDirectory == null)
                    {
                        updateTimer.Start();
                        _ = updates.CheckAsync(automatic: true);
                    }
                    var connection = Connect(r);
                    if (Host.RolledBack) Notice("The update couldn’t start. Crate restored your previous version.");
                    await connection;
                    break;
                case "checkUpdates": await updates.CheckAsync(); break;
                case "autoUpdates":
                    updates.SetAutomatic(r.enabled);
                    Save();
                    if (r.enabled && Host.SmokeDirectory == null) await updates.CheckAsync(automatic: true);
                    break;
                case "installUpdate":
                    if (Host.SmokeDirectory != null) break;
                    await updates.InstallAsync();
                    if (updates.ReadyToRestart) owner.Close();
                    break;
                case "cancelUpdate": updates.Cancel(); break;
                case "releasePage":
                    Process.Start(new ProcessStartInfo(updates.ReleasePage) { UseShellExecute = true });
                    break;
                case "link": case "refresh": case "server": case "section":
                case "signout": case "cancelLink": case "demo":
                    await Connect(r); break;
                case "openLink":
                    if (stage == "pin") Process.Start(new ProcessStartInfo("https://plex.tv/link") { UseShellExecute = true });
                    break;
                case "list": await List(r); break;
                case "download": await Download(r); break;
                case "cancel": queue.Cancel(r.id); break;
                case "retry": queue.Retry(r.id); break;
                case "clear": queue.ClearFinished(); break;
                case "destination":
                    var dest = LocalFolders.Pick(owner, "Choose where Crate saves downloads");
                    if (dest == null) break;
                    prefs.Destination = dest;
                    Save();
                    send(new { type = "destination", path = dest });
                    break;
                case "browseDownloads": case "local":
                    var folder = r.type == "browseDownloads" ? Directory.CreateDirectory(prefs.Destination).FullName :
                        LocalFolders.Pick(owner, "Browse a folder on this PC");
                    if (folder == null) break;
                    local = folder;
                    send(new { type = "local", path = folder });
                    break;
                case "reveal": Open(LocalFolders.Resolve(local, r.id), true); break;
                case "explore": Open(LocalFolders.Resolve(local, r.id)); break;
                case "openFolder":
                    if (jobFolders.TryGetValue(r.id, out var path)) Open(path);
                    else { Directory.CreateDirectory(prefs.Destination); Open(prefs.Destination); }
                    break;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            if (r?.type == "list") send(new { type = "page", r.seq, error = Explain(e) });
            else Notice(Explain(e));
        }
    }

    public Task<byte[]> ArtAsync(string key)
    {
        var path = catalog?.ArtPath(key);
        if (path == null || demo || closed) return Task.FromResult<byte[]>(null);
        if (artwork.TryGetValue(key, out var cached)) return cached;
        if (artwork.Count >= 180) artwork.Remove(artwork.Keys.First());
        return artwork[key] = GetArt(server, path, session.Token);
    }

    async Task<byte[]> GetArt(Server from, string path, CancellationToken ct)
    {
        try
        {
            await artSlots.WaitAsync(ct);
            try { return await plex.ArtworkAsync(from, path, ct); }
            finally { artSlots.Release(); }
        }
        catch (Exception) { return null; }
    }

    public Task StopAsync()
    {
        closed = true;
        updateTimer.Stop();
        updates.Dispose();
        session.Cancel();
        return queue.StopAsync();
    }

    public void Dispose()
    {
        updateTimer.Dispose();
        updates.Dispose();
        queue.Dispose();
        session.Dispose();
        plex.Dispose();
    }
}
