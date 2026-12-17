using MediaHippo.Core.Audio;
using MediaHippo.Core.Library;
using MediaHippo.Core.Playback;
using MediaHippo.Core.Portable;

namespace MediaHippo.Core.Tests;

public sealed class PlayerTests
{
    /// <summary>Motore finto: "suona" senza audio e permette di simulare la fine di un brano.</summary>
    private sealed class FakeEngine : IAudioEngine
    {
        public bool IsAvailable => true;
        public string? UnavailableReason => null;
        public PlaybackState State { get; private set; }
        public TimeSpan Position => TimeSpan.Zero;
        public TimeSpan Duration => TimeSpan.FromMinutes(3);
        public double Volume { get; set; } = 1;
        public bool Gapless { get; set; } = true;
        public double CrossfadeSeconds { get; set; }
        public Func<string?>? NextTrackProvider { get; set; }
        public Func<string, float>? GainProvider { get; set; }
        public string? Playing { get; private set; }
        public event Action<string?>? AdvancedToNext;
        public event Action? SourceEndedWithoutGapless;
        public event Action<string, string>? PlaybackFailed { add { } remove { } }

        public bool Play(string absolutePath) { Playing = absolutePath; State = PlaybackState.Playing; return true; }
        public void Pause() => State = PlaybackState.Paused;
        public void Resume() => State = PlaybackState.Playing;
        public void Stop() { State = PlaybackState.Stopped; Playing = null; }
        public void Seek(TimeSpan position) { }
        public void Dispose() { }

        /// <summary>Come fa BASS a fine brano: chiede il successivo e lo aggancia (gapless).</summary>
        public void EndCurrent()
        {
            if (!Gapless) { SourceEndedWithoutGapless?.Invoke(); return; }
            var next = NextTrackProvider?.Invoke();
            Playing = next;
            if (next is null) State = PlaybackState.Stopped;
            AdvancedToNext?.Invoke(next);
        }
    }

    private static (Player Player, FakeEngine Engine, List<Track> Tracks) Create()
    {
        var db = LibraryDatabase.InMemory();
        var root = Path.GetTempPath();
        var tracks = new List<Track>
        {
            new() { Path = Path.Combine(root, "uno.mp3"), Title = "Uno", ModifiedTicks = 1 },
            new() { Path = Path.Combine(root, "due.mp3"), Title = "Due", ModifiedTicks = 1 },
        };
        db.UpsertTracks(tracks);
        var library = new MusicLibrary(db);
        library.Load();
        var engine = new FakeEngine();
        var player = new Player(engine, library, new PortablePaths(Path.Combine(root, "MediaHippo")));
        return (player, engine, library.Snapshot());
    }

    [Fact]
    public void GainProviderAppliesReplayGainOfCurrentAndNextTrack()
    {
        var (player, engine, tracks) = Create();
        tracks[0].TrackGain = -6;
        tracks[1].TrackGain = 4;
        tracks[1].Peak = 0.5;
        player.PlayTracks(tracks, 0);

        Assert.Equal(0.501f, engine.GainProvider!(engine.Playing!), 0.001f);
        var next = engine.NextTrackProvider!()!;
        // +4 dB vorrebbe 1.58, ma con picco 0.5 il massimo senza distorsione è 2: resta 1.58.
        Assert.Equal(1.585f, engine.GainProvider(next), 0.001f);

        player.ReplayGainMode = ReplayGainMode.Off;
        Assert.Equal(1f, engine.GainProvider(next));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StopAfterCurrentStopsAndPreparesTheNextTrack(bool gapless)
    {
        var (player, engine, tracks) = Create();
        engine.Gapless = gapless;
        player.PlayTracks(tracks, 0);
        var stopped = 0;
        player.StoppedAfterCurrent += () => stopped++;

        player.StopAfterCurrent = true;
        engine.EndCurrent();

        Assert.Equal(1, stopped);
        Assert.False(player.StopAfterCurrent);
        Assert.Equal(PlaybackState.Stopped, engine.State);
        Assert.Equal(tracks[1].Title, player.Current?.Title);

        // Play riparte dal brano successivo.
        player.TogglePause();
        Assert.EndsWith("due.mp3", engine.Playing);
    }
}
