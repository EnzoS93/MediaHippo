using MediaHippo.Core.Audio;
using MediaHippo.Core.Library;
using MediaHippo.Core.Playback;
using MediaHippo.Core.Portable;

namespace MediaHippo.Core.Tests;

public sealed class ReplayGainTests
{
    [Fact]
    public void FactorUsesTrackOrAlbumGainAndNeverClips()
    {
        var t = new Track { TrackGain = -6.0206, AlbumGain = -12.0412 };
        Assert.Equal(0.5f, ReplayGain.Factor(t, ReplayGainMode.Track, 0), 0.001f);
        Assert.Equal(0.25f, ReplayGain.Factor(t, ReplayGainMode.Album, 0), 0.001f);
        Assert.Equal(1f, ReplayGain.Factor(t, ReplayGainMode.Off, 0));
        Assert.Equal(1f, ReplayGain.Factor(t, ReplayGainMode.Track, 6.0206), 0.001f);

        // Senza valore d'album si usa quello del brano, e viceversa.
        Assert.Equal(0.5f, ReplayGain.Factor(new Track { TrackGain = -6.0206 }, ReplayGainMode.Album, 0), 0.001f);
        Assert.Equal(1f, ReplayGain.Factor(new Track(), ReplayGainMode.Track, 0));

        // +12 dB su un brano con picco 0.8: ci si ferma a 1/0.8 per non distorcere.
        var loud = new Track { TrackGain = 12, Peak = 0.8 };
        Assert.Equal(1.25f, ReplayGain.Factor(loud, ReplayGainMode.Track, 0), 0.001f);
    }

    [Fact]
    public void DatabaseKeepsGainsAndRescanDoesNotEraseThem()
    {
        using var db = LibraryDatabase.InMemory();
        var track = new Track { Path = @"F:\a.flac", Title = "A", ModifiedTicks = 1 };
        db.UpsertTracks([track]);
        var saved = db.LoadAllTracks().Single();
        saved.TrackGain = -3.5; saved.AlbumGain = -4; saved.Peak = 0.9;
        db.SaveGains([saved]);

        // Una nuova lettura dei tag senza ReplayGain non cancella i valori analizzati.
        db.UpsertTracks([new Track { Path = @"F:\a.flac", Title = "A2", ModifiedTicks = 2 }]);
        var loaded = db.LoadAllTracks().Single();
        Assert.Equal("A2", loaded.Title);
        Assert.Equal(-3.5, loaded.TrackGain);
        Assert.Equal(-4, loaded.AlbumGain);
        Assert.Equal(0.9, loaded.Peak);
    }

    /// <summary>Motore finto: ogni file è un seno con l'ampiezza scritta nel nome ("-20.mp3" = -20 dBFS).</summary>
    private sealed class AnalyzeOnlyEngine : IAudioEngine
    {
        public bool IsAvailable => true;
        public string? UnavailableReason => null;
        public PlaybackState State => PlaybackState.Stopped;
        public TimeSpan Position => TimeSpan.Zero;
        public TimeSpan Duration => TimeSpan.Zero;
        public double Volume { get; set; }
        public bool Gapless { get; set; }
        public double CrossfadeSeconds { get; set; }
        public Func<string, float>? GainProvider { get; set; }
        public Func<string?>? NextTrackProvider { get; set; }
        public event Action<string?>? AdvancedToNext { add { } remove { } }
        public event Action? SourceEndedWithoutGapless { add { } remove { } }
        public event Action<string, string>? PlaybackFailed { add { } remove { } }
        public bool Play(string absolutePath) => false;
        public void Pause() { }
        public void Resume() { }
        public void Stop() { }
        public void Seek(TimeSpan position) { }
        public void Dispose() { }

        public LoudnessMeter? Analyze(string absolutePath, CancellationToken cancellation)
        {
            var name = Path.GetFileNameWithoutExtension(absolutePath);
            if (!double.TryParse(name, System.Globalization.CultureInfo.InvariantCulture, out var dbfs)) return null;
            var amplitude = Math.Pow(10, dbfs / 20);
            var meter = new LoudnessMeter(48000, 2);
            var data = new float[48000 * 2 * 5];
            for (var i = 0; i < data.Length / 2; i++)
                data[2 * i] = data[2 * i + 1] = (float)(amplitude * Math.Sin(2 * Math.PI * 1000 * i / 48000));
            meter.Add(data);
            return meter;
        }
    }

    private static string P(string folder, string name) => Path.Combine(Path.GetTempPath(), "mh-rg", folder, name);

    [Fact]
    public async Task AnalyzerMeasuresTracksAndCompleteAlbumsOnly()
    {
        using var db = LibraryDatabase.InMemory();
        db.UpsertTracks([
            new Track { Path = P("A", "-20.flac"), Album = "Completo", Artist = "X", ModifiedTicks = 1 },
            new Track { Path = P("A", "-26.flac"), Album = "Completo", Artist = "X", ModifiedTicks = 1 },
            new Track { Path = P("B", "-14.flac"), Album = "Parziale", Artist = "Y", ModifiedTicks = 1 },
            new Track { Path = P("B", "-30.flac"), Album = "Parziale", Artist = "Y", ModifiedTicks = 1 },
            new Track { Path = P("C", "rotto.flac"), Album = "", Artist = "Z", ModifiedTicks = 1 },
        ]);
        var library = new MusicLibrary(db);
        library.Load();
        var all = library.Snapshot();
        var toAnalyze = all.Where(t => !t.Path.EndsWith("-30.flac")).ToList();

        var analyzer = new VolumeAnalyzer(new AnalyzeOnlyEngine(), db, new PortablePaths(Path.GetTempPath()));
        var result = await analyzer.AnalyzeAsync(toAnalyze, all);

        Assert.Equal(3, result.Analyzed);
        Assert.Equal(1, result.Failed);
        Assert.Equal(1, result.AlbumsWithGain);
        var saved = db.LoadAllTracks().ToDictionary(t => Path.GetFileNameWithoutExtension(t.Path));
        // Riferimento -18 LUFS: un seno a -20 dBFS misura -20 LUFS, quindi +2 dB.
        Assert.Equal(2, saved["-20"].TrackGain!.Value, 1);
        Assert.Equal(8, saved["-26"].TrackGain!.Value, 1);
        Assert.Equal(-4, saved["-14"].TrackGain!.Value, 1);
        Assert.Equal(0.1, saved["-20"].Peak!.Value, 2);
        // Album completo: loudness media dei blocchi (energia) di -20 e -26 ≈ -22.03 LUFS → +4.03 dB.
        Assert.Equal(4.03, saved["-20"].AlbumGain!.Value, 1);
        Assert.Equal(saved["-20"].AlbumGain, saved["-26"].AlbumGain);
        // Album parziale (manca -30): niente guadagno d'album.
        Assert.Null(saved["-14"].AlbumGain);
        Assert.Null(saved["rotto"].TrackGain);
    }
}
