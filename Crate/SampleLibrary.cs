using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Crate
{
    internal static class SampleLibrary
    {
        public const string Root = @"D:\Music";
        const int Rate = 22050;
        static readonly (string Artist, string Album, int Year, string Titles)[] Records =
        {
            ("Amber Arc", "Glass Atlas", 2025, "Aperture|Mineral Blue|Winding Road|Parallax|Corner of the Sky|Hologram"),
            ("June Parade", "Soft Focus", 2024, "Apricot|Porch Light|Coming Up Roses|Starlings|Leave the Windows Open"),
            ("North Ferry", "Tidal Index", 2022, "Buoy Nine|Breakwater|Soundings|Gull Wing|At the Jetty|Brackish|Sea Legs"),
            ("Solenne", "Lilac Hours", 2026, "Bloom|The Long Way Back|Wild Honey|Plum Velvet|Lavender Fields|Afterglow"),
            ("Kaito Mori", "Paper Satellites", 2021, "In Orbit|Folded Wings|Washi|Rain on the Radio|Little Comet|Kite Strings"),
            ("Drift School", "Night Transit", 2025, "Neon Platform|End of the Line|Underpass|Window Seat|Temporary City|Night Bus|Transfer"),
            ("Oona Vale", "Small Weather", 2023, "Milk Glass|A Little Rain|Greenhouse|Hailstones|From the Attic|Mist in the Pines"),
            ("The Lanterns", "Meadow Tape", 2019, "Goldfinch|Long Grass|In the Clearing|Foxglove|Cicada Song"),
            ("Kaito Mori", "Blue Hour Maps", 2025, "Canal Walk|Kyoto in June|Steps to the River|Blue Ink|Sunday Market|Porcelain Moon"),
            ("North Ferry", "Salt Lines", 2024, "West of Here|Driftwood|Semaphore|Low Water|Home Port"),
            ("Amber Arc", "Slow Signal", 2020, "Airwaves|Distant Engines|Static Garden|Tower Lights|The Receiver|Spiral Staircase"),
            ("The Lanterns", "After the Orchard", 2024, "Yellow Pears|Tall Branches|Bumblebee|Rusted Gate|Summer Kitchen|Field Notes|Windfall"),
            ("June Parade", "Skylight", 2026, "Daybreak|Tangerine|Half Past Eight|First Coffee|Rooftop Garden|Good Morning Again"),
            ("Drift School", "Side Street Cinema", 2023, "Opening Credits|The Usher|Rain Check|Midnight Matinee|Last Showing"),
            ("Solenne", "Cedar Room", 2021, "Pale Linen|West Window|Dust Motions|Balsam|Quiet Company|Dappled Light|Sleeping House")
        };
        static readonly (string Name, int[] Tracks)[] Mixes =
        {
            ("Sunday Coffee", new[] { 75, 8, 37, 3, 63, 24, 85, 10 }),
            ("Last Train Home", new[] { 30, 80, 59, 31, 81, 1, 52, 36, 34, 66, 35 }),
            ("In the Stacks", new[] { 25, 19, 50, 83, 44, 6, 87, 40, 65, 27, 74, 21, 2 }),
            ("Low Tide", new[] { 12, 56, 38, 15, 22, 48, 55 })
        };

        public static List<Track> Tracks()
        {
            var tracks = new List<Track>();
            for (int i = 0; i < Records.Length; ++i)
            {
                var (artist, album, year, titles) = Records[i];
                int number = 0;
                foreach (string title in titles.Split('|'))
                {
                    int id = tracks.Count, seconds = 14 + id * 7 % 13;
                    string file = $"{++number:D2} - {title}.wav";
                    tracks.Add(new Track
                    {
                        Id = id.ToString(CultureInfo.InvariantCulture), Artist = artist, AlbumArtist = artist,
                        Album = album, Title = title, ArtistId = artist, AlbumId = "demo-" + i,
                        Thumb = "demo-" + i, ArtistThumb = "demo-" + i, Year = year, Number = number, Disc = 1,
                        File = Path.Combine(Root, artist, album, file), Part = "sample-" + id, Extension = "wav",
                        Duration = seconds, Size = 44 + seconds * Rate * 2
                    });
                }
            }
            return tracks;
        }

        public static List<Playlist> Playlists()
        {
            var tracks = Tracks();
            return Mixes.Select((mix, i) => new Playlist
            {
                Id = "mix-" + i, Title = mix.Name, Count = mix.Tracks.Length, Thumb = tracks[mix.Tracks[0]].Thumb
            }).ToList();
        }

        public static List<Track> Items(Playlist playlist)
        {
            var tracks = Tracks();
            int i = Array.FindIndex(Mixes, mix => mix.Name == playlist.Title);
            if (i < 0) throw new UserError("Unknown sample playlist.");
            return Mixes[i].Tracks.Select(index => tracks[index]).ToList();
        }

        // Four chords, expressed in semitones above the key of the piece.
        static readonly int[][] Chords =
        {
            new[] { 0, 4, 7, 11, 14 }, new[] { -3, 0, 4, 7, 14 },
            new[] { -7, 0, 4, 9, 12 }, new[] { -5, 2, 7, 9, 14 }
        };

        static float[] Render(int id, int length, CancellationToken ct)
        {
            var wave = new float[length];
            void Note(int start, int semitones, double level, bool bass)
            {
                double pitch = 220 * Math.Pow(2, (semitones + id * 7 % 12) / 12.0);
                double step = 2 * Math.PI * pitch / Rate;
                int sustain = bass ? length / 6 : Rate * 2, attack = bass ? Rate / 6 : Rate / 50;
                int count = Math.Min(sustain, length - start);
                for (int i = 0; i < count; ++i)
                {
                    double phase = i * step, decay = 1 - (double)i / sustain;
                    double envelope = Math.Min(1, (double)i / attack) * decay * decay;
                    wave[start + i] += (float)(level * envelope * (Math.Sin(phase) + 0.15 * Math.Sin(2.003 * phase)));
                }
            }
            for (int beat = 0; beat < 32; ++beat)
            {
                ct.ThrowIfCancellationRequested();
                var chord = Chords[(beat / 4 + id) % 4];
                int start = length * beat / 32;
                if (beat % 4 == 0) Note(start, chord[0] - 12, 0.23, true);
                int index = 1 + (beat * (id % 2 == 0 ? 1 : 3) + id + beat / 8) % 4;
                Note(start, chord[index], 0.24 - beat % 4 * 0.028, false);
            }
            int delay = length * 3 / 64;
            for (int i = delay; i < length; ++i) wave[i] += 0.24f * wave[i - delay];
            return wave;
        }

        public static async Task CopyAsync(Track track, Stream output, Action<long> progress, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            int id = int.Parse(track.Id, CultureInfo.InvariantCulture);
            var wave = Render(id, Rate * track.Duration, ct);
            using (var header = new BinaryWriter(output, Encoding.ASCII, leaveOpen: true))
            {
                header.Write(Encoding.ASCII.GetBytes("RIFF"));
                header.Write(36 + wave.Length * 2);
                header.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
                header.Write(16);
                header.Write((short)1);
                header.Write((short)1);
                header.Write(Rate);
                header.Write(Rate * 2);
                header.Write((short)2);
                header.Write((short)16);
                header.Write(Encoding.ASCII.GetBytes("data"));
                header.Write(wave.Length * 2);
            }
            byte[] buffer = new byte[65536];
            for (int offset = 0; offset < wave.Length; offset += buffer.Length / 2)
            {
                int count = Math.Min(wave.Length - offset, buffer.Length / 2);
                for (int i = 0; i < count; ++i)
                {
                    double fade = Math.Min(1, (double)(wave.Length - offset - i - 1) / Rate);
                    short pcm = (short)(Math.Max(-1, Math.Min(1, wave[offset + i] * fade)) * 32767);
                    buffer[i * 2] = (byte)pcm;
                    buffer[i * 2 + 1] = (byte)(pcm >> 8);
                }
                await output.WriteAsync(buffer, 0, count * 2, ct).ConfigureAwait(false);
                progress?.Invoke(44 + (offset + count) * 2);
            }
        }
    }
}
