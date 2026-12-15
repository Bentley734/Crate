using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Fields = System.Collections.Generic.Dictionary<string, object>;

namespace Crate
{
    internal sealed class Server
    {
        public string Id, Name;

        // These stay in the native process. Only Id and Name are serialized.
        internal string Token;
        internal Uri[] Connections;
        internal Uri Working;

        internal Uri Address(string path) =>
            new Uri(Working ?? throw new UserError("Select a Plex server first."), path);
    }

    internal sealed class Section
    {
        public string Id, Name;
        public string[] Roots = Array.Empty<string>();
    }

    internal sealed class PlexClient : IDisposable
    {
        const int PageSize = 400;
        const int MaxJson = 16 * 1024 * 1024;
        const string PinExpired = "Your Plex code expired. Connect again to get a new code.";
        readonly string clientId;
        readonly HttpClient http;

        public PlexClient(string clientId, HttpMessageHandler handler = null)
        {
            this.clientId = clientId;
            http = new HttpClient(handler ?? new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                MaxConnectionsPerServer = 8,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            }) { Timeout = Timeout.InfiniteTimeSpan };
        }

        public void Dispose() => http.Dispose();

        static object Get(Fields row, string name) => row != null && row.TryGetValue(name, out var v) ? v : null;
        static string Text(Fields row, string name) => Convert.ToString(Get(row, name), CultureInfo.InvariantCulture) ?? "";
        static int Number(Fields row, string name, int fallback = 0) =>
            int.TryParse(Text(row, name), out var n) && n >= 0 ? n : fallback;
        static IEnumerable<Fields> Rows(object array) =>
            (array as object[] ?? Array.Empty<object>()).OfType<Fields>();
        static bool IsId(string value) => Regex.IsMatch(value, @"^[1-9][0-9]{0,19}\z");
        static bool IsToken(string value) => !string.IsNullOrEmpty(value) && value.Length <= 8192 &&
            value.All(c => c >= 33 && c <= 126);
        static int Header(HttpResponseMessage reply, string key) =>
            reply.Headers.TryGetValues(key, out var values) && int.TryParse(values.FirstOrDefault(), out var n) ? n : -1;

