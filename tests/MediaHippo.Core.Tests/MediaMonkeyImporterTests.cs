using MediaHippo.Core.Library;
using Microsoft.Data.Sqlite;

namespace MediaHippo.Core.Tests;

public sealed class MediaMonkeyImporterTests : IDisposable
{
    private readonly string _mmPath = Path.Combine(Path.GetTempPath(), "mm-" + Guid.NewGuid().ToString("N") + ".db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_mmPath);
    }

    /// <summary>Crea un database con la struttura essenziale di MediaMonkey, collation IUNICODE inclusa.</summary>
    private void CreateMediaMonkeyDb()
    {
        using var c = new SqliteConnection($"Data Source={_mmPath};Pooling=False");
        c.Open();
        c.CreateCollation("IUNICODE", (a, b) => string.Compare(a, b, StringComparison.OrdinalIgnoreCase));
        using var cmd = c.CreateCommand();
        // 45640.5 = 14/12/2024 12:00 in formato Delphi; anno salvato come AAAAMMGG.
        cmd.CommandText = """
            CREATE TABLE Medias (IDMedia INTEGER PRIMARY KEY, DriveLetter INTEGER);
            INSERT INTO Medias VALUES (1, 4);
            CREATE TABLE Songs (ID INTEGER PRIMARY KEY, SongPath TEXT COLLATE IUNICODE, IDMedia INTEGER,
                SongTitle TEXT COLLATE IUNICODE, Artist TEXT COLLATE IUNICODE, AlbumArtist TEXT, Album TEXT, Genre TEXT,
                Year INTEGER, Rating INTEGER, PlayCounter INTEGER, LastTimePlayed REAL, DateAdded REAL, FileLength INTEGER);
            CREATE INDEX idx_path ON Songs (SongPath COLLATE IUNICODE);
            INSERT INTO Songs VALUES (10, ':\Musica\Nadir\Notturni\01 Ultima corsa.flac', 1, 'Ultima corsa (live)', 'Nadir', '', 'Notturni', 'Rock', 19940000, 80, 12, 45640.5, 45000.0, 1000);
            INSERT INTO Songs VALUES (11, ':\Vecchio\Spostata.mp3', 1, 'Spostata', 'X', '', '', '', 0, 100, 3, 0, 0, 4242);
            INSERT INTO Songs VALUES (12, ':\Musica\Mancante.mp3', 1, 'Mancante', 'Y', '', '', '', 0, -1, 0, 0, 0, 1);
            CREATE TABLE Playlists (IDPlaylist INTEGER PRIMARY KEY, PlaylistName TEXT COLLATE IUNICODE, ParentPlaylist INTEGER, IsAutoPlaylist INTEGER);
            INSERT INTO Playlists VALUES (1, 'Auto', 0, 0);
            INSERT INTO Playlists VALUES (2, 'Viaggio', 1, 0);
            INSERT INTO Playlists VALUES (3, 'Più ascoltati', 0, 1);
            CREATE TABLE PlaylistSongs (IDPlaylistSong INTEGER PRIMARY KEY, IDPlaylist INTEGER, IDSong INTEGER, SongOrder INTEGER);
            INSERT INTO PlaylistSongs VALUES (1, 2, 11, 0);
            INSERT INTO PlaylistSongs VALUES (2, 2, 10, 1);
            INSERT INTO PlaylistSongs VALUES (3, 2, 12, 2);
            """;
        cmd.ExecuteNonQuery();
    }

    private static (LibraryDatabase Db, MusicLibrary Library) CreateLibrary()
    {
        var db = LibraryDatabase.InMemory();
        db.UpsertTracks([
            new Track { Path = @"F:\Musica\Nadir\Notturni\01 Ultima corsa.flac", Title = "Ultima corsa", Artist = "Nadir", FileSize = 1000, ModifiedTicks = 1, AddedTicks = DateTime.UtcNow.Ticks },
            new Track { Path = @"F:\Nuova\cartella\Spostata.mp3", Title = "Spostata", Artist = "X", FileSize = 4242, ModifiedTicks = 1 },
        ]);
        var library = new MusicLibrary(db);
        library.Load();
        return (db, library);
    }

