using MediaHippo.Core.Library;
using MediaHippo.Core.Online;

namespace MediaHippo.Core.Tests;

public sealed class MusicBrainzTests
{
    private const string RecordingSearch = """
        {"created":"2026-12-17T00:00:00Z","count":2,"offset":0,"recordings":[
          {"id":"r1","score":100,"title":"Ultima corsa","length":241000,
           "artist-credit":[{"name":"Nadir","artist":{"id":"a1","name":"Nadir"}}],
           "releases":[
             {"id":"rel-2005","title":"Notturni (Remaster)","status":"Official","date":"2005-03-01","country":"IT","track-count":11,
              "artist-credit":[{"name":"Nadir"}],"media":[{"position":1,"format":"CD","track-count":11}]},
             {"id":"rel-1994","title":"Notturni","status":"Official","date":"1994","country":"IT","track-count":10,
              "artist-credit":[{"name":"Nadir"}],"media":[{"position":1,"format":"CD","track-count":10}]}]},
          {"id":"r2","score":100,"title":"Ultima corsa (live)",
           "releases":[{"id":"rel-1994","title":"Notturni","date":"1994"}]}]}
        """;

    private const string Release = """
        {"id":"rel-1994","title":"Notturni","date":"1994-05-10",
         "artist-credit":[{"name":"Nadir","joinphrase":" & "},{"name":"Lago"}],
         "cover-art-archive":{"front":true,"count":2},
         "genres":[{"name":"rock","count":3},{"name":"new wave","count":5}],
         "media":[
           {"position":1,"format":"CD","tracks":[
             {"number":"1","position":1,"title":"Ultima corsa","length":241000,"recording":{"title":"Ultima corsa"}},
             {"number":"2","position":2,"title":"Alba sul ponte","length":200000,
              "artist-credit":[{"name":"Nadir","joinphrase":" feat. "},{"name":"Ospite"}]}]},
           {"position":2,"format":"CD","tracks":[
             {"number":"1","position":1,"title":"Ritorno","length":180000}]}]}
        """;

    [Fact]
    public void ParsesRecordingSearchWithoutDuplicatesOldestFirst()
    {
        var results = MusicBrainzClient.ParseRecordingSearch(RecordingSearch);
        Assert.Equal(["rel-1994", "rel-2005"], results.Select(r => r.Id));
        Assert.Equal("1994 · IT · CD · 10 brani", results[0].Details);
        Assert.Equal("1994", results[0].Year);
        Assert.Equal("CD", results[0].Format);
        Assert.Equal(10, results[0].TrackCount);
    }

    [Fact]
    public void ParsesReleaseWithDiscsCreditsGenreAndCover()
    {
        var release = MusicBrainzClient.ParseRelease(Release);
        Assert.Equal("Nadir & Lago", release.AlbumArtist);
        Assert.Equal(1994, release.Year);
        Assert.Equal("New Wave", release.Genre);
        Assert.True(release.HasFrontCover);
        Assert.Equal(3, release.Tracks.Count);
        Assert.Equal(new OnlineTrack(2, 1, "Ritorno", "", 180000), release.Tracks[2]);
        Assert.Equal("Nadir feat. Ospite", release.Tracks[1].Artist);
    }

    [Fact]
    public void MatchesLocalTracksByTitleNumberAndLength()
    {
        var online = MusicBrainzClient.ParseRelease(Release).Tracks;
        var local = new List<Track>
        {
            new() { Path = "x/02 alba sul ponte.mp3", Title = "", DurationMs = 199000 },
            new() { Path = "x/a.mp3", Title = "Ultima Corsa!", TrackNumber = 1, DurationMs = 240500 },
            new() { Path = "x/b.mp3", Title = "Tutt'altro brano", DurationMs = 400000 },
        };
        var matches = ReleaseMatcher.Match(local, online);
        Assert.Equal("Alba sul ponte", matches[0].Online?.Title);
        Assert.Equal("Ultima corsa", matches[1].Online?.Title);
        Assert.Null(matches[2].Online);
    }

    [Fact]
    public void SimilarityIgnoresCaseAccentsAndLeadingNumbers()
    {
        Assert.Equal(1, ReleaseMatcher.Similarity("03 - Città d'inverno", "citta d inverno"));
        Assert.True(ReleaseMatcher.Similarity("Neve lenta", "Neve lenta (live)") > 0.6);
        Assert.True(ReleaseMatcher.Similarity("Marea", "Abisso") < 0.3);
    }
}
