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
        _engine.AdvancedToNext += OnAdvancedToNext;
        _engine.SourceEndedWithoutGapless += OnEndedWithoutGapless;
        _engine.PlaybackFailed += (path, reason) => Error?.Invoke($"{Path.GetFileName(path)}: {reason}");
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

            if (_engine.Play(_paths.ToAbsolute(track.Path)))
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
        lock (_gate)
        {
            var next = Queue.PeekNext();
            return next is null ? null : _paths.ToAbsolute(next.Path);
        }
    }

    private void OnAdvancedToNext(string? path)
    {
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
        Track? next;
        lock (_gate) next = Queue.MoveNext(userRequested: false);
        if (next is null) { CurrentChanged?.Invoke(null); return; }
        // Fuori dal thread audio di BASS.
        ThreadPool.QueueUserWorkItem(_ => StartCurrent());
    }

    public void Dispose()
    {
        _engine.AdvancedToNext -= OnAdvancedToNext;
        _engine.SourceEndedWithoutGapless -= OnEndedWithoutGapless;
        _engine.Dispose();
    }
}
