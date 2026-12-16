using MediaHippo.Core.Library;

namespace MediaHippo.Core.Tests;

public sealed class DuplicateFinderTests
{
    private static Track T(string artist, string title, int seconds, string path, int bitrate = 320, string codec = "MPEG Audio") => new()
    {
        Artist = artist, Title = title, DurationMs = seconds * 1000, Path = path, Bitrate = bitrate, Codec = codec,
    };

    [Fact]
    public void FindsCopiesIgnoringCaseAccentsAndVersionWords()
    {
        var a = T("Lucio Dalla", "Caruso", 302, "a.mp3", 192);
        var b = T("lucio dalla", "Caruso (Remastered 2009)", 303, "b.flac", 900, "FLAC");
        var c = T("Lucio Dallà", "CARUSO", 301, "c.mp3", 320);
        var other = T("Lucio Dalla", "Anna e Marco", 250, "d.mp3");

        var groups = DuplicateFinder.Find([a, b, c, other]);

        var group = Assert.Single(groups);
        Assert.Equal(3, group.Tracks.Count);
        Assert.Same(b, group.Best);                      // FLAC vince
        Assert.Equal(2, group.Worse.Count());
    }

    [Fact]
    public void DifferentDurationsAreDifferentVersions()
    {
        var studio = T("Band", "Song", 200, "s.mp3");
        var studio2 = T("Band", "Song", 201, "s2.mp3", 128);
        var live = T("Band", "Song", 420, "live.mp3");

        var group = Assert.Single(DuplicateFinder.Find([studio, studio2, live]));
        Assert.DoesNotContain(live, group.Tracks);
        Assert.Same(studio, group.Best);                 // bitrate più alto
    }

    [Fact]
    public void NormalizeStripsPunctuationAndNoise()
    {
        Assert.Equal("caffe nero", DuplicateFinder.Normalize("Caffè  Nero!"));
        Assert.Equal("song", DuplicateFinder.Normalize("Song - Radio Edit"));
        Assert.Equal("song live", DuplicateFinder.Normalize("Song (Live)"));
    }
}