    [Fact]
    public void ImportsStatisticsAndPlaylists()
    {
        CreateMediaMonkeyDb();
        var (db, library) = CreateLibrary();
        using (db)
        {
            var result = new MediaMonkeyImporter(db, library).Import(_mmPath, new MediaMonkeyImportOptions());

            Assert.Equal(3, result.SongsInMediaMonkey);
            Assert.Equal(2, result.Matched);
            Assert.Equal(1, result.NotFound);
            Assert.Equal(1, result.PlaylistsImported);
            Assert.Equal(1, result.AutoPlaylistsImported);
            // Senza regole leggibili la playlist automatica viene creata vuota e segnalata.
            Assert.Equal(["Più ascoltati"], result.AutoPlaylistsWithSkippedRules);

            var tracks = db.LoadAllTracks().ToDictionary(t => t.Title);
            var corsa = tracks["Ultima corsa"];
            Assert.Equal(8, corsa.Rating); // 80 = 4 stelle = 8 mezze stelle
            Assert.Equal(12, corsa.PlayCount);
            Assert.Equal(new DateTime(2024, 12, 14, 12, 0, 0), new DateTime(corsa.LastPlayedTicks));
            Assert.Equal(new DateTime(2023, 3, 15), new DateTime(corsa.AddedTicks));
            Assert.Equal(10, tracks["Spostata"].Rating);

            var playlist = db.LoadPlaylists().Single(p => p.Name != "Più ascoltati");
            Assert.Equal("Auto / Viaggio", playlist.Name);

            // Una seconda importazione non duplica le playlist.
            var again = new MediaMonkeyImporter(db, library).Import(_mmPath, new MediaMonkeyImportOptions());
            Assert.Equal(0, again.PlaylistsImported);
            Assert.Equal(0, again.AutoPlaylistsImported);
            Assert.Equal(2, db.LoadPlaylists().Count);
            Assert.Equal([tracks["Spostata"].Id, corsa.Id], db.LoadPlaylistTrackIds(playlist.Id));
        }
    }

    [Fact]
    public void ImportsReplayGainOnlyForTracksWithoutIt()
    {
        CreateMediaMonkeyDb();
        using (var c = new SqliteConnection($"Data Source={_mmPath};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                ALTER TABLE Songs ADD COLUMN NormalizeTrack REAL DEFAULT -999999;
                ALTER TABLE Songs ADD COLUMN NormalizeAlbum REAL DEFAULT -999999;
                ALTER TABLE Songs ADD COLUMN MaxSample REAL DEFAULT -1;
                UPDATE Songs SET NormalizeTrack = -6.5, NormalizeAlbum = -7.25, MaxSample = 0.98 WHERE ID = 10;
                UPDATE Songs SET NormalizeTrack = 3.0 WHERE ID = 11;
                """;
            cmd.ExecuteNonQuery();
        }
        var (db, library) = CreateLibrary();
        using (db)
        {
            // "Spostata" ha già un valore suo: quello di MediaMonkey non lo sostituisce.
            var spostata = library.Snapshot().Single(t => t.Title == "Spostata");
            spostata.TrackGain = -2;
            db.SaveGains([spostata]);

            var result = new MediaMonkeyImporter(db, library).Import(_mmPath, new MediaMonkeyImportOptions());

            Assert.Equal(1, result.GainsImported);
            var tracks = db.LoadAllTracks().ToDictionary(t => t.Title);
            Assert.Equal(-6.5, tracks["Ultima corsa"].TrackGain);
            Assert.Equal(-7.25, tracks["Ultima corsa"].AlbumGain);
            Assert.Equal(0.98, tracks["Ultima corsa"].Peak);
            Assert.Equal(-2, tracks["Spostata"].TrackGain);
            Assert.Null(tracks["Spostata"].AlbumGain);
        }
    }

    [Fact]
    public void OverwritesTagsOnlyWhenAsked()
    {
        CreateMediaMonkeyDb();
        var (db, library) = CreateLibrary();
        using (db)
        {
            var result = new MediaMonkeyImporter(db, library).Import(_mmPath,
                new MediaMonkeyImportOptions { OverwriteTags = true, ImportPlaylists = false });

            Assert.Equal(1, result.TagsUpdated);
            var corsa = db.LoadAllTracks().Single(t => t.Artist == "Nadir");
            Assert.Equal("Ultima corsa (live)", corsa.Title);
            Assert.Equal(1994, corsa.Year);
            Assert.Single(db.Search("live"));
            Assert.Empty(db.LoadPlaylists());
        }
    }

    [Fact]
    public void RemembersSongsNotFoundForTheHealthPanel()
    {
        CreateMediaMonkeyDb();
        var (db, library) = CreateLibrary();
        using (db)
        {
            new MediaMonkeyImporter(db, library).Import(_mmPath, new MediaMonkeyImportOptions());
            var missing = Assert.Single(db.LoadMediaMonkeyMissing());
            Assert.Equal("Mancante", missing.Title);
            Assert.Equal(@"E:\Musica\Mancante.mp3", missing.Path);
            Assert.True(missing.Id < 0);
            Assert.Equal([missing], MediaMonkeyImporter.StillMissing([missing], library.Snapshot(), p => p));

            // Quando il file arriva nella libreria non è più tra i mancanti.
            var found = new Track { Path = @"G:\Musica\Mancante.mp3", FileSize = 9 };
            Assert.Empty(MediaMonkeyImporter.StillMissing([missing], [found], p => p));

            db.DeleteMediaMonkeyMissing([missing.Id]);
            Assert.Empty(db.LoadMediaMonkeyMissing());
        }
    }

    [Fact]
    public void RejectsOtherDatabases()
    {
        using (var c = new SqliteConnection($"Data Source={_mmPath};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "CREATE TABLE Altro (x INTEGER);";
            cmd.ExecuteNonQuery();
        }
        var (db, library) = CreateLibrary();
        using (db)
            Assert.Throws<InvalidDataException>(() => new MediaMonkeyImporter(db, library).Import(_mmPath, new MediaMonkeyImportOptions()));
    }
}
