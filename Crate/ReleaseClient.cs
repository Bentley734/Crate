using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Fields = System.Collections.Generic.Dictionary<string, object>;

namespace Crate;

internal sealed class ReleaseInfo
{
    public Version Version;
    public string Tag, Notes, Digest;
    public long Size;
}

internal sealed class ReleaseClient : IDisposable
{
    const string Latest = "https://api.github.com/repos/Bentley734/Crate/releases/latest";
    const string Archive = "Crate.Windows.zip";
    const int MaxJson = 2 * 1024 * 1024, MaxZip = 100 * 1024 * 1024;
    readonly HttpClient http;

    public ReleaseClient(HttpMessageHandler handler = null)
    {
        http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Crate-Windows/" + UpdateService.Current);
    }

    public void Dispose() => http.Dispose();

    static string Address(string tag) => $"https://github.com/Bentley734/Crate/releases/download/{tag}/{Archive}";
    static UserError InvalidRelease() => new("GitHub did not provide a verifiable, stable Windows release.");
    static object Get(Fields row, string key) => row.TryGetValue(key, out var value) ? value : null;

    static Version ParseVersion(string tag)
    {
        if (!Regex.IsMatch(tag ?? "", @"\Av[0-9]{1,10}\.[0-9]{1,10}\.[0-9]{1,10}\z") ||
            !Version.TryParse(tag.Substring(1), out var version) || "v" + version != tag)
            throw InvalidRelease();
        return version;
    }

    public async Task<ReleaseInfo> LatestAsync(CancellationToken ct)
    {
        byte[] bytes = await FetchAsync(new Uri(Latest), 0, null, ct).ConfigureAwait(false);
        var serializer = new JavaScriptSerializer { MaxJsonLength = MaxJson };
        Fields data;
        try { data = serializer.DeserializeObject(Encoding.UTF8.GetString(bytes)) as Fields; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or FormatException)
        {
            throw InvalidRelease();
        }
        ct.ThrowIfCancellationRequested();
        if (data == null || Get(data, "draft") is not false || Get(data, "prerelease") is not false ||
            Get(data, "tag_name") is not string tag || Get(data, "assets") is not object[] assets)
            throw InvalidRelease();
        var version = ParseVersion(tag);
        var matches = assets.OfType<Fields>().Where(a => Get(a, "name") as string == Archive).ToArray();
        if (matches.Length != 1) throw InvalidRelease();
        var asset = matches[0];
        if (Get(asset, "state") as string != "uploaded" || Get(asset, "browser_download_url") as string != Address(tag) ||
            Get(asset, "size") is not int size || size <= 0 || size > MaxZip ||
            Get(asset, "digest") is not string digest || !Regex.IsMatch(digest, @"\Asha256:[a-fA-F0-9]{64}\z"))
            throw InvalidRelease();
        return new ReleaseInfo
        {
            Version = version, Tag = tag, Notes = Get(data, "body") as string ?? "",
            Digest = digest.Substring(7).ToLowerInvariant(), Size = size
        };
    }

    public async Task<byte[]> DownloadAsync(ReleaseInfo release, Action<int> progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (release == null || ParseVersion(release.Tag) != release.Version || release.Size <= 0 || release.Size > MaxZip ||
            !Regex.IsMatch(release.Digest ?? "", @"\A[a-fA-F0-9]{64}\z")) throw InvalidRelease();
        var expected = release.Digest;
        var bytes = await FetchAsync(new Uri(Address(release.Tag)), (int)release.Size, progress, ct).ConfigureAwait(false);
        using var sha = SHA256.Create();
        var digest = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
        ct.ThrowIfCancellationRequested();
        if (!digest.Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new UserError("The Windows download failed SHA-256 verification. Check for updates again.");
        progress?.Invoke(100);
        return bytes;
    }

    static bool IsAssetHost(Uri uri) => uri != null && uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps &&
        uri.IsDefaultPort && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 &&
        (uri.Host == "release-assets.githubusercontent.com" || uri.Host == "objects.githubusercontent.com");

    // A nonzero expected length identifies a ZIP. The API endpoint must never redirect.
    async Task<byte[]> FetchAsync(Uri uri, int expected, Action<int> progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        int limit = expected == 0 ? MaxJson : expected;
        var idle = TimeSpan.FromSeconds(expected == 0 ? 20 : 45);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            progress?.Invoke(0);
            for (int redirects = 0; ; redirects++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.Add("Accept", expected == 0 ? "application/vnd.github+json" : "application/octet-stream");
                timeout.CancelAfter(idle);
                using var reply = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                    timeout.Token).ConfigureAwait(false);
                using var cancel = timeout.Token.Register(reply.Dispose);
                timeout.Token.ThrowIfCancellationRequested();
                int status = (int)reply.StatusCode;
                if (status is 301 or 302 or 303 or 307 or 308)
                {
                    var next = reply.Headers.Location;
                    if (expected == 0 || redirects >= 3 || !IsAssetHost(next))
                        throw new UserError("GitHub returned an unexpected download redirect.");
                    uri = next;
                    continue;
                }
                if (status == 404) throw new UserError("No public Windows release is available at this address.");
                if (status is 403 or 429) throw new UserError("GitHub declined the request. Try again later.");
                if (status != 200 || reply.Content == null) throw new UserError($"GitHub returned HTTP {status}. Try again later.");
                long? length = reply.Content.Headers.ContentLength;
                if (length > limit || (expected != 0 && length.HasValue && length != expected)) throw InvalidRelease();

                using var stream = await reply.Content.ReadAsStreamAsync().ConfigureAwait(false);
                using var output = new MemoryStream(expected);
                byte[] buffer = new byte[65536];
                int percent = 0;
                while (true)
                {
                    timeout.CancelAfter(idle);
                    int count = await stream.ReadAsync(buffer, 0, buffer.Length, timeout.Token).ConfigureAwait(false);
                    if (count == 0) break;
                    if (output.Length + count > limit) throw InvalidRelease();
                    output.Write(buffer, 0, count);
                    int current = (int)Math.Min(99, output.Length * 100 / limit);
                    if (current > percent) progress?.Invoke(percent = current);
                }
                timeout.Token.ThrowIfCancellationRequested();
                if (expected == 0) return output.ToArray();
                if (output.Length != expected) throw new UserError("The Windows download was incomplete. Try again.");
                return output.GetBuffer();
            }
        }
        catch (Exception) when (timeout.IsCancellationRequested)
        {
            ct.ThrowIfCancellationRequested();
            throw new UserError("GitHub took too long to respond. Try again later.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or WebException or FormatException)
        {
            throw new UserError("Could not reach GitHub. Check your connection and try again.");
        }
    }
}
