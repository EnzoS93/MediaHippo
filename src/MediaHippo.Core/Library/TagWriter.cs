namespace MediaHippo.Core.Library;

/// <summary>I campi modificabili di un brano, come li scrive la finestra Proprietà.</summary>
public sealed record TrackTags(
    string Title, string Artist, string AlbumArtist, string Album, string Genre,
    int Year, int TrackNumber, int DiscNumber);

/// <summary>
/// Modifica comune a più brani: ogni campo null resta com'è in ciascun brano.
/// Con <see cref="NumberTracks"/> i brani vengono numerati 1, 2, 3… nell'ordine dato.
/// </summary>
public sealed record TagEdit(
    string? Artist = null, string? AlbumArtist = null, string? Album = null, string? Genre = null,
    int? Year = null, int? DiscNumber = null, bool NumberTracks = false)
{
    public bool IsEmpty => Artist is null && AlbumArtist is null && Album is null && Genre is null
                           && Year is null && DiscNumber is null && !NumberTracks;

    /// <summary>I tag finali di un brano dopo la modifica.</summary>
    public TrackTags ApplyTo(Track t, int position) => new(
        t.Title, Artist ?? t.Artist, AlbumArtist ?? t.AlbumArtist, Album ?? t.Album, Genre ?? t.Genre,
        Year ?? t.Year, NumberTracks ? position + 1 : t.TrackNumber, DiscNumber ?? t.DiscNumber);
}

/// <summary>Risultato di una modifica su più brani.</summary>
public sealed record TagEditResult(int Saved, IReadOnlyList<(Track Track, string Error)> Failed);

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

    /// <summary>Incorpora la copertina nel file al posto di quelle che c'erano.</summary>
    public static void WriteCover(string absolutePath, byte[] image)
    {
        using var file = TagLib.File.Create(absolutePath);
        var picture = new TagLib.Picture(new TagLib.ByteVector(image))
        {
            Type = TagLib.PictureType.FrontCover,
            MimeType = image.Length > 3 && image[0] == 0x89 && image[1] == 0x50 ? "image/png" : "image/jpeg",
            Description = "Front",
        };
        file.Tag.Pictures = [picture];
        file.Save();
    }

    /// <summary>Scrive i tag nel file e poi aggiorna brano, database e libreria in memoria.</summary>
    public static void Save(Track track, string absolutePath, TrackTags tags, LibraryDatabase database, MusicLibrary library)
    {
        Write(absolutePath, tags);
        Update(track, absolutePath, tags);
        database.UpsertTracks([track]);
        library.Apply([track]);
    }

    /// <summary>
    /// Applica la stessa modifica a più brani: scrive ogni file, poi aggiorna database e libreria
    /// in un colpo solo. I file che non si possono modificare vengono saltati e riportati.
    /// </summary>
    public static TagEditResult SaveMany(
        IReadOnlyList<Track> tracks, Func<Track, string> absolutePathOf, TagEdit edit,
        LibraryDatabase database, MusicLibrary library,
        IProgress<int>? progress = null, CancellationToken cancellationToken = default)
    {
        var saved = new List<Track>(tracks.Count);
        var failed = new List<(Track, string)>();
        for (var i = 0; i < tracks.Count; i++)
        {
            if (cancellationToken.IsCancellationRequested) break;
            var track = tracks[i];
            var path = absolutePathOf(track);
            var tags = edit.ApplyTo(track, i);
            try
            {
                if (!SameAs(track, tags))
                {
                    Write(path, tags);
                    Update(track, path, tags);
                    saved.Add(track);
                }
            }
            catch (Exception ex)
            {
                failed.Add((track, ex is IOException or UnauthorizedAccessException
                    ? "file in sola lettura o in uso da un altro programma"
                    : ex.Message));
            }
            progress?.Report(i + 1);
        }
        if (saved.Count > 0)
        {
            database.UpsertTracks(saved);
            library.Apply(saved);
        }
        return new TagEditResult(saved.Count, failed);
    }

    private static bool SameAs(Track t, TrackTags tags) =>
        tags.Artist.Trim() == t.Artist && tags.AlbumArtist.Trim() == t.AlbumArtist && tags.Album.Trim() == t.Album
        && tags.Genre.Trim() == t.Genre && tags.Year == t.Year && tags.TrackNumber == t.TrackNumber
        && tags.DiscNumber == t.DiscNumber;

    private static void Update(Track track, string absolutePath, TrackTags tags)
    {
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
    }

    private static string? NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Più valori si separano con ";" (come li mostra la libreria).</summary>
    private static string[] Split(string value) =>
        value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
