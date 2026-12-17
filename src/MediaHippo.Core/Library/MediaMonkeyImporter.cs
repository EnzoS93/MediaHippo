using Microsoft.Data.Sqlite;

namespace MediaHippo.Core.Library;

public sealed record MediaMonkeyImportOptions
{
    /// <summary>Importa valutazioni, numero di ascolti, ultimo ascolto e data di aggiunta.</summary>
    public bool ImportStatistics { get; init; } = true;

    /// <summary>Importa le playlist manuali e quelle automatiche (convertendo le regole).</summary>
    public bool ImportPlaylists { get; init; } = true;

    /// <summary>Sovrascrive titolo, artisti, album, genere e anno con i valori di MediaMonkey.</summary>
    public bool OverwriteTags { get; init; }
}

public sealed record MediaMonkeyImportResult(
    int SongsInMediaMonkey,
    int Matched,
    int NotFound,
    int StatisticsUpdated,
    int TagsUpdated,
    int PlaylistsImported,
    int AutoPlaylistsImported,
    IReadOnlyList<string> AutoPlaylistsWithSkippedRules,
    int GainsImported,
    IReadOnlyList<string> NotFoundSamples);

/// <summary>
/// Importa dal database di MediaMonkey 4/5 (MM.DB, MM5.DB) le proprietà che non stanno nei file:
/// valutazioni, ascolti, date e playlist. I brani vengono abbinati per percorso (ignorando la
/// lettera di unità) e, se la musica è stata spostata, per nome del file e dimensione.
/// Il database di MediaMonkey viene aperto in sola lettura.
/// </summary>
public sealed class MediaMonkeyImporter
{
    // MediaMonkey salva le date come TDateTime di Delphi: giorni dal 30/12/1899.
    private static readonly DateTime DelphiEpoch = new(1899, 12, 30, 0, 0, 0, DateTimeKind.Utc);

    private readonly LibraryDatabase _database;
    private readonly MusicLibrary _library;

    public MediaMonkeyImporter(LibraryDatabase database, MusicLibrary library)
    {
        _database = database;
        _library = library;
    }

    public MediaMonkeyImportResult Import(string mediaMonkeyDbPath, MediaMonkeyImportOptions options, Func<string, string>? toAbsolute = null)
    {
        toAbsolute ??= p => p;
        using var mm = Open(mediaMonkeyDbPath);
        var songColumns = Columns(mm, "Songs");
        if (!songColumns.Contains("SongPath"))
            throw new InvalidDataException("Il file scelto non sembra un database di MediaMonkey (manca la tabella Songs).");

        var songs = ReadSongs(mm, songColumns);

        // Indici dei brani di MediaHippo: percorso senza unità, e nome file + dimensione.
        var tracks = _library.Snapshot();
        var byPath = new Dictionary<string, Track>(StringComparer.OrdinalIgnoreCase);
        var byNameAndSize = new Dictionary<(string, long), Track?>();
        foreach (var t in tracks)
        {
            var absolute = toAbsolute(t.Path);
            byPath.TryAdd(WithoutDrive(absolute), t);
            var key = (FileNameOf(absolute).ToLowerInvariant(), t.FileSize);
            // Se due file hanno stesso nome e dimensione l'abbinamento è ambiguo: lo si scarta.
            byNameAndSize[key] = byNameAndSize.ContainsKey(key) ? null : t;
        }

        var matchedById = new Dictionary<long, Track>();
        var notFound = new List<string>();
        var missing = new List<Track>();
        foreach (var song in songs)
        {
            var path = WithoutDrive(song.Path);
            if (!byPath.TryGetValue(path, out var track))
            {
                var name = FileNameOf(song.Path).ToLowerInvariant();
                if (byNameAndSize.TryGetValue((name, song.FileLength), out var candidate) && candidate is not null)
                    track = candidate;
            }
            if (track is null)
            {
                if (notFound.Count < 20) notFound.Add(song.Path);
                missing.Add(new Track
                {
                    Path = song.Path, FileSize = song.FileLength, Title = song.Title ?? "", Artist = song.Artist ?? "",
                    AlbumArtist = song.AlbumArtist ?? "", Album = song.Album ?? "", Genre = song.Genre ?? "", Year = song.Year,
                    DurationMs = song.DurationMs, Rating = song.Rating ?? 0, PlayCount = song.PlayCount,
                    LastPlayedTicks = song.LastPlayed?.Ticks ?? 0,
                });
                continue;
            }
            matchedById[song.Id] = track;
        }

        var statsUpdated = 0;
        var tagsUpdated = 0;
        var updates = new List<Track>();
        foreach (var song in songs)
        {
            if (!matchedById.TryGetValue(song.Id, out var track)) continue;
            var changed = false;
            if (options.ImportStatistics)
            {
                if (song.Rating is { } rating && rating != track.Rating) { track.Rating = rating; changed = true; }
                if (song.PlayCount > track.PlayCount) { track.PlayCount = song.PlayCount; changed = true; }
                if (song.LastPlayed is { } last && last.Ticks > track.LastPlayedTicks) { track.LastPlayedTicks = last.Ticks; changed = true; }
                if (song.Added is { } added && (track.AddedTicks == 0 || added.Ticks < track.AddedTicks)) { track.AddedTicks = added.Ticks; changed = true; }
                if (changed) statsUpdated++;
            }
            if (options.OverwriteTags && ApplyTags(song, track))
            {
                tagsUpdated++;
                changed = true;
            }
            if (changed) updates.Add(track);
        }
        _database.UpdateImportedProperties(updates, options.OverwriteTags);
        // Si ritrovano nel pannello Salute, con voto e ascolti che avevano in MediaMonkey.
        _database.ReplaceMediaMonkeyMissing(missing);

        // Volume uniforme: i valori analizzati da MediaMonkey servono solo ai brani che non ne hanno già.
        var gains = new List<Track>();
        foreach (var song in songs)
        {
            if (song.TrackGain is null || !matchedById.TryGetValue(song.Id, out var track) || track.TrackGain is not null) continue;
            track.TrackGain = song.TrackGain;
            track.AlbumGain ??= song.AlbumGain;
            track.Peak ??= song.Peak;
            gains.Add(track);
        }
        _database.SaveGains(gains);

        var playlists = (Imported: 0, AutoImported: 0, Partial: new List<string>());
        if (options.ImportPlaylists && Columns(mm, "Playlists").Contains("PlaylistName"))
            playlists = ImportPlaylists(mm, matchedById);

        _library.Load();
        return new MediaMonkeyImportResult(songs.Count, matchedById.Count, songs.Count - matchedById.Count,
            statsUpdated, tagsUpdated, playlists.Imported, playlists.AutoImported, playlists.Partial, gains.Count, notFound);
    }

