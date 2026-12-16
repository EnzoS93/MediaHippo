namespace MediaHippo.Core.Library;

/// <summary>I campi modificabili di un brano, come li scrive la finestra Proprietà.</summary>
public sealed record TrackTags(
    string Title, string Artist, string AlbumArtist, string Album, string Genre,
    int Year, int TrackNumber, int DiscNumber);

/// <summary>Scrive i tag nel file con TagLib# e allinea la libreria.</summary>
public static class TagWriter
{
    /// <summary>
    /// Scrive i tag nel file. Lancia IOException o UnauthorizedAccessException se il file
    /// non si può modificare (sola lettura, protetto, in uso da un altro programma).
    /// </summary>
    public static void Write(string absolutePath, TrackTags tags)
    {
        using var file = TagLib.File.Create(absolutePath);
        var tag = file.Tag;
        tag.Title = NullIfEmpty(tags.Title);
        tag.Performers = Split(tags.Artist);
        tag.AlbumArtists = Split(tags.AlbumArtist);
        tag.Album = NullIfEmpty(tags.Album);
        tag.Genres = Split(tags.Genre);
        tag.Year = (uint)Math.Max(0, tags.Year);
        tag.Track = (uint)Math.Max(0, tags.TrackNumber);
        tag.Disc = (uint)Math.Max(0, tags.DiscNumber);
        file.Save();
    }

    /// <summary>Scrive i tag nel file e poi aggiorna brano, database e libreria in memoria.</summary>
    public static void Save(Track track, string absolutePath, TrackTags tags, LibraryDatabase database, MusicLibrary library)
    {
        Write(absolutePath, tags);
        var info = new FileInfo(absolutePath);
        track.Title = string.IsNullOrWhiteSpace(tags.Title) ? Path.GetFileNameWithoutExtension(absolutePath) : tags.Title.Trim();
        track.Artist = tags.Artist.Trim();
        track.AlbumArtist = tags.AlbumArtist.Trim();
        track.Album = tags.Album.Trim();
        track.Genre = tags.Genre.Trim();
        track.Year = tags.Year;
        track.TrackNumber = tags.TrackNumber;
        track.DiscNumber = tags.DiscNumber;
        track.FileSize = info.Length;
        track.ModifiedTicks = info.LastWriteTimeUtc.Ticks;
        database.UpsertTracks([track]);
        library.Apply([track]);
    }

    private static string? NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Più valori si separano con ";" (come li mostra la libreria).</summary>
    private static string[] Split(string value) =>
        value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
