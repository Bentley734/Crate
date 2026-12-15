using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Crate;

internal static class UpdateTests
{
    const string Notes = "Faster downloads.\nImproved folder browsing.";
    static readonly string Current = UpdateService.Current.ToString(3);
    internal static readonly string Next = new Version(UpdateService.Current.Major, UpdateService.Current.Minor + 1, 0).ToString();

    // The asset is deliberately inert. Only the injected test callback ever receives it.
    internal sealed class Handler : HttpMessageHandler
    {
        public readonly byte[] Payload = Encoding.ASCII.GetBytes("Crate test payload");
        public string Version = Current;
        public int Checks, Downloads;
        public bool Offline;
        public Action<CancellationToken> DuringDownload;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string tag = "v" + Version;
            string asset = $"https://github.com/Bentley734/Crate/releases/download/{tag}/Crate.Windows.zip";
            if (request.RequestUri.AbsoluteUri == asset)
            {
                Downloads++;
                DuringDownload?.Invoke(ct);
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Payload) });
            }
            Check(request.RequestUri.AbsoluteUri == "https://api.github.com/repos/Bentley734/Crate/releases/latest",
                "unexpected release endpoint");
            Checks++;
            if (Offline) throw new HttpRequestException("Simulated connection failure");
            using var sha = SHA256.Create();
            string hash = BitConverter.ToString(sha.ComputeHash(Payload)).Replace("-", "").ToLowerInvariant();
            string json = new JavaScriptSerializer().Serialize(new
            {
                tag_name = tag, draft = false, prerelease = false, body = Notes,
                assets = new[] { new { name = "Crate.Windows.zip", state = "uploaded",
                    browser_download_url = asset, size = Payload.Length, digest = "sha256:" + hash } }
            });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }

    static void Check(bool condition, string reason)
    {
        if (!condition) throw new Exception("Update coordinator: " + reason);
    }

    // The console runner has no UI context. Deliver Progress<T> in order so notifications
    // cannot arrive on arbitrary pool threads after an assertion has already run.
    sealed class InlineContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object state) => callback(state);
    }

    static Task Install(UpdateService updates)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new InlineContext());
        try { return updates.InstallAsync(); }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    public static async Task Run()
    {
        var prefs = new Preferences();
        var http = new Handler();
        var messages = new List<Dictionary<string, object>>();
        void Send(object message)
        {
            var json = new JavaScriptSerializer();
            messages.Add(json.Deserialize<Dictionary<string, object>>(json.Serialize(message)));
        }
        string Field(string key) => (string)messages.Last()[key];
        bool State(string status) => Field("type") == "update" && Field("status") == status;
        bool busy = false;
        int installs = 0;
        byte[] received = null;
        using var updates = new UpdateService(new ReleaseClient(http), prefs, Send, () => busy, (_, bytes) =>
        {
            installs++;
            received = bytes;
            throw new UserError("Simulated installation failure.");
        });
        updates.Publish();
        Check(State("idle") && Field("current") == Current && prefs.AutoUpdates && (bool)messages.Last()["auto"],
            "automatic checking defaults to enabled");
        updates.SetAutomatic(false);
        await updates.CheckAsync(automatic: true);
        Check(!prefs.AutoUpdates && !(bool)messages.Last()["auto"] && http.Checks == 0,
            "automatic checking still ran while disabled");
        await updates.CheckAsync();
        Check(http.Checks == 1 && State("current") && Field("latest") == "" && Field("checked").Length > 0,
            "manual check while automatic checking is off");
        http.Version = "0.9.0";
        await updates.CheckAsync();
        await Install(updates);
        Check(State("current") && Field("latest") == "" && http.Downloads == 0, "downgrade offered");

        http.Offline = true;
        await updates.CheckAsync();
        Check(State("error") && Field("message").Length > 0, "network failure was hidden");
        http.Offline = false;
        http.Version = Next;
        updates.SetAutomatic(true);
        int checks = http.Checks;
        await updates.CheckAsync(automatic: true);
        Check(http.Checks == checks + 1 && State("available") && Field("latest") == Next &&
              Field("notes") == Notes && http.Downloads == 0 && installs == 0, "automatic check and release notes");

        busy = true;
        await Install(updates);
        Check(State("available") && Field("message").Length > 0 && http.Downloads == 0 && !updates.Installing,
            "started update during music download");
        busy = false;
        http.DuringDownload = _ => busy = true;
        await Install(updates);
        Check(State("available") && Field("message").Length > 0 && http.Downloads == 1 && installs == 0 &&
              !updates.Installing, "failed to check for music downloads again before installation");
        busy = false;
        bool canceled = false;
        http.DuringDownload = ct => { updates.Cancel(); canceled = ct.IsCancellationRequested; };
        await Install(updates);
        Check(canceled && State("available") && !updates.Installing && installs == 0, "cancel during transfer");

        http.DuringDownload = null;
        await Install(updates);
        Check(installs == 1 && received.SequenceEqual(http.Payload) && !updates.Installing && !updates.ReadyToRestart &&
              State("error") && Field("message") == "Simulated installation failure.", "failed installation recovery");
        Check(messages.Any(m => (string)m["status"] == "checking") &&
              messages.Any(m => (string)m["status"] == "downloading") &&
              messages.Any(m => (string)m["status"] == "installing" && (int)m["progress"] == 100),
              "missing progress states");
    }
}
