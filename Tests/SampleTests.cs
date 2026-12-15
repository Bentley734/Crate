using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Crate
{
    internal static class SampleTests
    {
        static void Check(bool ok, string reason)
        {
            if (!ok) throw new Exception("Sample library: " + reason);
        }

        public static async Task Run()
        {
            var tracks = SampleLibrary.Tracks();
            Check(tracks.Count == 90 && tracks.Select(t => t.Id).Distinct().Count() == tracks.Count, "unique tracks");
            Check(tracks.Select(t => t.ArtistId).Distinct().Count() == 8 &&
                  tracks.Select(t => t.AlbumId).Distinct().Count() == 15, "artist and album counts");
            Check(tracks.All(t => t.File.StartsWith(SampleLibrary.Root + "\\" + t.Artist + "\\" + t.Album + "\\") &&
                  t.File.EndsWith(".wav") && t.Duration >= 14 && t.Duration <= 26 &&
                  t.Size == t.Duration * 44100 + 44), "paths, durations and byte counts");
            var playlists = SampleLibrary.Playlists();
            Check(playlists.Count == 4 && playlists.All(p => p.Count == SampleLibrary.Items(p).Count &&
                  p.Thumb == SampleLibrary.Items(p).First().Thumb), "playlist contents");

            byte[] previous = null;
            foreach (var track in new[] { tracks.First(), tracks.Last() })
            {
                using var stream = new MemoryStream();
                long progress = 0;
                await SampleLibrary.CopyAsync(track, stream, bytes => progress = bytes, CancellationToken.None);
                var bytes = stream.ToArray();
                Check(bytes.Length == track.Size && progress == track.Size && stream.CanWrite, "stream length and ownership");
                Check(Encoding.ASCII.GetString(bytes, 0, 4) == "RIFF" && Encoding.ASCII.GetString(bytes, 8, 8) == "WAVEfmt " &&
                      BitConverter.ToInt32(bytes, 4) == bytes.Length - 8 && BitConverter.ToInt32(bytes, 24) == 22050 &&
                      BitConverter.ToInt16(bytes, 34) == 16 && BitConverter.ToInt32(bytes, 40) == bytes.Length - 44, "WAV header");
                Check(bytes.Skip(44).Any(b => b != 0) && BitConverter.ToInt16(bytes, bytes.Length - 2) == 0 &&
                      (previous == null || !bytes.Skip(44).Take(1024).SequenceEqual(previous.Skip(44).Take(1024))),
                      "distinct music with a fade to silence");
                previous = bytes;
            }
            try
            {
                await SampleLibrary.CopyAsync(tracks.First(), Stream.Null, null, new CancellationToken(true));
                Check(false, "canceled rendering");
            }
            catch (OperationCanceledException) { }
        }
    }
}
