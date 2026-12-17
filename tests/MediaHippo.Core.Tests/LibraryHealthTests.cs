using System.Numerics;
using MediaHippo.Core.Audio;
using MediaHippo.Core.Library;
using MediaHippo.Core.Portable;

namespace MediaHippo.Core.Tests;

public sealed class LibraryHealthTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "mh-health-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    /// <summary>Rumore con lo spettro piatto fino a cutoffHz e niente sopra (come un MP3), in blocchi.</summary>
    private static float[] Noise(int sampleRate, double seconds, double? cutoffHz, int seed = 1, int bits = 0)
    {
        var random = new Random(seed);
        var total = (int)(sampleRate * seconds);
        var samples = new float[total];
        const int n = 8192;
        var block = new Complex[n];
        for (var start = 0; start < total; start += n)
        {
            for (var k = 0; k < n; k++) block[k] = Complex.Zero;
            for (var k = 1; k < n / 2; k++)
            {
                var hz = k * (double)sampleRate / n;
                if (cutoffHz is { } c && hz > c) continue;
                var amplitude = 1.0 / (1 + hz / 2000); // acuti più deboli, come nella musica
                var value = Complex.FromPolarCoordinates(amplitude, random.NextDouble() * 2 * Math.PI);
                block[k] = value;
                block[n - k] = Complex.Conjugate(value);
            }
            Fft.Inverse(block);
            for (var k = 0; k < n && start + k < total; k++)
            {
                var x = block[k].Real * 40;
                if (bits == 16) x = Math.Round(x * 32768) / 32768;
                samples[start + k] = (float)Math.Clamp(x, -1, 1);
            }
        }
        return samples;
    }

    private static (AudioQuality, int?)? Probe(float[] mono, int sampleRate, int bits)
    {
        var probe = new QualityProbe(sampleRate, 1, bits);
        probe.Add(mono);
        return probe.Result();
    }

    [Fact]
    public void FullBandNoiseIsGood()
    {
        var result = Probe(Noise(44_100, 10, null), 44_100, 16);
        Assert.Equal(AudioQuality.Good, result!.Value.Item1);
    }

    [Fact]
    public void SpectrumCutAt16KhzComesFromLossy()
    {
        var result = Probe(Noise(44_100, 10, 16_000), 44_100, 16);
        Assert.Equal(AudioQuality.FromLossy, result!.Value.Item1);
        Assert.InRange(result.Value.Item2!.Value, 15_700, 16_300);
    }

    [Fact]
    public void HiResFileWithCdSpectrumIsUpsampled()
    {
        var result = Probe(Noise(96_000, 6, 21_500), 96_000, 24);
        Assert.Equal(AudioQuality.Upsampled, result!.Value.Item1);
    }

    [Fact]
    public void TwentyFourBitsThatAreReallySixteenAreFake()
    {
        Assert.Equal(AudioQuality.Fake24Bit, Probe(Noise(48_000, 6, null, bits: 16), 48_000, 24)!.Value.Item1);
        Assert.Equal(AudioQuality.Good, Probe(Noise(48_000, 6, null), 48_000, 24)!.Value.Item1);
    }

    [Fact]
    public void SilenceSaysNothing() => Assert.Null(Probe(new float[44_100 * 5], 44_100, 16));

    [Fact]
    public void ChecksFilesCoversAndTags()
    {
        var album = Path.Combine(_root, "Musica", "Album");
        var bare = Path.Combine(_root, "Musica", "Sciolti");
        Directory.CreateDirectory(album);
        Directory.CreateDirectory(bare);
        File.WriteAllText(Path.Combine(album, "01.flac"), "");
        File.WriteAllText(Path.Combine(album, "Cover.JPG"), "");
        File.WriteAllText(Path.Combine(bare, "a.mp3"), "");
        var paths = new PortablePaths(Path.Combine(_root, "App"));

        Track Make(string path, Action<Track>? edit = null)
        {
            var t = new Track
            {
                Path = paths.ToStored(path), Title = "T", Artist = "A", Album = "B", TrackNumber = 1, Year = 2000, Genre = "Rock",
                DurationMs = 1000, SampleRate = 44_100, Codec = Path.GetExtension(path).TrimStart('.').ToUpperInvariant(),
            };
            edit?.Invoke(t);
            return t;
        }

        var good = Make(Path.Combine(album, "01.flac"), t => t.Quality = AudioQuality.Good);
        var loose = Make(Path.Combine(bare, "a.mp3"), t => { t.Album = ""; t.Genre = ""; t.PlayError = "Formato non riconosciuto"; });
        var gone = Make(Path.Combine(album, "02.flac"));
        var health = LibraryHealth.Check([good, loose, gone], paths);

        Assert.Equal([gone], health[HealthIssue.MissingFile]);
        Assert.Equal([loose], health[HealthIssue.NoCover]);
        Assert.Equal([loose], health[HealthIssue.MissingTags]);
        Assert.Equal([loose], health[HealthIssue.NoYearOrGenre]);
        Assert.Equal([loose], health[HealthIssue.Unplayable]);
        Assert.Empty(health[HealthIssue.NotAnalyzed]);
        Assert.Equal("Manca album", LibraryHealth.Describe(loose, HealthIssue.MissingTags));
    }

    [Fact]
    public void PlayErrorIsSavedAndClearedByAGoodPlay()
    {
        using var db = LibraryDatabase.InMemory();
        db.UpsertTracks([new Track { Path = "x.flac", Title = "x" }]);
        var library = new MusicLibrary(db);
        library.Load();
        var track = library.Snapshot()[0];
        library.SetPlayError(track, "rotto");
        track.Quality = AudioQuality.FromLossy;
        track.QualityCutoffHz = 16_000;
        db.SaveQuality([track]);

        var reloaded = db.LoadAllTracks()[0];
        Assert.Equal("rotto", reloaded.PlayError);
        Assert.Equal(AudioQuality.FromLossy, reloaded.Quality);
        Assert.Equal(16_000, reloaded.QualityCutoffHz);

        library.RecordPlay(track);
        Assert.Null(db.LoadAllTracks()[0].PlayError);
    }
}
