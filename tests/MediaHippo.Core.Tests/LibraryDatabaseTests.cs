using MediaHippo.Core.Library;

namespace MediaHippo.Core.Tests;

public class LibraryDatabaseTests
{
    private static Track T(string path, string title, string artist, string album = "Album") =>
        new() { Path = path, Title = title, Artist = artist, Album = album, FileSize = 1, ModifiedTicks = 1 };

    [Fact]
    public void UpsertAssignsIdsAndUpdatesInPlace()
    {
        using var db = LibraryDatabase.InMemory();
        var a = T("@/m/a.mp3", "Uno", "Artista");
        db.UpsertTracks([a]);
        Assert.True(a.Id > 0);

        var a2 = T("@/m/a.mp3", "Uno (remaster)", "Artista");
        db.UpsertTracks([a2]);
        Assert.Equal(a.Id, a2.Id);
        Assert.Equal(1, db.CountTracks());
        Assert.Equal("Uno (remaster)", db.LoadAllTracks().Single().Title);
    }

    [Fact]
    public void SearchMatchesPrefixesAcrossFieldsAndIgnoresAccents()
    {
        using var db = LibraryDatabase.InMemory();
        var t1 = T("@/m/1.mp3", "Perché no", "Lucio Battisti", "Anima latina");
        var t2 = T("@/m/2.mp3", "Yesterday", "The Beatles", "Help!");
        db.UpsertTracks([t1, t2]);

        Assert.Equal([t1.Id], db.Search("batt anima"));
        Assert.Equal([t1.Id], db.Search("perche"));
        Assert.Equal([t2.Id], db.Search("beat"));
        Assert.Empty(db.Search("battisti yesterday"));
    }

    [Fact]
    public void SearchStaysInSyncAfterUpdateAndDelete()
    {
        using var db = LibraryDatabase.InMemory();
        var t = T("@/m/1.mp3", "Vecchio", "X");
        db.UpsertTracks([t]);
        db.UpsertTracks([T("@/m/1.mp3", "Nuovo", "X")]);
        Assert.Empty(db.Search("vecchio"));
        Assert.Single(db.Search("nuovo"));

        db.DeleteTracks([t.Id]);
        Assert.Empty(db.Search("nuovo"));
    }

    [Fact]
    public void PlaylistsKeepOrder()
    {
        using var db = LibraryDatabase.InMemory();
        var tracks = new[] { T("@/a", "a", "x"), T("@/b", "b", "x"), T("@/c", "c", "x") };
        db.UpsertTracks(tracks);
        var id = db.CreatePlaylist("Preferiti");
        db.SavePlaylistTracks(id, [tracks[2].Id, tracks[0].Id]);
        db.AppendToPlaylist(id, [tracks[1].Id]);

        Assert.Equal([tracks[2].Id, tracks[0].Id, tracks[1].Id], db.LoadPlaylistTrackIds(id));
        Assert.Equal("Preferiti", db.LoadPlaylists().Single().Name);
    }

    [Fact]
    public void RatingAndPlaysPersist()
    {
        using var db = LibraryDatabase.InMemory();
        var t = T("@/a", "a", "x");
        db.UpsertTracks([t]);
        db.SetRating(t.Id, 4);
        db.RecordPlay(t.Id, DateTime.UtcNow);
        var loaded = db.LoadAllTracks().Single();
        Assert.Equal(4, loaded.Rating);
        Assert.Equal(1, loaded.PlayCount);
    }
}
