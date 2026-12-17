using Microsoft.Data.Sqlite;

namespace MediaHippo.Core.Library;

/// <summary>
/// Database SQLite della libreria. Impostato per la SD: journal WAL (sicuro se la scheda
/// viene tolta), cache grande in RAM e indice full-text per la ricerca istantanea.
/// </summary>
public sealed class LibraryDatabase : IDisposable
{
    public const int SchemaVersion = 6;

    private readonly SqliteConnection _connection;
    private readonly Lock _gate = new();

    public LibraryDatabase(string path)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
        };
        _connection = new SqliteConnection(builder.ToString());
        _connection.Open();
        Execute("""
            PRAGMA journal_mode = WAL;
            PRAGMA synchronous = NORMAL;
            PRAGMA cache_size = -262144;
            PRAGMA mmap_size = 268435456;
            PRAGMA temp_store = MEMORY;
            PRAGMA foreign_keys = ON;
            """);
        Migrate();
    }

    /// <summary>Database solo in memoria, usato dai test.</summary>
    public static LibraryDatabase InMemory() => new(":memory:");

    private void Migrate()
    {
        var version = Convert.ToInt32(Scalar("PRAGMA user_version;"));
        if (version >= SchemaVersion) return;
        if (version < 1) CreateSchemaV1();
        // v2: playlist automatiche, le regole sono salvate in JSON (null = playlist normale).
        if (version < 2) Execute("ALTER TABLE playlists ADD COLUMN rules TEXT;");
        // Dalla versione 3 il voto è in mezze stelle (0–10) invece che in stelle (0–5).
        if (version < 3) Execute("UPDATE tracks SET rating = rating * 2 WHERE rating > 0;");
        // v4: volume uniforme (ReplayGain), in dB; null = non disponibile.
        if (version < 4)
            Execute("ALTER TABLE tracks ADD COLUMN track_gain REAL; ALTER TABLE tracks ADD COLUMN album_gain REAL; ALTER TABLE tracks ADD COLUMN peak REAL;");
        // v5: analisi della qualità dei file senza perdita (falsi lossless e falsi 24 bit) e file non riproducibili.
        if (version < 5)
            Execute("ALTER TABLE tracks ADD COLUMN quality INTEGER; ALTER TABLE tracks ADD COLUMN quality_cutoff INTEGER; ALTER TABLE tracks ADD COLUMN play_error TEXT;");
        // v6: brani del database di MediaMonkey che l'importazione non ha trovato tra i file.
        if (version < 6)
            Execute("""
                CREATE TABLE IF NOT EXISTS mm_missing (
                    id INTEGER PRIMARY KEY, path TEXT NOT NULL, file_size INTEGER NOT NULL DEFAULT 0,
                    title TEXT NOT NULL DEFAULT '', artist TEXT NOT NULL DEFAULT '', album_artist TEXT NOT NULL DEFAULT '',
                    album TEXT NOT NULL DEFAULT '', genre TEXT NOT NULL DEFAULT '', year INTEGER NOT NULL DEFAULT 0,
                    duration_ms INTEGER NOT NULL DEFAULT 0, rating INTEGER NOT NULL DEFAULT 0,
                    play_count INTEGER NOT NULL DEFAULT 0, last_played INTEGER NOT NULL DEFAULT 0);
                """);
        Execute($"PRAGMA user_version = {SchemaVersion};");
    }

    private void CreateSchemaV1()
    {
        Execute("""
            CREATE TABLE IF NOT EXISTS tracks (
                id              INTEGER PRIMARY KEY,
                path            TEXT NOT NULL UNIQUE COLLATE NOCASE,
                file_size       INTEGER NOT NULL,
                modified        INTEGER NOT NULL,
                title           TEXT NOT NULL DEFAULT '',
                artist          TEXT NOT NULL DEFAULT '',
                album_artist    TEXT NOT NULL DEFAULT '',
                album           TEXT NOT NULL DEFAULT '',
                genre           TEXT NOT NULL DEFAULT '',
                year            INTEGER NOT NULL DEFAULT 0,
                track_no        INTEGER NOT NULL DEFAULT 0,
                disc_no         INTEGER NOT NULL DEFAULT 0,
                duration_ms     INTEGER NOT NULL DEFAULT 0,
                bitrate         INTEGER NOT NULL DEFAULT 0,
                sample_rate     INTEGER NOT NULL DEFAULT 0,
                codec           TEXT NOT NULL DEFAULT '',
                rating          INTEGER NOT NULL DEFAULT 0,
                play_count      INTEGER NOT NULL DEFAULT 0,
                last_played     INTEGER NOT NULL DEFAULT 0,
                added           INTEGER NOT NULL DEFAULT 0,
                has_cover       INTEGER NOT NULL DEFAULT 0
            );

            CREATE VIRTUAL TABLE IF NOT EXISTS tracks_fts USING fts5(
                title, artist, album_artist, album, genre, path,
                content='tracks', content_rowid='id',
                tokenize='unicode61 remove_diacritics 2'
            );

            CREATE TRIGGER IF NOT EXISTS tracks_ai AFTER INSERT ON tracks BEGIN
                INSERT INTO tracks_fts(rowid, title, artist, album_artist, album, genre, path)
                VALUES (new.id, new.title, new.artist, new.album_artist, new.album, new.genre, new.path);
            END;
            CREATE TRIGGER IF NOT EXISTS tracks_ad AFTER DELETE ON tracks BEGIN
                INSERT INTO tracks_fts(tracks_fts, rowid, title, artist, album_artist, album, genre, path)
                VALUES ('delete', old.id, old.title, old.artist, old.album_artist, old.album, old.genre, old.path);
            END;
            CREATE TRIGGER IF NOT EXISTS tracks_au AFTER UPDATE OF title, artist, album_artist, album, genre, path ON tracks BEGIN
                INSERT INTO tracks_fts(tracks_fts, rowid, title, artist, album_artist, album, genre, path)
                VALUES ('delete', old.id, old.title, old.artist, old.album_artist, old.album, old.genre, old.path);
                INSERT INTO tracks_fts(rowid, title, artist, album_artist, album, genre, path)
                VALUES (new.id, new.title, new.artist, new.album_artist, new.album, new.genre, new.path);
            END;

            CREATE TABLE IF NOT EXISTS playlists (
                id      INTEGER PRIMARY KEY,
                name    TEXT NOT NULL,
                created INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS playlist_items (
                playlist_id INTEGER NOT NULL REFERENCES playlists(id) ON DELETE CASCADE,
                position    INTEGER NOT NULL,
                track_id    INTEGER NOT NULL REFERENCES tracks(id) ON DELETE CASCADE,
                PRIMARY KEY (playlist_id, position)
            );
            CREATE INDEX IF NOT EXISTS ix_playlist_items_track ON playlist_items(track_id);
            """);
    }

    // ---------- Lettura ----------

    private const string TrackColumns = """
        id, path, file_size, modified, title, artist, album_artist, album, genre, year,
        track_no, disc_no, duration_ms, bitrate, sample_rate, codec, rating, play_count,
        last_played, added, has_cover, track_gain, album_gain, peak, quality, quality_cutoff, play_error
        """;

    /// <summary>Carica tutta la libreria in memoria.</summary>
    public List<Track> LoadAllTracks()
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = $"SELECT {TrackColumns} FROM tracks;";
            var list = new List<Track>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) list.Add(ReadTrack(reader));
            return list;
        }
    }

    /// <summary>Indice percorso → (id, dimensione, data) per la scansione incrementale.</summary>
    public Dictionary<string, (long Id, long Size, long Modified)> LoadFileIndex()
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT path, id, file_size, modified FROM tracks;";
            var index = new Dictionary<string, (long, long, long)>(StringComparer.OrdinalIgnoreCase);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                index[reader.GetString(0)] = (reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3));
            return index;
        }
    }

    public int CountTracks()
    {
        lock (_gate) return Convert.ToInt32(Scalar("SELECT COUNT(*) FROM tracks;"));
    }

    /// <summary>
    /// Ricerca full-text: ogni parola digitata deve comparire (anche come inizio di parola)
    /// in titolo, artista, album, genere o percorso. Restituisce gli id dei brani.
    /// </summary>
    public HashSet<long> Search(string text)
    {
        var query = BuildFtsQuery(text);
        if (query.Length == 0) return [];
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT rowid FROM tracks_fts WHERE tracks_fts MATCH $q;";
            cmd.Parameters.AddWithValue("$q", query);
            var ids = new HashSet<long>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) ids.Add(reader.GetInt64(0));
            return ids;
        }
    }

    internal static string BuildFtsQuery(string text)
    {
        var words = text.Split([' ', '\t', '"', '\''], StringSplitOptions.RemoveEmptyEntries);
        var parts = new List<string>(words.Length);
        foreach (var word in words)
        {
            var clean = new string(word.Where(c => char.IsLetterOrDigit(c)).ToArray());
            if (clean.Length > 0) parts.Add("\"" + clean + "\"*");
        }
        return string.Join(' ', parts);
    }

    // ---------- Scrittura ----------

    /// <summary>Inserisce o aggiorna un gruppo di brani in un'unica transazione.</summary>
    public void UpsertTracks(IReadOnlyList<Track> tracks)
    {
        if (tracks.Count == 0) return;
        lock (_gate)
        {
            using var tx = _connection.BeginTransaction();
            using var cmd = _connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO tracks (path, file_size, modified, title, artist, album_artist, album, genre,
                    year, track_no, disc_no, duration_ms, bitrate, sample_rate, codec, added, has_cover,
                    track_gain, album_gain, peak)
                VALUES ($path, $size, $mod, $title, $artist, $aartist, $album, $genre,
                    $year, $track, $disc, $dur, $br, $sr, $codec, $added, $cover, $tg, $ag, $pk)
                ON CONFLICT(path) DO UPDATE SET
                    file_size = excluded.file_size, modified = excluded.modified,
                    title = excluded.title, artist = excluded.artist, album_artist = excluded.album_artist,
                    album = excluded.album, genre = excluded.genre, year = excluded.year,
                    track_no = excluded.track_no, disc_no = excluded.disc_no, duration_ms = excluded.duration_ms,
                    bitrate = excluded.bitrate, sample_rate = excluded.sample_rate, codec = excluded.codec,
                    has_cover = excluded.has_cover,
                    -- I valori di volume dei tag vincono; se il file non li ha restano quelli importati o analizzati.
                    track_gain = COALESCE(excluded.track_gain, tracks.track_gain),
                    album_gain = COALESCE(excluded.album_gain, tracks.album_gain),
                    peak = COALESCE(excluded.peak, tracks.peak),
                    -- File riletto: l'errore di riproduzione si ricontrolla alla prossima riproduzione.
                    play_error = NULL
                RETURNING id;
                """;
            var p = new Dictionary<string, SqliteParameter>();
            foreach (var name in new[] { "$path", "$size", "$mod", "$title", "$artist", "$aartist", "$album", "$genre",
                                         "$year", "$track", "$disc", "$dur", "$br", "$sr", "$codec", "$added", "$cover",
                                         "$tg", "$ag", "$pk" })
                p[name] = cmd.Parameters.Add(name, SqliteType.Text);
            cmd.Prepare();

            foreach (var t in tracks)
            {
                p["$path"].Value = t.Path;
                p["$size"].Value = t.FileSize;
                p["$mod"].Value = t.ModifiedTicks;
                p["$title"].Value = t.Title;
                p["$artist"].Value = t.Artist;
                p["$aartist"].Value = t.AlbumArtist;
                p["$album"].Value = t.Album;
                p["$genre"].Value = t.Genre;
                p["$year"].Value = t.Year;
                p["$track"].Value = t.TrackNumber;
                p["$disc"].Value = t.DiscNumber;
                p["$dur"].Value = t.DurationMs;
                p["$br"].Value = t.Bitrate;
                p["$sr"].Value = t.SampleRate;
                p["$codec"].Value = t.Codec;
                p["$added"].Value = t.AddedTicks;
                p["$cover"].Value = t.HasEmbeddedCover ? 1 : 0;
                p["$tg"].Value = (object?)t.TrackGain ?? DBNull.Value;
                p["$ag"].Value = (object?)t.AlbumGain ?? DBNull.Value;
                p["$pk"].Value = (object?)t.Peak ?? DBNull.Value;
                t.Id = Convert.ToInt64(cmd.ExecuteScalar());
            }
            tx.Commit();
        }
    }

    // ---------- Brani di MediaMonkey non trovati ----------

    /// <summary>Sostituisce l'elenco dei brani di MediaMonkey non trovati con quello dell'ultima importazione.</summary>
    public void ReplaceMediaMonkeyMissing(IReadOnlyList<Track> songs)
    {
        lock (_gate)
        {
            using var tx = _connection.BeginTransaction();
            using var cmd = _connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM mm_missing;";
            cmd.ExecuteNonQuery();
            cmd.CommandText = """
                INSERT INTO mm_missing (path, file_size, title, artist, album_artist, album, genre, year, duration_ms,
                    rating, play_count, last_played)
                VALUES ($path, $size, $title, $artist, $aartist, $album, $genre, $year, $dur, $rating, $plays, $last);
                """;
            var p = new Dictionary<string, SqliteParameter>();
            foreach (var name in new[] { "$path", "$size", "$title", "$artist", "$aartist", "$album", "$genre", "$year", "$dur", "$rating", "$plays", "$last" })
                p[name] = cmd.Parameters.Add(name, SqliteType.Text);
            foreach (var t in songs)
            {
                p["$path"].Value = t.Path;
                p["$size"].Value = t.FileSize;
                p["$title"].Value = t.Title;
                p["$artist"].Value = t.Artist;
                p["$aartist"].Value = t.AlbumArtist;
                p["$album"].Value = t.Album;
                p["$genre"].Value = t.Genre;
                p["$year"].Value = t.Year;
                p["$dur"].Value = t.DurationMs;
                p["$rating"].Value = t.Rating;
                p["$plays"].Value = t.PlayCount;
                p["$last"].Value = t.LastPlayedTicks;
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    /// <summary>
    /// I brani di MediaMonkey non trovati, come brani "finti" con id negativo (non sono nella libreria):
    /// il percorso è quello che aveva in MediaMonkey.
    /// </summary>
    public List<Track> LoadMediaMonkeyMissing()
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT id, path, file_size, title, artist, album_artist, album, genre, year, duration_ms,
                       rating, play_count, last_played FROM mm_missing;
                """;
            var list = new List<Track>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var path = r.GetString(1);
                list.Add(new Track
                {
                    Id = -r.GetInt64(0), Path = path, FileSize = r.GetInt64(2), Title = r.GetString(3), Artist = r.GetString(4),
                    AlbumArtist = r.GetString(5), Album = r.GetString(6), Genre = r.GetString(7), Year = r.GetInt32(8),
                    DurationMs = r.GetInt32(9), Rating = r.GetInt32(10), PlayCount = r.GetInt32(11), LastPlayedTicks = r.GetInt64(12),
                    Codec = System.IO.Path.GetExtension(path.Replace('\\', '/')).TrimStart('.').ToUpperInvariant(),
                });
            }
            return list;
        }
    }

    /// <summary>Toglie dall'elenco dei non trovati (ids come li dà <see cref="LoadMediaMonkeyMissing"/>, negativi).</summary>
    public void DeleteMediaMonkeyMissing(IReadOnlyCollection<long> ids)
    {
        if (ids.Count == 0) return;
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "DELETE FROM mm_missing WHERE id = $id;";
            var id = cmd.Parameters.Add("$id", SqliteType.Integer);
            foreach (var value in ids)
            {
                id.Value = -value;
                cmd.ExecuteNonQuery();
            }
        }
    }

    public void DeleteTracks(IReadOnlyCollection<long> ids)
    {
        if (ids.Count == 0) return;
        lock (_gate)
        {
            using var tx = _connection.BeginTransaction();
            using var cmd = _connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM tracks WHERE id = $id;";
            var id = cmd.Parameters.Add("$id", SqliteType.Integer);
            foreach (var value in ids)
            {
                id.Value = value;
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public void SetRating(long trackId, int rating)
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "UPDATE tracks SET rating = $r WHERE id = $id;";
            cmd.Parameters.AddWithValue("$r", Math.Clamp(rating, 0, 10));
            cmd.Parameters.AddWithValue("$id", trackId);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Segna (o toglie, con null) il motivo per cui un brano non si riproduce.</summary>
    public void SetPlayError(long trackId, string? reason)
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "UPDATE tracks SET play_error = $e WHERE id = $id;";
            cmd.Parameters.AddWithValue("$e", (object?)reason ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$id", trackId);
            cmd.ExecuteNonQuery();
        }
    }

    public void RecordPlay(long trackId, DateTime playedUtc)
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "UPDATE tracks SET play_count = play_count + 1, last_played = $t WHERE id = $id;";
            cmd.Parameters.AddWithValue("$t", playedUtc.Ticks);
            cmd.Parameters.AddWithValue("$id", trackId);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Salva statistiche (e facoltativamente tag) importati da un altro programma.</summary>
    public void UpdateImportedProperties(IReadOnlyList<Track> tracks, bool includeTags)
    {
        if (tracks.Count == 0) return;
        lock (_gate)
        {
            using var tx = _connection.BeginTransaction();
            using var cmd = _connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = includeTags
                ? """
                  UPDATE tracks SET rating = $r, play_count = $pc, last_played = $lp, added = $ad,
                      title = $title, artist = $artist, album_artist = $aartist, album = $album, genre = $genre, year = $year
                  WHERE id = $id;
                  """
                : "UPDATE tracks SET rating = $r, play_count = $pc, last_played = $lp, added = $ad WHERE id = $id;";
            var names = new List<string> { "$id", "$r", "$pc", "$lp", "$ad" };
            if (includeTags) names.AddRange(["$title", "$artist", "$aartist", "$album", "$genre", "$year"]);
            var p = names.ToDictionary(n => n, n => cmd.Parameters.Add(n, SqliteType.Text));
            cmd.Prepare();
            foreach (var t in tracks)
            {
                p["$id"].Value = t.Id;
                p["$r"].Value = t.Rating;
                p["$pc"].Value = t.PlayCount;
                p["$lp"].Value = t.LastPlayedTicks;
                p["$ad"].Value = t.AddedTicks;
                if (includeTags)
                {
                    p["$title"].Value = t.Title;
                    p["$artist"].Value = t.Artist;
                    p["$aartist"].Value = t.AlbumArtist;
                    p["$album"].Value = t.Album;
                    p["$genre"].Value = t.Genre;
                    p["$year"].Value = t.Year;
                }
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    // ---------- Playlist ----------

    public List<(long Id, string Name)> LoadPlaylists() =>
        LoadAllPlaylists().Select(p => (p.Id, p.Name)).ToList();

    /// <summary>Tutte le playlist; <c>Rules</c> è il JSON delle regole per quelle automatiche, altrimenti null.</summary>
    public List<(long Id, string Name, string? Rules)> LoadAllPlaylists()
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT id, name, rules FROM playlists ORDER BY name COLLATE NOCASE;";
            var list = new List<(long, string, string?)>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) list.Add((reader.GetInt64(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
            return list;
        }
    }

    /// <summary>Salva le regole di una playlist automatica (null la rende normale).</summary>
    public void SavePlaylistRules(long playlistId, string? rulesJson)
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "UPDATE playlists SET rules = $r WHERE id = $id;";
            cmd.Parameters.AddWithValue("$r", (object?)rulesJson ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$id", playlistId);
            cmd.ExecuteNonQuery();
        }
    }

    public long CreatePlaylist(string name)
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "INSERT INTO playlists (name, created) VALUES ($n, $c) RETURNING id;";
            cmd.Parameters.AddWithValue("$n", name);
            cmd.Parameters.AddWithValue("$c", DateTime.UtcNow.Ticks);
            return Convert.ToInt64(cmd.ExecuteScalar());
        }
    }

    public void RenamePlaylist(long playlistId, string name)
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "UPDATE playlists SET name = $n WHERE id = $id;";
            cmd.Parameters.AddWithValue("$n", name);
            cmd.Parameters.AddWithValue("$id", playlistId);
            cmd.ExecuteNonQuery();
        }
    }

    public void DeletePlaylist(long playlistId)
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "DELETE FROM playlists WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", playlistId);
            cmd.ExecuteNonQuery();
        }
    }

    public List<long> LoadPlaylistTrackIds(long playlistId)
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT track_id FROM playlist_items WHERE playlist_id = $id ORDER BY position;";
            cmd.Parameters.AddWithValue("$id", playlistId);
            var list = new List<long>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) list.Add(reader.GetInt64(0));
            return list;
        }
    }

    /// <summary>Sostituisce il contenuto di una playlist con i brani indicati, in ordine.</summary>
    public void SavePlaylistTracks(long playlistId, IReadOnlyList<long> trackIds)
    {
        lock (_gate)
        {
            using var tx = _connection.BeginTransaction();
            using (var del = _connection.CreateCommand())
            {
                del.Transaction = tx;
                del.CommandText = "DELETE FROM playlist_items WHERE playlist_id = $id;";
                del.Parameters.AddWithValue("$id", playlistId);
                del.ExecuteNonQuery();
            }
            using var cmd = _connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO playlist_items (playlist_id, position, track_id) VALUES ($p, $pos, $t);";
            cmd.Parameters.AddWithValue("$p", playlistId);
            var pos = cmd.Parameters.Add("$pos", SqliteType.Integer);
            var track = cmd.Parameters.Add("$t", SqliteType.Integer);
            for (var i = 0; i < trackIds.Count; i++)
            {
                pos.Value = i;
                track.Value = trackIds[i];
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public void AppendToPlaylist(long playlistId, IEnumerable<long> trackIds)
    {
        var current = LoadPlaylistTrackIds(playlistId);
        current.AddRange(trackIds);
        SavePlaylistTracks(playlistId, current);
    }

    /// <summary>Ottimizza indice di ricerca e statistiche dopo una scansione grande.</summary>
    public void Optimize()
    {
        lock (_gate)
        {
            Execute("INSERT INTO tracks_fts(tracks_fts) VALUES ('optimize'); PRAGMA optimize; PRAGMA wal_checkpoint(TRUNCATE);");
        }
    }

    // ---------- Utilità ----------

    private static Track ReadTrack(SqliteDataReader r) => new()
    {
        Id = r.GetInt64(0),
        Path = r.GetString(1),
        FileSize = r.GetInt64(2),
        ModifiedTicks = r.GetInt64(3),
        Title = r.GetString(4),
        Artist = r.GetString(5),
        AlbumArtist = r.GetString(6),
        Album = r.GetString(7),
        Genre = r.GetString(8),
        Year = r.GetInt32(9),
        TrackNumber = r.GetInt32(10),
        DiscNumber = r.GetInt32(11),
        DurationMs = r.GetInt32(12),
        Bitrate = r.GetInt32(13),
        SampleRate = r.GetInt32(14),
        Codec = r.GetString(15),
        Rating = r.GetInt32(16),
        PlayCount = r.GetInt32(17),
        LastPlayedTicks = r.GetInt64(18),
        AddedTicks = r.GetInt64(19),
        HasEmbeddedCover = r.GetInt32(20) != 0,
        TrackGain = r.IsDBNull(21) ? null : r.GetDouble(21),
        AlbumGain = r.IsDBNull(22) ? null : r.GetDouble(22),
        Peak = r.IsDBNull(23) ? null : r.GetDouble(23),
        Quality = r.IsDBNull(24) ? null : (AudioQuality)r.GetInt32(24),
        QualityCutoffHz = r.IsDBNull(25) ? null : r.GetInt32(25),
        PlayError = r.IsDBNull(26) ? null : r.GetString(26),
    };

    /// <summary>Cambia il percorso di un brano spostato, tenendo voti, ascolti e playlist.</summary>
    public void UpdatePath(long trackId, string storedPath)
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "UPDATE tracks SET path = $path WHERE id = $id;";
            cmd.Parameters.AddWithValue("$path", storedPath);
            cmd.Parameters.AddWithValue("$id", trackId);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Salva i valori di volume (ReplayGain) di più brani.</summary>
    public void SaveGains(IReadOnlyList<Track> tracks)
    {
        if (tracks.Count == 0) return;
        lock (_gate)
        {
            using var tx = _connection.BeginTransaction();
            using var cmd = _connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE tracks SET track_gain = $tg, album_gain = $ag, peak = $pk WHERE id = $id;";
            var id = cmd.Parameters.Add("$id", SqliteType.Integer);
            var tg = cmd.Parameters.Add("$tg", SqliteType.Real);
            var ag = cmd.Parameters.Add("$ag", SqliteType.Real);
            var pk = cmd.Parameters.Add("$pk", SqliteType.Real);
            foreach (var t in tracks)
            {
                id.Value = t.Id;
                tg.Value = (object?)t.TrackGain ?? DBNull.Value;
                ag.Value = (object?)t.AlbumGain ?? DBNull.Value;
                pk.Value = (object?)t.Peak ?? DBNull.Value;
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    /// <summary>Salva l'esito dell'analisi della qualità di più brani.</summary>
    public void SaveQuality(IReadOnlyList<Track> tracks)
    {
        if (tracks.Count == 0) return;
        lock (_gate)
        {
            using var tx = _connection.BeginTransaction();
            using var cmd = _connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE tracks SET quality = $q, quality_cutoff = $c WHERE id = $id;";
            var id = cmd.Parameters.Add("$id", SqliteType.Integer);
            var q = cmd.Parameters.Add("$q", SqliteType.Integer);
            var c = cmd.Parameters.Add("$c", SqliteType.Integer);
            foreach (var t in tracks)
            {
                id.Value = t.Id;
                q.Value = t.Quality is { } quality ? (int)quality : DBNull.Value;
                c.Value = (object?)t.QualityCutoffHz ?? DBNull.Value;
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    private void Execute(string sql)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private object? Scalar(string sql)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }

    public void Dispose()
    {
        lock (_gate) _connection.Dispose();
    }
}
