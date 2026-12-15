using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Crate
{
    // All requests go through this handler. No Plex account, network or user files are used.
    internal static class PlexTests
    {
        sealed class Handler : HttpMessageHandler
        {
            public Func<HttpRequestMessage, HttpResponseMessage> Respond;
            public int Requests;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                Requests++;
                Check(request.RequestUri.Scheme == "https", "HTTPS required");
                Check(Header(request, "X-Plex-Client-Identifier") == "test-client", "client identifier changed");
                Check(Header(request, "X-Plex-Product") == "Crate", "product missing");
                return Task.FromResult(Respond(request));
            }
        }

        static string Header(HttpRequestMessage request, string name) =>
            request.Headers.TryGetValues(name, out var values) ? values.Single() : "";
        static HttpResponseMessage Json(object value) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(new JavaScriptSerializer().Serialize(value), Encoding.UTF8, "application/json")
        };
        static HttpResponseMessage Bytes(params byte[] bytes) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(bytes)
        };
        static void Check(bool value, string reason)
        {
            if (!value) throw new Exception("Plex test failed: " + reason);
        }
        static async Task ExpectFailure(Func<Task> action, string reason)
        {
            try { await action(); }
            catch (UserError) { return; }
            throw new Exception("Plex test failed: " + reason);
        }

        public static async Task Run()
        {
            var http = new Handler();
            using var plex = new PlexClient("test-client", http);
            int polls = 0;
            string pin = "";
            http.Respond = request =>
            {
                Check(Header(request, "X-Plex-Token") == "" && request.Headers.CacheControl.NoStore, "PIN headers");
                if (request.Method == HttpMethod.Post)
                {
                    Check(request.RequestUri.PathAndQuery == "/api/v2/pins?strong=false", "short PIN");
                    var response = Json(new { id = 42, code = "AB21", expiresIn = 60 });
                    response.StatusCode = HttpStatusCode.Created;
                    return response;
                }
                Check(pin == "AB21" && request.RequestUri.AbsolutePath == "/api/v2/pins/42", "PIN polling");
                return Json(new { id = 42, authToken = ++polls == 2 ? "account-token" : null });
            };
            var token = await plex.LinkAsync(code => pin = code, default);
            Check(token == "account-token" && polls == 2, "pending and claimed PIN");
            http.Respond = request => Json(new { id = 42, code = "AB21", expiresIn = 0 });
            await ExpectFailure(() => plex.LinkAsync(_ => throw new Exception("Expired PIN displayed"), default), "expired PIN");

            http.Respond = request =>
            {
                Check(request.RequestUri.Host == "clients.plex.tv" && Header(request, "X-Plex-Token") == token,
                    "account token scope");
                return Json(new[] {
                    new { clientIdentifier = "srv", provides = "server,player", name = "Test server",
                        accessToken = "server-token", connections = new[] {
                            new { uri = "https://relay.plex.direct:443", relay = true, local = false },
                            new { uri = "https://wrong.example", relay = false, local = true },
                            new { uri = "http://insecure.plex.direct:32400", relay = false, local = true },
                            new { uri = "https://remote.plex.direct:32400", relay = false, local = false },
                            new { uri = "https://local.plex.direct:32400", relay = false, local = true }
                        } }
                });
            };
            var server = (await plex.ServersAsync(token, default)).Single();
            string serialized = new JavaScriptSerializer().Serialize(server);
            Check(!serialized.Contains("server-token") && !serialized.Contains("plex.direct"), "sensitive UI data");
            int attempts = 0;
            http.Respond = request =>
            {
                Check(Header(request, "X-Plex-Token") == "server-token", "server token scope");
                if (attempts++ == 0)
                {
                    Check(request.RequestUri.Host == "local.plex.direct", "local discovery priority");
                    throw new HttpRequestException();
                }
                Check(request.RequestUri.Host == "remote.plex.direct", "remote fallback");
                return Json(new { MediaContainer = new { Directory = new object[] {
                    new { key = "1", type = "artist", title = "Music", Location = new[] { new { path = @"D:\Music" } } },
                    new { key = "2", type = "movie", title = "Films" }
                } } });
            };
            var section = (await plex.SectionsAsync(server, default)).Single();
            Check(section.Id == "1" && section.Roots.Single() == @"D:\Music", "section filtering and paths");
            var item = new
            {
                type = "track", ratingKey = "301", grandparentTitle = "Artist", originalTitle = "Guest",
                parentTitle = "Album", grandparentRatingKey = "31", parentRatingKey = "32",
                title = "Track title", parentIndex = 2, index = 5, duration = 121000, year = 2019,
                parentThumb = "/library/metadata/32/thumb/456", grandparentThumb = "/library/metadata/31/thumb/345",
                Media = new[] { new { Part = new[] { new
                    { file = @"D:\Music\Side A\05.ogg", key = "/library/parts/46/123/file.ogg", size = 3 } } } }
            };
            http.Respond = request =>
            {
                Check(request.RequestUri.Host == "remote.plex.direct" &&
                    request.RequestUri.PathAndQuery == "/library/sections/1/all?type=10", "wrong tracks endpoint");
                Check(Header(request, "X-Plex-Token") == "server-token", "wrong server credential");
                var offset = Header(request, "X-Plex-Container-Start");
                Check(int.Parse(Header(request, "X-Plex-Container-Size")) > 0, "page size missing");
                if (offset == "0")
                {
                    var page = Json(new { MediaContainer = new { Metadata = new[] { item } } });
                    page.Headers.Add("X-Plex-Container-Total-Size", "2");
                    page.Headers.Add("X-Plex-Container-Start", "0");
                    return page;
                }
                Check(offset == "1", "server returned fewer items than requested");
                return Json(new { MediaContainer = new { totalSize = 2, Metadata = new[] {
                    new { type = "track", ratingKey = "302", title = "Offline media" }
                } } });
            };
            var counts = new List<int>();
            var tracks = await plex.TracksAsync(server, section, counts.Add, default);
            var track = tracks.First();
            Check(counts.SequenceEqual(new[] { 1, 2 }) && track.File == @"D:\Music\Side A\05.ogg" &&
                track.AlbumArtist == "Artist" && track.Artist == "Guest" && track.Extension == "ogg" &&
                track.Duration == 121 && track.Number == 5 && track.Disc == 2 && track.Size == 3 &&
                tracks.Last().Part == "" && tracks.Last().File == "", "track metadata or fabricated path");

            http.Respond = request => Json(new { MediaContainer = new { totalSize = 20, Metadata = new[] { item } } });
            int pageStart = http.Requests;
            await ExpectFailure(() => plex.TracksAsync(server, section, null, default), "repeated unnumbered page");
            Check(http.Requests == pageStart + 2, "repeated page did not stop promptly");

            http.Respond = request => Json(new { MediaContainer = new { Metadata = new object[] {
                new { ratingKey = "61", type = "playlist", playlistType = "audio", title = "Tape", leafCount = 2 },
                new { ratingKey = "62", type = "playlist", playlistType = "video", title = "Films" }
            } } });
            var playlist = (await plex.PlaylistsAsync(server, default)).Single();
            Check(playlist.Id == "61" && playlist.Count == 2, "audio playlists only");
            http.Respond = request =>
            {
                Check(request.RequestUri.AbsolutePath == "/playlists/61/items", "playlist contents endpoint");
                int offset = int.Parse(Header(request, "X-Plex-Container-Start"));
                return Json(new { MediaContainer = new { offset, totalSize = 2, Metadata = new[] { item } } });
            };
            var items = await plex.PlaylistTracksAsync(server, playlist, default);
            Check(items.Count == 2 && items.All(t => t.Id == "301"), "preserve repeated playlist tracks");

            http.Respond = request =>
            {
                Check(request.RequestUri.AbsolutePath == "/photo/:/transcode" &&
                    request.RequestUri.Query.Contains("width=300"), "artwork sizing");
                return Bytes(255, 216, 255, 217);
            };
            Check((await plex.ArtworkAsync(server, track.Thumb, default)).Length == 4, "artwork");
            using var file = new MemoryStream();
            http.Respond = request =>
            {
                Check(request.RequestUri.Host == "remote.plex.direct" &&
                    request.RequestUri.PathAndQuery == "/library/parts/46/123/file.ogg?download=1", "permission-aware download");
                return Bytes(1, 2, 3);
            };
            long progress = 0;
            await plex.CopyPartAsync(server, track, file, n => progress = n, default);
            Check(progress == 3 && file.ToArray().SequenceEqual(new byte[] { 1, 2, 3 }), "original bytes and progress");
            http.Respond = request =>
            {
                Check(request.RequestUri.PathAndQuery == "/library/parts/46/file.ogg?download=1", "part without timestamp");
                return Bytes(4, 5, 6);
            };
            await plex.CopyPartAsync(server, new Track { Part = "/library/parts/46/file.ogg" }, Stream.Null, null, default);
            http.Respond = request => Bytes(1);
            await ExpectFailure(() => plex.CopyPartAsync(server, track, file, null, default), "truncated download");
            http.Respond = request => new HttpResponseMessage(HttpStatusCode.Forbidden);
            int before = http.Requests;
            await ExpectFailure(() => plex.CopyPartAsync(server, track, file, null, default), "forbidden download");
            Check(http.Requests == before + 1, "no fallback after permission denial");
            before = http.Requests;
            await ExpectFailure(() => plex.CopyPartAsync(server, tracks.Last(), file, null, default), "missing part");
            await ExpectFailure(() => plex.ArtworkAsync(server, "https://wrong.example/image", default), "external artwork");
            Check(http.Requests == before && file.Length == 3, "invalid paths and failed downloads");
            using var cancel = new CancellationTokenSource();
            http.Respond = request => { cancel.Cancel(); return Bytes(1, 2, 3); };
            try
            {
                await plex.CopyPartAsync(server, track, file, null, cancel.Token);
                throw new Exception("Plex ignored cancellation");
            }
            catch (OperationCanceledException) { Check(file.Length == 3, "late response wrote data after cancellation"); }
        }
    }
}
