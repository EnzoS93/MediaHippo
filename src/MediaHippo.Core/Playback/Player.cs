using MediaHippo.Core.Audio;
using MediaHippo.Core.Library;
using MediaHippo.Core.Portable;

namespace MediaHippo.Core.Playback;

/// <summary>Collega coda, motore audio e libreria. Gli eventi possono arrivare da un thread audio.</summary>
public sealed class Player : IDisposable
{
    private readonly IAudioEngine _engine;
    private readonly MusicLibrary _library;
    private readonly PortablePaths _paths;
    private readonly Lock _gate = new();

    public Player(IAudioEngine engine, MusicLibrary library, PortablePaths paths, PlaybackQueue? queue = null)
    {
        _engine = engine;
        _library = library;
        _paths = paths;
        Queue = queue ?? new PlaybackQueue();
        _engine.NextTrackProvider = ProvideNext;
        _engine.GainProvider = GainFor;
        _engine.AdvancedToNext += OnAdvancedToNext;
        _engine.SourceEndedWithoutGapless += OnEndedWithoutGapless;
        _engine.PlaybackFailed += OnPlaybackFailed;
    }

    public PlaybackQueue Queue { get; }

    public IAudioEngine Engine => _engine;

    public Track? Current
    {
        get { lock (_gate) return Queue.Current; }
    }

    /// <summary>Il brano corrente è cambiato (anche a null quando la coda finisce).</summary>
    public event Action<Track?>? CurrentChanged;

    public event Action<string>? Error;

    /// <summary>
    /// Se vero, alla fine del brano corrente la riproduzione si ferma (timer "fine del brano"):
    /// la coda passa al successivo ma non lo avvia. Si spegne da solo quando scatta.
    /// </summary>
    public bool StopAfterCurrent { get; set; }

    /// <summary>Volume uniforme: vale dal prossimo brano aperto.</summary>
    public ReplayGainMode ReplayGainMode { get; set; } = ReplayGainMode.Track;

    /// <summary>Correzione in dB aggiunta al guadagno ReplayGain.</summary>
    public double ReplayGainPreamp { get; set; }

    // Brani che il motore sta per aprire, per sapere quale guadagno applicare a ciascun percorso.
    private readonly Dictionary<string, Track> _opening = new(StringComparer.OrdinalIgnoreCase);

    private void OnPlaybackFailed(string absolutePath, string reason)
    {
        Track? track;
        lock (_opening) _opening.TryGetValue(absolutePath, out track);
        // Il brano resta segnato nella libreria, così si ritrova nel pannello Salute.
        if (track is not null) _library.SetPlayError(track, reason);
        Error?.Invoke($"{Path.GetFileName(absolutePath)}: {reason}");
    }

    private void Remember(string absolutePath, Track track)
    {
        lock (_opening)
        {
            if (_opening.Count > 8) _opening.Clear();
            _opening[absolutePath] = track;
        }
    }

    private float GainFor(string absolutePath)
    {
        Track? track;
        lock (_opening) _opening.TryGetValue(absolutePath, out track);
        return track is null ? 1f : ReplayGain.Factor(track, ReplayGainMode, ReplayGainPreamp);
    }

    /// <summary>La riproduzione si è fermata per <see cref="StopAfterCurrent"/>.</summary>
    public event Action? StoppedAfterCurrent;

    public void PlayTracks(IReadOnlyList<Track> tracks, int startIndex)
    {
        lock (_gate) Queue.Replace(tracks, startIndex);
        StartCurrent();
    }

    public void PlayQueueItem(int itemIndex)
    {
        bool ok;
        lock (_gate) ok = Queue.JumpTo(itemIndex);
        if (ok) StartCurrent();
    }

    public void Enqueue(IEnumerable<Track> tracks)
    {
        bool wasEmpty;
        lock (_gate)
        {
            wasEmpty = Queue.Current is null;
            Queue.Enqueue(tracks);
        }
        if (wasEmpty) StartCurrent();
    }

    public void PlayNext(IEnumerable<Track> tracks)
    {
        lock (_gate) Queue.PlayNext(tracks);
    }

    public void TogglePause()
    {
        switch (_engine.State)
        {
            case PlaybackState.Playing: _engine.Pause(); break;
            case PlaybackState.Paused: _engine.Resume(); break;
            default: StartCurrent(); break;
        }
    }

    public void Next()
    {
        Track? next;
        lock (_gate) next = Queue.MoveNext(userRequested: true);
        if (next is null) { _engine.Stop(); CurrentChanged?.Invoke(null); return; }
        StartCurrent();
    }

    public void Previous()
    {
        // Come nei lettori classici: dopo 3 secondi "indietro" riparte dall'inizio del brano.
        if (_engine.Position > TimeSpan.FromSeconds(3))
        {
            _engine.Seek(TimeSpan.Zero);
            return;
        }
        lock (_gate) Queue.MovePrevious();
        StartCurrent();
    }

    public void Stop()
    {
        _engine.Stop();
    }

    private void StartCurrent()
    {
        // Prova il brano corrente; se un file non si apre passa al successivo (massimo 20 tentativi).
        for (var attempt = 0; attempt < 20; attempt++)
        {
            Track? track;
            lock (_gate) track = Queue.Current;
            if (track is null) { CurrentChanged?.Invoke(null); return; }

            var absolute = _paths.ToAbsolute(track.Path);
            Remember(absolute, track);
            if (_engine.Play(absolute))
            {
                _library.RecordPlay(track);
                CurrentChanged?.Invoke(track);
                return;
            }

            lock (_gate)
                if (Queue.MoveNext(userRequested: true) is null) break;
        }
        CurrentChanged?.Invoke(null);
    }

    private string? ProvideNext()
    {
        if (StopAfterCurrent) return null;
        lock (_gate)
        {
            var next = Queue.PeekNext();
            if (next is null) return null;
            var absolute = _paths.ToAbsolute(next.Path);
            Remember(absolute, next);
            return absolute;
        }
    }

    private void OnAdvancedToNext(string? path)
    {
        if (path is null && StopAfterCurrent)
        {
            StopAtNext();
            return;
        }
        Track? track = null;
        lock (_gate)
        {
            if (path is not null) track = Queue.MoveNext(userRequested: false);
        }
        if (track is not null) _library.RecordPlay(track);
        CurrentChanged?.Invoke(track);
    }

    private void OnEndedWithoutGapless()
    {
        if (StopAfterCurrent)
        {
            StopAtNext();
            return;
        }
        Track? next;
        lock (_gate) next = Queue.MoveNext(userRequested: false);
        if (next is null) { CurrentChanged?.Invoke(null); return; }
        // Fuori dal thread audio di BASS.
        ThreadPool.QueueUserWorkItem(_ => StartCurrent());
    }

    /// <summary>Fine del brano con il timer attivo: prepara il successivo senza avviarlo.</summary>
    private void StopAtNext()
    {
        StopAfterCurrent = false;
        Track? next;
        lock (_gate) next = Queue.MoveNext(userRequested: false);
        _engine.Stop();
        CurrentChanged?.Invoke(next);
        StoppedAfterCurrent?.Invoke();
    }

    public void Dispose()
    {
        _engine.AdvancedToNext -= OnAdvancedToNext;
        _engine.SourceEndedWithoutGapless -= OnEndedWithoutGapless;
        _engine.Dispose();
    }
}