        // Stream everything, including JSON, so chunked responses obey the same size limits.
        // The timeout measures inactivity, allowing slow downloads to continue making progress.
        async Task<(int offset, int total)> ReceiveAsync(Uri uri, string token, Stream output, string accept,
            long limit, CancellationToken ct, int seconds, int offset = -1, HttpMethod method = null,
            long expected = 0, Action<long> progress = null)
        {
            using var request = new HttpRequestMessage(method ?? HttpMethod.Get, uri);
            request.Headers.Add("Accept", accept);
            request.Headers.Add("X-Plex-Client-Identifier", clientId);
            request.Headers.Add("X-Plex-Product", "Crate");
            request.Headers.Add("X-Plex-Version", UpdateService.Current.ToString());
            request.Headers.Add("X-Plex-Platform", "Windows");
            request.Headers.Add("X-Plex-Device", "Windows");
            request.Headers.Add("X-Plex-Device-Name", "Crate");
            if (token != null) request.Headers.Add("X-Plex-Token", token);
            if (uri.Host == "plex.tv")
                request.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true, NoCache = true };
            if (offset >= 0)
            {
                request.Headers.Add("X-Plex-Container-Start", offset.ToString(CultureInfo.InvariantCulture));
                request.Headers.Add("X-Plex-Container-Size", PageSize.ToString(CultureInfo.InvariantCulture));
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var idle = TimeSpan.FromSeconds(seconds);
            timeout.CancelAfter(idle);
            try
            {
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                    timeout.Token).ConfigureAwait(false);
                using var stop = timeout.Token.Register(response.Dispose);
                timeout.Token.ThrowIfCancellationRequested();
                var status = response.StatusCode;
                bool download = uri.AbsolutePath.StartsWith("/library/parts/", StringComparison.Ordinal);
                if (status == HttpStatusCode.Unauthorized)
                    throw new UserError("Plex rejected the sign-in. Disconnect and reconnect your account.");
                if (status == HttpStatusCode.Forbidden)
                    throw new UserError(download ? "This Plex server does not allow your account to download this file."
                        : "Your Plex account does not have access to this item.");
                if (uri.Host == "plex.tv" && (status == HttpStatusCode.NotFound || status == HttpStatusCode.Gone))
                    throw new UserError(PinExpired);
                // A successful PIN creation can return 201. Never accept a partial file as a complete download.
                if (!response.IsSuccessStatusCode || (download && status != HttpStatusCode.OK) || response.Content == null)
                    throw new UserError($"Plex could not complete this request (HTTP {(int)status}).");

                var headers = response.Content.Headers;
                long length = headers.ContentLength ?? -1;
                if (download)
                {
                    string type = headers.ContentType?.MediaType ?? "";
                    if (type.StartsWith("text/", StringComparison.OrdinalIgnoreCase) ||
                        type.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ||
                        type == "application/json" || type == "application/xml")
                        throw new UserError("Plex did not return an audio file.");
                    if (expected > 0 && length >= 0 && expected != length)
                        throw new UserError("The file size changed on Plex. Refresh your library and try again.");
                }
                if (length > limit) throw new UserError("The Plex response was larger than expected.");

                using var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                var buffer = new byte[65536];
                long count = 0;
                while (true)
                {
                    timeout.CancelAfter(idle);
                    int read = await input.ReadAsync(buffer, 0, buffer.Length, timeout.Token).ConfigureAwait(false);
                    if (read == 0) break;
                    count += read;
                    if (count > limit) throw new UserError("The Plex response was larger than expected.");
                    await output.WriteAsync(buffer, 0, read, timeout.Token).ConfigureAwait(false);
                    progress?.Invoke(count);
                }
                timeout.Token.ThrowIfCancellationRequested();
                if (count == 0 || (length >= 0 && count != length) || (expected > 0 && count != expected))
                    throw new UserError("Plex returned an incomplete file. Please retry.");
                return (Header(response, "X-Plex-Container-Start"), Header(response, "X-Plex-Container-Total-Size"));
            }
            catch (Exception) when (timeout.IsCancellationRequested)
            {
                ct.ThrowIfCancellationRequested();
                throw new UserError("Plex took too long to respond. Please retry.");
            }
            catch (HttpRequestException)
            {
                throw new UserError("Could not connect to Plex. Check your network and try again.");
            }
        }

        async Task<object> JsonAsync(Uri uri, string token, CancellationToken ct,
            int seconds = 30, int offset = -1, HttpMethod method = null)
        {
            using var output = new MemoryStream();
            var page = await ReceiveAsync(uri, token, output, "application/json", MaxJson,
                ct, seconds, offset, method).ConfigureAwait(false);
            try
            {
                var serializer = new JavaScriptSerializer { MaxJsonLength = MaxJson };
                var data = serializer.DeserializeObject(Encoding.UTF8.GetString(output.GetBuffer(), 0, (int)output.Length));
                if (data is Fields root && Get(root, "MediaContainer") is Fields container)
                {
                    if (page.offset >= 0) container["offset"] = page.offset;
                    if (page.total >= 0) container["totalSize"] = page.total;
                    return container;
                }
                return data;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException)
            {
                throw new UserError("Plex returned unreadable library data.");
            }
        }

        public async Task<string> LinkAsync(Action<string> showPin, CancellationToken ct)
        {
            var pin = await JsonAsync(new Uri("https://plex.tv/api/v2/pins?strong=false"), null,
                ct, method: HttpMethod.Post).ConfigureAwait(false) as Fields;
            string id = Text(pin, "id"), code = Text(pin, "code");
            if (!IsId(id) || !Regex.IsMatch(code, @"^[A-Za-z0-9]{4}\z"))
                throw new UserError("Plex returned an invalid link code.");
            int seconds = Math.Min(900, Number(pin, "expiresIn", 300));
            if (seconds == 0) throw new UserError(PinExpired);
            var expiry = DateTime.UtcNow.AddSeconds(seconds);
            ct.ThrowIfCancellationRequested();
            showPin(code);
            var poll = new Uri("https://plex.tv/api/v2/pins/" + id);
            while (DateTime.UtcNow < expiry)
            {
                await Task.Delay(1000, ct).ConfigureAwait(false);
                if (DateTime.UtcNow >= expiry) break;
                var reply = await JsonAsync(poll, null, ct, seconds: 12).ConfigureAwait(false) as Fields;
                ct.ThrowIfCancellationRequested();
                if (Text(reply, "id") != id) throw new UserError("Plex returned an unrelated sign-in response.");
                string token = Text(reply, "authToken");
                if (token.Length != 0)
                {
                    if (!IsToken(token)) throw new UserError("Plex returned an invalid sign-in.");
                    return token;
                }
                if (Number(reply, "expiresIn", 1) == 0) break;
            }
            throw new UserError(PinExpired);
        }

        static Uri SecureAddress(Fields connection)
        {
            string value = Text(connection, "uri");
            return value.Length <= 2048 && Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
                uri.Scheme == Uri.UriSchemeHttps && uri.Host.EndsWith(".plex.direct", StringComparison.OrdinalIgnoreCase) &&
                uri.UserInfo == "" && uri.PathAndQuery == "/" && uri.Fragment == "" ? uri : null;
        }

        public async Task<List<Server>> ServersAsync(string accountToken, CancellationToken ct)
        {
            if (!IsToken(accountToken)) throw new UserError("Connect your Plex account first.");
            var uri = new Uri("https://clients.plex.tv/api/v2/resources?includeHttps=1&includeRelay=1&includeIPv6=1");
            var resources = await JsonAsync(uri, accountToken, ct).ConfigureAwait(false);
            var servers = new Dictionary<string, Server>();
            foreach (var row in Rows(resources))
            {
                string id = Text(row, "clientIdentifier"), token = Text(row, "accessToken");
                if (!Text(row, "provides").Split(',').Any(p => p.Trim() == "server") || !IsToken(token) ||
                    !Regex.IsMatch(id, @"^[A-Za-z0-9._-]{1,200}\z")) continue;
                var connections = Rows(Get(row, "connections"))
                    .OrderBy(r => Get(r, "relay") is true ? 2 : Get(r, "local") is true ? 0 : 1)
                    .Select(SecureAddress).Where(address => address != null).Distinct().ToArray();
                if (connections.Length > 0)
                    servers[id] = new Server { Id = id, Name = Text(row, "name"), Token = token, Connections = connections };
            }
            return servers.Values.OrderBy(server => server.Name).ToList();
        }

        public async Task<List<Section>> SectionsAsync(Server server, CancellationToken ct)
        {
            foreach (var uri in server.Connections.OrderBy(address => address == server.Working ? 0 : 1))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var data = await JsonAsync(new Uri(uri, "/library/sections"), server.Token, ct,
                        seconds: 8).ConfigureAwait(false) as Fields;
                    if (data == null || (!data.ContainsKey("Directory") && Number(data, "size", -1) != 0)) continue;
                    var sections = Rows(Get(data, "Directory"))
                        .Where(row => Text(row, "type") == "artist" && IsId(Text(row, "key")))
                        .Select(row => new Section
                        {
                            Id = Text(row, "key"), Name = Text(row, "title"),
                            Roots = Rows(Get(row, "Location")).Select(loc => Text(loc, "path"))
                                .Where(path => path.Length > 0).Distinct().ToArray()
                        }).OrderBy(section => section.Name).ToList();
                    ct.ThrowIfCancellationRequested();
                    server.Working = uri;
                    return sections;
                }
                catch (Exception error) when (error is UserError || error is IOException)
                {
                    // A local address can be unreachable when away from home. Try remote, then relay.
                }
            }
            ct.ThrowIfCancellationRequested();
            throw new UserError("Could not reach this Plex server over HTTPS. Check the server and refresh.");
        }

        async Task<List<T>> ListAsync<T>(Server server, string path, Func<Fields, T> parse,
            Action<int> reportCount, CancellationToken ct) where T : class
        {
            var results = new List<T>();
            int start = 0, total = -1;
            var pageKeys = new HashSet<string>();
            var uri = server.Address(path);
            while (true)
            {
                var data = await JsonAsync(uri, server.Token, ct, offset: start).ConfigureAwait(false) as Fields;
                ct.ThrowIfCancellationRequested();
                int offset = Number(data, "offset", -1);
                total = Number(data, "totalSize", total);
                if (data == null || (offset >= 0 && offset != start) ||
                    (!data.ContainsKey("Metadata") && Number(data, "size", -1) != 0))
                    throw new UserError("Plex returned an unexpected library page. Refresh and try again.");
                var rows = Rows(Get(data, "Metadata")).ToArray();
                // When the server omits its offset, guard against re-reading the same page.
                // playlistItemID distinguishes separate occurrences of the same track.
                if (total >= 0 && rows.Length > 0)
                {
                    string key = string.Join("|", rows.Select(r => Text(r, "ratingKey") + "." + Text(r, "playlistItemID")));
                    if (!pageKeys.Add(key) && offset < 0)
                        throw new UserError("Plex repeated a library page. Refresh and try again.");
                }
                foreach (var row in rows)
                {
                    var item = parse(row);
                    if (item != null) results.Add(item);
                }
                reportCount?.Invoke(results.Count);
                start += rows.Length;
                if (total >= 0 ? start >= total : offset < 0 || rows.Length < PageSize) return results;
                if (rows.Length == 0) throw new UserError("Plex returned an incomplete library. Refresh and try again.");
            }
        }

        static bool IsArt(string path) => path.Length < 180 && Regex.IsMatch(path,
            @"^/(?:library/metadata/[0-9]+/thumb|playlists/[0-9]+/composite)(?:/[0-9]+)?\z");
        static bool IsPart(string path) => path.Length < 1024 && Regex.IsMatch(path,
            @"^/library/parts/[0-9]+/(?:[0-9]+/)?[A-Za-z0-9_.-]+\.[A-Za-z0-9]{1,12}\z");
        static string Art(Fields row, params string[] names) =>
            names.Select(name => Text(row, name)).FirstOrDefault(IsArt) ?? "";

        static Track ReadTrack(Fields row)
        {
            string id = Text(row, "ratingKey");
            if (Text(row, "type") != "track" || !IsId(id)) return null;
            var parts = Rows(Get(row, "Media")).SelectMany(media => Rows(Get(media, "Part"))).ToArray();
            var part = parts.FirstOrDefault(p => Get(p, "accessible") is not false &&
                Get(p, "exists") is not false && IsPart(Text(p, "key")));
            string key = Text(part, "key"), albumArtist = Text(row, "grandparentTitle");
            string artist = Text(row, "originalTitle");
            long.TryParse(Text(part, "size"), out long size);
            return new Track
            {
                Id = id, Title = Text(row, "title"), Album = Text(row, "parentTitle"), AlbumArtist = albumArtist,
                Artist = string.IsNullOrWhiteSpace(artist) ? albumArtist : artist,
                ArtistId = Text(row, "grandparentRatingKey"), AlbumId = Text(row, "parentRatingKey"),
                Thumb = Art(row, "parentThumb", "thumb"), ArtistThumb = Art(row, "grandparentThumb"),
                File = Text(part ?? parts.FirstOrDefault(), "file"), Part = key,
                Extension = Path.GetExtension(key).TrimStart('.').ToLowerInvariant(),
                Year = Number(row, "parentYear", Number(row, "year")), Number = Number(row, "index"),
                Disc = Number(row, "parentIndex"), Duration = (int)Math.Round(Number(row, "duration") / 1000.0),
                Size = Math.Max(0, size)
            };
        }

        public Task<List<Track>> TracksAsync(Server server, Section section, Action<int> reportCount, CancellationToken ct)
        {
            if (!IsId(section.Id)) throw new UserError("Select a music library first.");
            return ListAsync(server, $"/library/sections/{section.Id}/all?type=10", ReadTrack, reportCount, ct);
        }

        public Task<List<Playlist>> PlaylistsAsync(Server server, CancellationToken ct) =>
            ListAsync(server, "/playlists?type=15&playlistType=audio", row =>
                Text(row, "type") == "playlist" && Text(row, "playlistType") == "audio" && IsId(Text(row, "ratingKey"))
                ? new Playlist
                {
                    Id = Text(row, "ratingKey"), Title = Text(row, "title"), Thumb = Art(row, "composite", "thumb"),
                    Count = Number(row, "leafCount")
                } : null, null, ct);

        public Task<List<Track>> PlaylistTracksAsync(Server server, Playlist playlist, CancellationToken ct)
        {
            if (!IsId(playlist.Id)) throw new UserError("Select a playlist first.");
            return ListAsync(server, $"/playlists/{playlist.Id}/items", ReadTrack, null, ct);
        }

        public async Task<byte[]> ArtworkAsync(Server server, string path, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(path) || !IsArt(path)) throw new UserError("Artwork is unavailable.");
            var uri = server.Address("/photo/:/transcode?width=300&height=300&upscale=0&format=jpg&url=" +
                Uri.EscapeDataString(path));
            using var output = new MemoryStream();
            await ReceiveAsync(uri, server.Token, output, "image/jpeg", 2 * 1024 * 1024, ct, 12).ConfigureAwait(false);
            var data = output.ToArray();
            if (data.Length < 3 || data[0] != 255 || data[1] != 216 || data[2] != 255)
                throw new UserError("Artwork is unavailable.");
            return data;
        }

        public async Task CopyPartAsync(Server server, Track track, Stream output, Action<long> bytesWritten, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(track.Part) || !IsPart(track.Part))
                throw new UserError("Plex has no accessible original file for this track.");
            // Asking for a download lets Plex enforce the server owner's download permissions.
            var uri = server.Address(track.Part + "?download=1");
            await ReceiveAsync(uri, server.Token, output, "*/*", track.Size > 0 ? track.Size : long.MaxValue,
                ct, 60, expected: track.Size, progress: bytesWritten).ConfigureAwait(false);
        }
    }
}
