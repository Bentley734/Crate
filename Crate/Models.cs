using System;

namespace Crate
{
    internal sealed class UserError : Exception
    {
        public UserError(string message) : base(message) { }
    }

    internal sealed class Track
    {
        public string Id = "", Title = "", Artist = "", Album = "", AlbumArtist = "";
        public string ArtistId = "", AlbumId = "", Thumb = "", ArtistThumb = "";
        public string File = "", Part = "", Extension = "";
        public int Year, Number, Disc, Duration;
        public long Size;
    }

    internal sealed class Playlist
    {
        public string Id = "", Title = "", Thumb = "";
        public int Count;
    }
}
