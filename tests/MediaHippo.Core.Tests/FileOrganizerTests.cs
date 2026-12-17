using MediaHippo.Core.Library;
using MediaHippo.Core.Portable;

namespace MediaHippo.Core.Tests;

public sealed class FileOrganizerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "mh-org-" + Guid.NewGuid().ToString("N"));
    private string Music => Path.Combine(_root, "Musica");

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private static string Sep(string p) => p.Replace('\\', Path.DirectorySeparatorChar);

    [Fact]
    public void RenderCleansForbiddenCharactersAndFillsBlanks()
    {
        var t = new Track { Path = "x/01.mp3", Artist = "AC/DC", Album = "Who: Made? Who.", Title = "", TrackNumber = 3, Year = 1986 };
        Assert.Equal(Sep(@"A\AC-DC\Who- Made_ Who\03 - 01 (1986)"),
            FileOrganizer.Render(@"<Iniziale>\<Artista album>\<Album>\<Traccia> - <Titolo> (<Anno>)", t));
        Assert.Equal(Sep(@"Artista sconosciuto\Album sconosciuto\00 - Senza"),
            FileOrganizer.Render(FileOrganizer.DefaultPattern, new Track { Path = "a/b.mp3", Title = "Senza" }));
    }

    [Fact]
    public void MovesFilesKeepsTrackIdsAndTidiesOldFolders()
    {
        var oldDir = Path.Combine(Music, "vari", "cd1");
        Directory.CreateDirectory(oldDir);
        File.WriteAllText(Path.Combine(oldDir, "a.mp3"), "a");
        File.WriteAllText(Path.Combine(oldDir, "b.mp3"), "b");
        File.WriteAllText(Path.Combine(oldDir, "folder.jpg"), "cover");
        Directory.CreateDirectory(Path.Combine(Music, "Nadir", "Notturni"));
        File.WriteAllText(Path.Combine(Music, "Nadir", "Notturni", "01 - Corsa.mp3"), "altro file già presente");

        var paths = new PortablePaths(Path.Combine(_root, "App"));
        using var db = LibraryDatabase.InMemory();
        db.UpsertTracks([
            new Track { Path = paths.ToStored(Path.Combine(oldDir, "a.mp3")), Title = "Corsa", Artist = "Nadir", Album = "Notturni", TrackNumber = 1, ModifiedTicks = 1 },
            new Track { Path = paths.ToStored(Path.Combine(oldDir, "b.mp3")), Title = "Alba", Artist = "Nadir", Album = "Notturni", TrackNumber = 2, ModifiedTicks = 1 },
        ]);
        db.SetRating(db.LoadAllTracks()[0].Id, 8);
        var tracks = db.LoadAllTracks();

        var organizer = new FileOrganizer(db, paths);
        var plan = organizer.Plan(tracks, FileOrganizer.DefaultPattern, [Music], null);
        // Il nome è già preso da un altro file: si aggiunge " (2)".
        Assert.Equal(Path.Combine(Music, "Nadir", "Notturni", "01 - Corsa (2).mp3"), plan.Single(m => m.Track.Title == "Corsa").To);

        var result = organizer.Execute(plan);

        Assert.Equal(2, result.Moved);
        Assert.Empty(result.Errors);
        Assert.True(File.Exists(Path.Combine(Music, "Nadir", "Notturni", "02 - Alba.mp3")));
        Assert.True(File.Exists(Path.Combine(Music, "Nadir", "Notturni", "folder.jpg")));
        Assert.False(Directory.Exists(Path.Combine(Music, "vari")));
        Assert.True(File.Exists(result.LogPath));

        var saved = db.LoadAllTracks().ToDictionary(t => t.Title);
        Assert.Equal(Path.Combine(Music, "Nadir", "Notturni", "02 - Alba.mp3"), paths.ToAbsolute(saved["Alba"].Path));
        Assert.Equal(8, saved["Corsa"].Rating);
        Assert.Equal(tracks.Single(t => t.Title == "Corsa").Id, saved["Corsa"].Id);

        // Una seconda volta non cambia niente.
        var again = organizer.Plan(db.LoadAllTracks(), FileOrganizer.DefaultPattern, [Music], null);
        Assert.All(again, m => Assert.False(m.Changes));
    }

    [Fact]
    public void TheTrackAlreadyInTheRightFolderKeepsTheName()
    {
        var album = Path.Combine(Music, "Nadir", "Notturni");
        var copies = Path.Combine(Music, "Copie");
        Directory.CreateDirectory(album);
        Directory.CreateDirectory(copies);
        File.WriteAllText(Path.Combine(album, "01 Corsa.mp3"), "a");
        File.WriteAllText(Path.Combine(copies, "Corsa.mp3"), "b");
        var paths = new PortablePaths(Path.Combine(_root, "App"));
        using var db = LibraryDatabase.InMemory();
        db.UpsertTracks([
            new Track { Path = paths.ToStored(Path.Combine(copies, "Corsa.mp3")), Title = "Corsa", Artist = "Nadir", Album = "Notturni", TrackNumber = 1, ModifiedTicks = 1 },
            new Track { Path = paths.ToStored(Path.Combine(album, "01 Corsa.mp3")), Title = "Corsa", Artist = "Nadir", Album = "Notturni", TrackNumber = 1, ModifiedTicks = 1 },
        ]);

        var plan = new FileOrganizer(db, paths).Plan(db.LoadAllTracks(), FileOrganizer.DefaultPattern, [Music], null);

        Assert.Equal(Path.Combine(album, "01 - Corsa.mp3"), plan.Single(m => m.From.StartsWith(album)).To);
        Assert.Equal(Path.Combine(album, "01 - Corsa (2).mp3"), plan.Single(m => m.From.StartsWith(copies)).To);
    }

    [Fact]
    public void KeepFolderOnlyRenames()
    {
        var dir = Path.Combine(Music, "Vari", "Rock");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "x.mp3"), "a");
        var paths = new PortablePaths(Path.Combine(_root, "App"));
        using var db = LibraryDatabase.InMemory();
        db.UpsertTracks([new Track { Path = paths.ToStored(Path.Combine(dir, "x.mp3")), Title = "Corsa", Artist = "Nadir", Album = "Notturni", TrackNumber = 1, ModifiedTicks = 1 }]);

        var plan = new FileOrganizer(db, paths).Plan(db.LoadAllTracks(), FileOrganizer.DefaultPattern, [Music], FileOrganizer.KeepFolder);

        Assert.Equal(Path.Combine(dir, "01 - Corsa.mp3"), plan.Single().To);
    }

    [Fact]
    public void EmptiedFoldersAreRemovedButNotTheMusicFolder()
    {
        var dir = Path.Combine(Music, "a", "b");
        var other = Path.Combine(_root, "Altra");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "x.mp3"), "a");
        var paths = new PortablePaths(Path.Combine(_root, "App"));
        using var db = LibraryDatabase.InMemory();
        db.UpsertTracks([new Track { Path = paths.ToStored(Path.Combine(dir, "x.mp3")), Title = "Corsa", ModifiedTicks = 1 }]);
        var organizer = new FileOrganizer(db, paths);

        organizer.Execute(organizer.Plan(db.LoadAllTracks(), "<Titolo>", [Music], other));

        Assert.True(File.Exists(Path.Combine(other, "Corsa.mp3")));
        Assert.False(Directory.Exists(Path.Combine(Music, "a")));
        Assert.True(Directory.Exists(Music));
    }
}
