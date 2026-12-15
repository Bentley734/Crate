using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace Crate;

// All state changes and UI notifications run on the window's synchronization context.
internal sealed class UpdateService : IDisposable
{
    public static readonly Version Current = new(Assembly.GetExecutingAssembly().GetName().Version.ToString(3));
    readonly ReleaseClient client;
    readonly Preferences prefs;
    readonly Action<object> send;
    readonly Func<bool> busy;
    readonly Action<ReleaseInfo, byte[]> install;
    ReleaseInfo offered;
    CancellationTokenSource operation;
    string status = "idle", message = "", checkedAt = "";
    int progress;
    bool disposed;

    public UpdateService(ReleaseClient client, Preferences prefs, Action<object> send,
        Func<bool> busy, Action<ReleaseInfo, byte[]> install)
    {
        this.client = client;
        this.prefs = prefs;
        this.send = send;
        this.busy = busy;
        this.install = install;
    }

    public bool Installing => status == "installing";
    public bool ReadyToRestart { get; private set; }
    public string ReleasePage => "https://github.com/Bentley734/Crate/releases/" +
        (offered == null ? "latest" : "tag/" + offered.Tag);

    public void Publish()
    {
        if (!disposed) send(new {
            type = "update", status, current = Current.ToString(), latest = offered?.Version.ToString() ?? "",
            auto = prefs.AutoUpdates, notes = offered?.Notes ?? "", message, progress, @checked = checkedAt
        });
    }

    void Set(string state, string text = "")
    {
        status = state;
        message = text;
        Publish();
    }

    public void SetAutomatic(bool enabled)
    {
        prefs.AutoUpdates = enabled;
        Publish();
    }

    public async Task CheckAsync(bool automatic = false)
    {
        if (disposed || operation != null || Installing || (automatic && !prefs.AutoUpdates)) return;
        using var pending = operation = new CancellationTokenSource();
        progress = 0;
        Set("checking");
        try
        {
            var release = await client.LatestAsync(pending.Token);
            pending.Token.ThrowIfCancellationRequested();
            checkedAt = DateTime.Now.ToString("g");
            offered = release.Version > Current ? release : null;
            Set(offered == null ? "current" : "available");
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
        catch (Exception ex)
        {
            // Keep the app fully usable offline. Only the update panel reports a failed check.
            offered = null;
            Set("error", ex is UserError ? ex.Message : "Couldn’t check GitHub. Check your connection and try again.");
        }
        finally { operation = null; }
    }

    bool BlockedByMusic()
    {
        if (!busy()) return false;
        Set("available", "Finish or cancel your music downloads before updating Crate.");
        return true;
    }

    public async Task InstallAsync()
    {
        if (disposed || operation != null || Installing || offered == null || BlockedByMusic()) return;
        using var pending = operation = new CancellationTokenSource();
        var release = offered;
        progress = 0;
        Set("downloading");
        try
        {
            IProgress<int> meter = new Progress<int>(percent => {
                if (operation != pending || status != "downloading" || percent <= progress) return;
                progress = percent;
                Publish();
            });
            byte[] data = await client.DownloadAsync(release, meter.Report, pending.Token);
            pending.Token.ThrowIfCancellationRequested();
            if (BlockedByMusic()) return;
            progress = 100;
            Set("installing");
            await Task.Run(() => install(release, data));
            ReadyToRestart = true;
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested)
        {
            progress = 0;
            Set("available", "Update canceled.");
        }
        catch (Exception ex)
        {
            Set("error", ex is UserError ? ex.Message :
                "Couldn’t install the update. Check that Crate is in a writable folder and try again.");
        }
        finally { operation = null; }
    }

    public void Cancel()
    {
        if (status == "downloading") operation?.Cancel();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        operation?.Cancel();
        client.Dispose();
    }
}
