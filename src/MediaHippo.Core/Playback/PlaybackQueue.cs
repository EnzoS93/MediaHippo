using MediaHippo.Core.Library;

namespace MediaHippo.Core.Playback;

public enum RepeatMode
{
    Off,
    All,
    One,
}

/// <summary>Coda di riproduzione con modalità casuale e ripetizione.</summary>
public sealed class PlaybackQueue
{
    private readonly List<Track> _items = [];
    private List<int> _order = [];
    private int _position = -1;
    private readonly Random _random;

    public PlaybackQueue(Random? random = null)
    {
        _random = random ?? Random.Shared;
    }

    public event Action? Changed;

    public IReadOnlyList<Track> Items => _items;

    public RepeatMode Repeat { get; set; } = RepeatMode.Off;

    public bool Shuffle
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            var current = CurrentIndex;
            RebuildOrder(current);
            Changed?.Invoke();
        }
    }

    /// <summary>Indice nella lista <see cref="Items"/> del brano corrente, -1 se nessuno.</summary>
    public int CurrentIndex => _position >= 0 && _position < _order.Count ? _order[_position] : -1;

    public Track? Current => CurrentIndex >= 0 ? _items[CurrentIndex] : null;

    /// <summary>Sostituisce la coda e parte dal brano indicato.</summary>
    public void Replace(IEnumerable<Track> tracks, int startIndex = 0)
    {
        _items.Clear();
        _items.AddRange(tracks);
        RebuildOrder(_items.Count == 0 ? -1 : Math.Clamp(startIndex, 0, _items.Count - 1));
        Changed?.Invoke();
    }

    public void Enqueue(IEnumerable<Track> tracks)
    {
        var start = _items.Count;
        _items.AddRange(tracks);
        for (var i = start; i < _items.Count; i++)
        {
            if (Shuffle && _order.Count > _position + 1)
                _order.Insert(_random.Next(_position + 1, _order.Count + 1), i);
            else
                _order.Add(i);
        }
        if (_position < 0 && _items.Count > 0) _position = 0;
        Changed?.Invoke();
    }

    /// <summary>Inserisce i brani subito dopo quello corrente.</summary>
    public void PlayNext(IEnumerable<Track> tracks)
    {
        var list = tracks.ToList();
        var start = _items.Count;
        _items.AddRange(list);
        var insertAt = Math.Max(_position + 1, 0);
        for (var i = 0; i < list.Count; i++) _order.Insert(insertAt + i, start + i);
        if (_position < 0 && _items.Count > 0) _position = 0;
        Changed?.Invoke();
    }

    public void Clear()
    {
        _items.Clear();
        _order.Clear();
        _position = -1;
        Changed?.Invoke();
    }

    public bool JumpTo(int itemIndex)
    {
        var pos = _order.IndexOf(itemIndex);
        if (pos < 0) return false;
        _position = pos;
        Changed?.Invoke();
        return true;
    }

    /// <summary>Il brano che seguirà, senza spostarsi (serve per il gapless).</summary>
    public Track? PeekNext()
    {
        var next = NextPosition(userRequested: false);
        return next is { } p ? _items[_order[p]] : null;
    }

    /// <summary>Indici (in <see cref="Items"/>) dei prossimi brani, nell'ordine in cui verranno riprodotti.</summary>
    public List<int> Upcoming(int max)
    {
        var list = new List<int>();
        for (var p = _position + 1; p < _order.Count && list.Count < max; p++) list.Add(_order[p]);
        return list;
    }

    /// <summary>Passa al brano successivo. userRequested=true ignora la ripetizione del singolo brano.</summary>
    public Track? MoveNext(bool userRequested = true)
    {
        var next = NextPosition(userRequested);
        if (next is null) return null;
        _position = next.Value;
        Changed?.Invoke();
        return Current;
    }

    public Track? MovePrevious()
    {
        if (_order.Count == 0) return null;
        if (_position > 0) _position--;
        else if (Repeat == RepeatMode.All) _position = _order.Count - 1;
        Changed?.Invoke();
        return Current;
    }

    private int? NextPosition(bool userRequested)
    {
        if (_order.Count == 0) return null;
        if (!userRequested && Repeat == RepeatMode.One) return _position;
        if (_position + 1 < _order.Count) return _position + 1;
        return Repeat != RepeatMode.Off ? 0 : null;
    }

    private void RebuildOrder(int currentItem)
    {
        _order = Enumerable.Range(0, _items.Count).ToList();
        if (Shuffle && _order.Count > 1)
        {
            // Fisher-Yates, con il brano corrente sempre in testa.
            for (var i = _order.Count - 1; i > 0; i--)
            {
                var j = _random.Next(i + 1);
                (_order[i], _order[j]) = (_order[j], _order[i]);
            }
            if (currentItem >= 0)
            {
                _order.Remove(currentItem);
                _order.Insert(0, currentItem);
            }
        }
        _position = currentItem < 0 ? -1 : _order.IndexOf(currentItem);
    }
}
