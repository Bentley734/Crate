using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Crate;

internal static class ReleaseTests
{
    const string Latest = "https://api.github.com/repos/Bentley734/Crate/releases/latest";
    const string Archive = "https://github.com/Bentley734/Crate/releases/download/v1.2.3/Crate.Windows.zip";
    const string Cdn = "https://release-assets.githubusercontent.com/release.zip";

    sealed class Handler : HttpMessageHandler
    {
        public Func<string, HttpResponseMessage> Reply;
        public int Requests;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            Check(request.Method == HttpMethod.Get && request.Headers.UserAgent.Count > 0 &&
                request.Headers.Authorization == null && !request.Headers.Contains("X-Plex-Token"),
                "public GitHub request headers");
            return Task.FromResult(Reply(request.RequestUri.AbsoluteUri));
        }
    }

    sealed class Chunked : MemoryStream
    {
        public Chunked(byte[] data) : base(data) { }
        public override bool CanSeek => false;
    }

    static HttpResponseMessage Redirect(string url) => new(HttpStatusCode.Redirect) { Headers = { Location = new Uri(url) } };
    static HttpResponseMessage Data(byte[] data) => new(HttpStatusCode.OK) { Content = new StreamContent(new Chunked(data)) };
    static void Check(bool value, string reason)
    {
        if (!value) throw new Exception("Release client: " + reason);
    }

    static async Task Reject(Func<Task> action)
    {
        try { await action(); }
        catch (UserError ex) { Check(!ex.Message.Contains("raw-error"), "raw network error"); return; }
        throw new Exception("Release client accepted an invalid response.");
    }

    public static async Task Run()
    {
        var handler = new Handler();
        using var client = new ReleaseClient(handler);
        var payload = new byte[160000];
        using var sha = SHA256.Create();
        string hash = BitConverter.ToString(sha.ComputeHash(payload)).Replace("-", "").ToLowerInvariant();
        string metadata = new JavaScriptSerializer().Serialize(new
        {
            tag_name = "v1.2.3", draft = false, prerelease = false, body = "Update notes",
            assets = new object[] { new { name = "Other.zip" }, new { name = "Crate.Windows.zip", state = "uploaded",
                size = payload.Length, digest = "sha256:" + hash, browser_download_url = Archive } }
        });
        handler.Reply = url => { Check(url == Latest, "latest release endpoint"); return Data(Encoding.UTF8.GetBytes(metadata)); };
        var release = await client.LatestAsync(default);
        Check(release.Version == new Version(1, 2, 3) && release.Tag == "v1.2.3" && release.Notes == "Update notes" &&
            release.Digest == hash && release.Size == payload.Length, "release metadata");
        foreach (string bad in new[] { "{}", "{", metadata.Replace("v1.2.3", "v1.2.3-beta"),
            metadata.Replace("v1.2.3", "v1.2.3.4"), metadata.Replace("\"draft\":false", "\"draft\":true"),
            metadata.Replace("\"prerelease\":false", "\"prerelease\":true"), metadata.Replace("uploaded", "open"),
            metadata.Replace("sha256:", "sha1:"), metadata.Replace(hash, "invalid"),
            metadata.Replace("160000", "105000000"), metadata.Replace("160000", "0"),
            metadata.Replace("github.com", "example.org"), metadata.Replace("Crate.Windows.zip", "Wrong.zip") })
        {
            handler.Reply = _ => Data(Encoding.UTF8.GetBytes(bad));
            await Reject(() => client.LatestAsync(default));
        }
        handler.Reply = _ => Redirect(Cdn);
        await Reject(() => client.LatestAsync(default));
        handler.Reply = _ => throw new HttpRequestException("raw-error");
        await Reject(() => client.LatestAsync(default));

        handler.Reply = url => url == Archive ? Redirect(Cdn) : url == Cdn ? Data(payload) : throw new Exception("Wrong asset URL");
        var progress = new List<int>();
        var zip = await client.DownloadAsync(release, progress.Add, default);
        Check(zip.SequenceEqual(payload) && progress.First() == 0 && progress.Last() == 100 &&
            progress.Count >= 4 && progress.SequenceEqual(progress.Distinct().OrderBy(n => n)), "streaming and progress");

        foreach (string url in new[] { "http://release-assets.githubusercontent.com/x",
            "https://objects.githubusercontent.com.example.org/x", "https://objects.githubusercontent.com:444/x" })
        {
            int before = handler.Requests;
            handler.Reply = _ => Redirect(url);
            await Reject(() => client.DownloadAsync(release, null, default));
            Check(handler.Requests == before + 1, "external redirect followed");
        }
        int start = handler.Requests;
        handler.Reply = _ => { Check(handler.Requests - start <= 4, "redirect loop"); return Redirect(Cdn); };
        await Reject(() => client.DownloadAsync(release, null, default));
        foreach (int size in new[] { payload.Length - 1, payload.Length + 1 })
        {
            handler.Reply = _ => Data(new byte[size]);
            await Reject(() => client.DownloadAsync(release, null, default));
        }
        progress.Clear();
        payload[0] = 1;
        handler.Reply = _ => Data(payload);
        await Reject(() => client.DownloadAsync(release, progress.Add, default));
        Check(!progress.Contains(100), "reported success before hash verification");
        using var cancellation = new CancellationTokenSource();
        try
        {
            await client.DownloadAsync(release, n => { if (n > 0) cancellation.Cancel(); }, cancellation.Token);
            throw new Exception("Release client ignored cancellation.");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
    }

    // Opt-in only. Verify the public release in memory without installing or running it.
    public static async Task Live()
    {
        using var client = new ReleaseClient();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var release = await client.LatestAsync(timeout.Token);
        var bytes = await client.DownloadAsync(release, null, timeout.Token);
        Check(bytes.Length == release.Size, "live release length");
        Console.WriteLine($"Verified Crate.Windows.zip for {release.Tag} ({bytes.Length:N0} bytes, SHA-256 {release.Digest}).");
    }
}
