using MediaHippo.Core.Library;

namespace MediaHippo.Core.Tests;

public class M3uPlaylistTests
{
    [Fact]
    public void ExportThenImportGivesSamePaths()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mh-m3u-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "Musica"));
        try
        {
            var a = Path.Combine(dir, "Musica", "è bello.mp3");
            var list = Path.Combine(dir, "lista.m3u8");
            M3uPlaylist.Export(list, [(a, new Track { Title = "È bello", Artist = "X", DurationMs = 61000 })]);

            Assert.Contains("Musica", File.ReadAllText(list));
            Assert.Equal([a], M3uPlaylist.Import(list));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
