using MediaHippo.Core.Library;
using MediaHippo.Core.Portable;

namespace MediaHippo.Core.Tests;

public sealed class LibraryScannerTests : IDisposable
{
    private sealed class FakeTagReader : ITagReader
    {
        public int Reads;
        public Track Read(string absolutePath)
        {
            Interlocked.Increment(ref Reads);
            return new Track { Title = Path.GetFileNameWithoutExtension(absolutePath), Artist = "Test" };
        }
    }

    private readonly string _root = Path.Combine(Path.GetTempPath(), "mh-test-" + Guid.NewGuid().ToString("N"));
    private readonly string _music;
    private readonly PortablePaths _paths;

    public LibraryScannerTests()
    {
        _music = Path.Combine(_root, "Musica");
        Directory.CreateDirectory(Path.Combine(_music, "B"));
        Directory.CreateDirectory(Path.Combine(_music, "A", "CD1"));
        File.WriteAllText(Path.Combine(_music, "A", "CD1", "01.mp3"), "x");
        File.WriteAllText(Path.Combine(_music, "A", "CD1", "02.flac"), "x");
        File.WriteAllText(Path.Combine(_music, "B", "01.ogg"), "x");
        File.WriteAllText(Path.Combine(_music, "B", "cover.jpg"), "x");
        _paths = new PortablePaths(Path.Combine(_root, "MediaHippo"));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task ScansOnlyChangedFilesOnRescan()
    {
        using var db = LibraryDatabase.InMemory();
        var reader = new FakeTagReader();
        var scanner = new LibraryScanner(db, _paths, reader);
        var folders = new[] { _paths.ToStored(_music) };

        var first = await scanner.ScanAsync(folders, 3);
        Assert.Equal(3, first.Added);
        Assert.Equal(3, reader.Reads);

        var second = await scanner.ScanAsync(folders, 3);
        Assert.Equal(0, second.Added + second.Updated + second.Removed);
        Assert.Equal(3, second.Unchanged);
        Assert.Equal(3, reader.Reads);

        var changed = Path.Combine(_music, "B", "01.ogg");
        File.WriteAllText(changed, "modificato");
        File.SetLastWriteTimeUtc(changed, DateTime.UtcNow.AddMinutes(1));
        File.Delete(Path.Combine(_music, "A", "CD1", "02.flac"));
        File.WriteAllText(Path.Combine(_music, "B", "02.opus"), "x");

        var third = await scanner.ScanAsync(folders, 2);
        Assert.Equal(1, third.Added);
        Assert.Equal(1, third.Updated);
        Assert.Equal(1, third.Removed);
        Assert.Equal(3, db.CountTracks());
    }

    [Fact]
    public async Task ForcedRescanRereadsUnchangedFilesAndKeepsRatings()
    {
        using var db = LibraryDatabase.InMemory();
        var reader = new FakeTagReader();
        var scanner = new LibraryScanner(db, _paths, reader);
        var folders = new[] { _paths.ToStored(_music) };
        await scanner.ScanAsync(folders, 3);
        var track = db.LoadAllTracks()[0];
        db.SetRating(track.Id, 5);

        var forced = await scanner.ScanAsync(folders, 3, forceReread: true);

        Assert.Equal(3, forced.Updated);
        Assert.Equal(0, forced.Added);
        Assert.Equal(6, reader.Reads);
        Assert.Equal(5, db.LoadAllTracks().Single(t => t.Id == track.Id).Rating);
    }

    [Fact]
    public async Task MissingFolderDoesNotEmptyLibrary()
    {
        using var db = LibraryDatabase.InMemory();
        var scanner = new LibraryScanner(db, _paths, new FakeTagReader());
        await scanner.ScanAsync([_paths.ToStored(_music)], 2);

        var result = await scanner.ScanAsync([_paths.ToStored(Path.Combine(_root, "NonInserita"))], 2);

        Assert.Equal(0, result.Removed);
        Assert.Equal(3, db.CountTracks());
    }

    [Fact]
    public async Task LibraryInMemoryGroupsAndQueries()
    {
        using var db = LibraryDatabase.InMemory();
        var scanner = new LibraryScanner(db, _paths, new FakeTagReader());
        var library = new MusicLibrary(db);
        scanner.BatchSaved += library.Apply;
        await scanner.ScanAsync([_paths.ToStored(_music)], 2);

        Assert.Equal(3, library.Count);
        Assert.Single(library.GetGroups(LibraryGrouping.Artist));
        Assert.Equal(2, library.GetGroups(LibraryGrouping.Folder).Count);
        Assert.Single(library.Query("02"));
    }

    [Fact]
    public async Task ScopedScanAddsAndRemovesOnlyInsideScope()
    {
        using var db = LibraryDatabase.InMemory();
        var scanner = new LibraryScanner(db, _paths, new FakeTagReader());
        await scanner.ScanAsync([_paths.ToStored(_music)], 2);

        var album = Path.Combine(_music, "C");
        Directory.CreateDirectory(album);
        File.WriteAllText(Path.Combine(album, "01.mp3"), "x");
        File.WriteAllText(Path.Combine(album, "02.mp3"), "x");
        var added = await scanner.ScanScopesAsync([album], 2);
        Assert.Equal(2, added.Added);
        Assert.Equal(5, db.CountTracks());

        // Cartella cancellata: i suoi brani spariscono, gli altri restano.
        Directory.Delete(Path.Combine(_music, "A"), recursive: true);
        var removed = await scanner.ScanScopesAsync([Path.Combine(_music, "A")], 2);
        Assert.Equal(2, removed.Removed);
        Assert.Equal(3, db.CountTracks());

        // SD tolta: cartella e genitore mancano, nulla viene rimosso.
        var gone = await scanner.ScanScopesAsync([Path.Combine(_root, "NonInserita", "Album")], 2);
        Assert.Equal(0, gone.Removed);
        Assert.Equal(3, db.CountTracks());
    }

    [Fact]
    public void WatcherScopesAndCollapse()
    {
        var file = Path.Combine(_music, "B", "01.ogg");
        Assert.Equal(Path.Combine(_music, "B"), FolderWatcher.ScopeFor(_music, file));
        Assert.Null(FolderWatcher.ScopeFor(_music, Path.Combine(_music, "B", "cover.jpg")));
        Assert.Equal(Path.Combine(_music, "A"), FolderWatcher.ScopeFor(_music, Path.Combine(_music, "A")));
        Assert.Equal(Path.Combine(_music, "Sparita"), FolderWatcher.ScopeFor(_music, Path.Combine(_music, "Sparita")));

        var collapsed = FolderWatcher.Collapse([Path.Combine(_music, "A", "CD1"), Path.Combine(_music, "A"), Path.Combine(_music, "B")]);
        Assert.Equal(2, collapsed.Count);
        Assert.Contains(Path.Combine(_music, "A"), collapsed);
    }

    [Fact]
    public async Task WatcherReportsNewAlbum()
    {
        using var watcher = new FolderWatcher(TimeSpan.FromMilliseconds(300));
        var album = Path.Combine(_music, "Nuovo");
        var reported = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Gli eventi possono arrivare in più gruppi: si aspetta quello che contiene il nuovo album.
        watcher.FoldersChanged += f =>
        {
            if (f.Any(x => x.Equals(album, StringComparison.OrdinalIgnoreCase) || album.StartsWith(x, StringComparison.OrdinalIgnoreCase)))
                reported.TrySetResult(f);
        };
        watcher.SetRoots([_music]);

        Directory.CreateDirectory(album);
        File.WriteAllText(Path.Combine(album, "01.mp3"), "x");

        var done = await Task.WhenAny(reported.Task, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.Same(reported.Task, done);
        Assert.NotEmpty(await reported.Task);
    }
}