    // ---------- Lettura del database di MediaMonkey ----------

    private sealed record MmSong(
        long Id, string Path, long FileLength, int? Rating, int PlayCount, DateTime? LastPlayed, DateTime? Added,
        string? Title, string? Artist, string? AlbumArtist, string? Album, string? Genre, int Year,
        double? TrackGain, double? AlbumGain, double? Peak, int DurationMs);

    private static SqliteConnection Open(string path)
    {
        var builder = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false };
        var connection = new SqliteConnection(builder.ToString());
        connection.Open();
        // MediaMonkey usa una collation proprietaria: va registrata per poter leggere le tabelle.
        connection.CreateCollation("IUNICODE", (a, b) => string.Compare(a, b, StringComparison.CurrentCultureIgnoreCase));
        return connection;
    }

    private static HashSet<string> Columns(SqliteConnection connection, string table)
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info(\"{table}\");";
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) columns.Add(reader.GetString(1));
        return columns;
    }

    private static List<MmSong> ReadSongs(SqliteConnection mm, HashSet<string> columns)
    {
        string Col(string name, string fallback = "NULL") => columns.Contains(name) ? $"\"{name}\"" : fallback;
        var hasMedias = Columns(mm, "Medias").Contains("DriveLetter") && columns.Contains("IDMedia");

        using var cmd = mm.CreateCommand();
        cmd.CommandText = $"""
            SELECT s.ID, s.SongPath, {Col("FileLength", "0")}, {Col("Rating")}, {Col("PlayCounter", "0")},
                   {Col("LastTimePlayed")}, {Col("DateAdded")}, {Col("SongTitle")}, {Col("Artist")},
                   {Col("AlbumArtist")}, {Col("Album")}, {Col("Genre")}, {Col("Year", "0")},
                   {(hasMedias ? "m.DriveLetter" : "NULL")},
                   {Col("NormalizeTrack")}, {Col("NormalizeAlbum")}, {Col("MaxSample")}, {Col("SongLength", "0")}
            FROM Songs s {(hasMedias ? "LEFT JOIN Medias m ON m.IDMedia = s.IDMedia" : "")};
            """;
        var list = new List<MmSong>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var path = r.IsDBNull(1) ? "" : r.GetString(1);
            if (path.Length == 0) continue;
            // MediaMonkey salva il percorso come ":\Musica\..." e la lettera di unità nella tabella Medias.
            // La lettera serve solo per i messaggi: l'abbinamento ignora l'unità.
            if (path.StartsWith(':') && !r.IsDBNull(13) && r.GetValue(13) is long letter)
            {
                if (letter is >= 0 and < 26) path = (char)('A' + letter) + path;
                else if (letter is >= 'A' and <= 'Z') path = (char)letter + path;
            }

            list.Add(new MmSong(
                Id: r.GetInt64(0),
                Path: path,
                FileLength: r.IsDBNull(2) ? 0 : Convert.ToInt64(r.GetValue(2)),
                Rating: ToHalfStars(r.IsDBNull(3) ? null : Convert.ToInt32(r.GetValue(3))),
                PlayCount: r.IsDBNull(4) ? 0 : Convert.ToInt32(r.GetValue(4)),
                LastPlayed: FromDelphi(r.IsDBNull(5) ? null : Convert.ToDouble(r.GetValue(5))),
                Added: FromDelphi(r.IsDBNull(6) ? null : Convert.ToDouble(r.GetValue(6))),
                Title: Text(r, 7), Artist: Text(r, 8), AlbumArtist: Text(r, 9), Album: Text(r, 10), Genre: Text(r, 11),
                Year: ToYear(r.IsDBNull(12) ? 0 : Convert.ToInt32(r.GetValue(12))),
                TrackGain: GainOf(r, 14), AlbumGain: GainOf(r, 15),
                Peak: r.IsDBNull(16) || Convert.ToDouble(r.GetValue(16)) is not (> 0 and <= 4) ? null : Convert.ToDouble(r.GetValue(16)),
                DurationMs: r.IsDBNull(17) ? 0 : (int)Math.Clamp(Convert.ToInt64(r.GetValue(17)), 0, int.MaxValue)));
        }
        return list;
    }

    /// <summary>MediaMonkey usa -999999 per "non analizzato"; valori oltre ±30 dB sono errori.</summary>
    private static double? GainOf(SqliteDataReader r, int i) =>
        r.IsDBNull(i) ? null : TagLibTagReader.Gain(Convert.ToDouble(r.GetValue(i)));

    private static string? Text(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetValue(i)?.ToString();

    /// <summary>MediaMonkey usa 0–100 (20 per stella, 10 per mezza stella, -1 = nessuna valutazione); MediaHippo 0–10.</summary>
    internal static int? ToHalfStars(int? rating) =>
        rating is null or < 0 ? null : (int)Math.Round(Math.Clamp(rating.Value, 0, 100) / 10.0, MidpointRounding.AwayFromZero);

    internal static DateTime? FromDelphi(double? value) =>
        value is null or <= 1 or > 2958465 ? null : DelphiEpoch.AddDays(value.Value);

    /// <summary>MediaMonkey salva l'anno come AAAAMMGG (es. 19940000).</summary>
    internal static int ToYear(int value) => value > 9999 ? value / 10000 : value;

    /// <summary>Toglie la lettera di unità e uniforma i separatori: "E:\Musica\a.mp3" → "\musica\a.mp3".</summary>
    internal static string WithoutDrive(string path)
    {
        var p = path.Replace('/', '\\');
        if (p.Length >= 2 && p[1] == ':') p = p[2..];
        else if (p.StartsWith(':')) p = p[1..];
        return p;
    }

    /// <summary>
    /// I brani di MediaMonkey non trovati che non hanno ancora un file nella libreria
    /// (abbinati come nell'importazione: percorso senza unità, oppure nome del file e dimensione).
    /// </summary>
    public static List<Track> StillMissing(IReadOnlyList<Track> missing, IEnumerable<Track> library, Func<string, string> toAbsolute)
    {
        if (missing.Count == 0) return [];
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<(string, long)>();
        foreach (var t in library)
        {
            var absolute = toAbsolute(t.Path);
            paths.Add(WithoutDrive(absolute));
            names.Add((FileNameOf(absolute).ToLowerInvariant(), t.FileSize));
        }
        return missing.Where(m => !paths.Contains(WithoutDrive(m.Path))
                                  && !names.Contains((FileNameOf(m.Path).ToLowerInvariant(), m.FileSize))).ToList();
    }

    private static string FileNameOf(string path)
    {
        var i = path.LastIndexOfAny(['\\', '/']);
        return i >= 0 ? path[(i + 1)..] : path;
    }

    private static bool ApplyTags(MmSong song, Track track)
    {
        var changed = false;
        void Set(string? value, Func<string> get, Action<string> set)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            var v = value.Trim();
            if (v == get()) return;
            set(v);
            changed = true;
        }
        Set(song.Title, () => track.Title, v => track.Title = v);
        Set(song.Artist, () => track.Artist, v => track.Artist = v);
        Set(song.AlbumArtist, () => track.AlbumArtist, v => track.AlbumArtist = v);
        Set(song.Album, () => track.Album, v => track.Album = v);
        Set(song.Genre, () => track.Genre, v => track.Genre = v);
        if (song.Year > 0 && song.Year != track.Year) { track.Year = song.Year; changed = true; }
        return changed;
    }

    private (int Imported, int AutoImported, List<string> Partial) ImportPlaylists(SqliteConnection mm, Dictionary<long, Track> matched)
    {
        var columns = Columns(mm, "Playlists");
        var hasParent = columns.Contains("ParentPlaylist");
        var hasAuto = columns.Contains("IsAutoPlaylist");
        var playlists = new List<(long Id, string Name, long Parent, bool Auto, string? Ini, string? Json)>();
        using (var cmd = mm.CreateCommand())
        {
            cmd.CommandText = $"""
                SELECT IDPlaylist, PlaylistName, {(hasParent ? "ParentPlaylist" : "0")}, {(hasAuto ? "IsAutoPlaylist" : "0")},
                       {(columns.Contains("QueryData") ? "QueryData" : "NULL")}, {(columns.Contains("QueryDataJSON") ? "QueryDataJSON" : "NULL")}
                FROM Playlists;
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
                playlists.Add((r.GetInt64(0), r.IsDBNull(1) ? "Playlist" : r.GetString(1),
                    r.IsDBNull(2) ? 0 : Convert.ToInt64(r.GetValue(2)), !r.IsDBNull(3) && Convert.ToInt64(r.GetValue(3)) != 0,
                    Text(r, 4), Text(r, 5)));
        }

        var byId = playlists.ToDictionary(p => p.Id);
        string FullName(long id)
        {
            var parts = new List<string>();
            var guard = 0;
            while (byId.TryGetValue(id, out var p) && guard++ < 20)
            {
                parts.Insert(0, p.Name);
                id = p.Parent;
            }
            return string.Join(" / ", parts);
        }

        var existing = _database.LoadPlaylists().Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Una playlist con lo stesso nome già presente (per esempio da un'importazione precedente) non viene
        // duplicata: le regole che la nominano useranno quella esistente.
        var existingAtStart = existing.ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Nome in MediaHippo di ogni playlist importata, per le regole "è nella playlist".
        var importedNames = new Dictionary<long, string>();
        int imported = 0, autoImported = 0;
        var orderColumn = Columns(mm, "PlaylistSongs").Contains("SongOrder") ? "SongOrder" : "rowid";
        foreach (var playlist in playlists.Where(p => !p.Auto))
        {
            var trackIds = new List<long>();
            using (var cmd = mm.CreateCommand())
            {
                cmd.CommandText = $"SELECT IDSong FROM PlaylistSongs WHERE IDPlaylist = $id ORDER BY {orderColumn};";
                cmd.Parameters.AddWithValue("$id", playlist.Id);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                    if (matched.TryGetValue(r.GetInt64(0), out var t)) trackIds.Add(t.Id);
            }
            // Le cartelle di playlist vuote non vengono create.
            if (trackIds.Count == 0) continue;

            var name = FullName(playlist.Id);
            importedNames[playlist.Id] = name;
            if (!existing.Add(name)) continue;
            var id = _database.CreatePlaylist(name);
            _database.SavePlaylistTracks(id, trackIds);
            imported++;
        }

        // Le playlist automatiche possono rimandare l'una all'altra: prima si decidono tutti i nomi.
        var autos = playlists.Where(p => p.Auto).ToList();
        foreach (var playlist in autos) importedNames[playlist.Id] = FullName(playlist.Id);
        var partial = new List<string>();
        foreach (var playlist in autos)
        {
            var name = importedNames[playlist.Id];
            if (existingAtStart.Contains(name) || !existing.Add(name)) continue;
            var converted = MediaMonkeySmartConverter.Convert(playlist.Json, playlist.Ini,
                id => importedNames.TryGetValue(id, out var n) ? n : null);
            var id = _database.CreatePlaylist(name);
            _database.SavePlaylistRules(id, (converted?.Smart ?? new SmartPlaylist()).ToJson());
            if (converted is null || converted.SkippedRules > 0) partial.Add(name);
            autoImported++;
        }
        return (imported, autoImported, partial);
    }
}
