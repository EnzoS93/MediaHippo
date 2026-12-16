using MediaHippo.Core.Portable;

namespace MediaHippo.Core.Tests;

public class PortablePathsTests
{
    [Fact]
    public void SameDrivePathRoundTrips()
    {
        var root = Path.GetPathRoot(Path.GetTempPath())!;
        var paths = new PortablePaths(Path.Combine(root, "MediaHippo"));
        var music = Path.Combine(root, "Musica", "Album", "01.flac");

        var stored = paths.ToStored(music);

        Assert.StartsWith(PortablePaths.SameDrivePrefix, stored);
        Assert.DoesNotContain(":", stored);
        Assert.Equal(music, paths.ToAbsolute(stored));
    }

    [Fact]
    public void StoredPathFollowsNewDriveRoot()
    {
        var root = Path.GetPathRoot(Path.GetTempPath())!;
        var stored = new PortablePaths(Path.Combine(root, "MediaHippo")).ToStored(Path.Combine(root, "Musica", "a.mp3"));

        var moved = new PortablePaths(Path.Combine(root, "altrove", "MediaHippo"));

        Assert.Equal(Path.Combine(root, "Musica", "a.mp3"), moved.ToAbsolute(stored));
    }
}
