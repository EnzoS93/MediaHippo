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
}
