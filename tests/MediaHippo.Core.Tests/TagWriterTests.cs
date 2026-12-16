using MediaHippo.Core.Library;

namespace MediaHippo.Core.Tests;

public sealed class TagWriterTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mh-tags-" + Guid.NewGuid().ToString("N"));

    public TagWriterTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    /// <summary>Un WAV vero di 1 secondo di silenzio, così TagLib# lo apre e lo modifica.</summary>
    private string MakeWav(string name)
    {
        var path = Path.Combine(_dir, name);
        const int rate = 8000, seconds = 1;
        var dataSize = rate * seconds * 2;
        using var w = new BinaryWriter(File.Create(path));
        w.Write("RIFF"u8); w.Write(36 + dataSize); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(dataSize); w.Write(new byte[dataSize]);
        return path;
    }

    [Fact]
    public void WrittenTagsAreReadBack()
    {
        var path = MakeWav("brano.wav");
        TagWriter.Write(path, new TrackTags("Marea", "Lago; Ospite", "Lago", "Profondità", "Ambient", 2021, 3, 1));

        var track = new TagLibTagReader().Read(path);
        Assert.Equal("Marea", track.Title);
        Assert.Equal("Lago; Ospite", track.Artist);
        Assert.Equal("Profondità", track.Album);
        Assert.Equal("Ambient", track.Genre);
        Assert.Equal(2021, track.Year);
        Assert.Equal(3, track.TrackNumber);
    }

    [Fact]
    public void SaveUpdatesDatabaseAndLibrary()
    {
        var path = MakeWav("altro.wav");
        using var db = LibraryDatabase.InMemory();
        var library = new MusicLibrary(db);
        var track = new TagLibTagReader().Read(path);
        track.Path = path;
        db.UpsertTracks([track]);
        library.Apply([track]);

        TagWriter.Save(track, path, new TrackTags("Nuovo titolo", "Artista", "", "Album", "", 1999, 1, 0), db, library);

        Assert.Single(library.Query("Nuovo titolo"));
        Assert.Equal(new FileInfo(path).Length, track.FileSize);
        Assert.Single(db.Search("Nuovo"));
    }
}
