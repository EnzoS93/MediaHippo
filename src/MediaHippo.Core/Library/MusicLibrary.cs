namespace MediaHippo.Core.Library;

public enum LibraryGrouping
{
    Artist,
    AlbumArtist,
    Album,
    Genre,
    Year,
    Folder,
}

public sealed record LibraryGroup(string Key, string Name, int TrackCount);

/// <summary>
/// La libreria tenuta tutta in memoria: filtri, raggruppamenti e ordinamenti non toccano la SD.
/// La ricerca testuale usa l'indice full-text del database.
/// </summary>
public sealed class MusicLibrary
{
    private readonly LibraryDatabase _database;
    private readonly Dictionary<long, Track> _byId = [];
    private readonly Lock _gate = new();

    public MusicLibrary(LibraryDatabase database)
    {
        _database = database;
    }

    public event Action? Changed;

    public int Count
    {
        get { lock (_gate) return _byId.Count; }
    }

    public void Load()
    {
        var tracks = _database.LoadAllTracks();
        lock (_gate)
        {
            _byId.Clear();
            foreach (var t in tracks) _byId[t.Id] = t;
        }
        Changed?.Invoke();
    }

    /// <summary>Aggiorna la memoria con i brani appena salvati dalla scansione.</summary>
    public void Apply(IReadOnlyList<Track> saved)
    {
        lock (_gate)
        {
            foreach (var t in saved)
            {
                if (_byId.TryGetValue(t.Id, out var existing))
                {
                    // Mantiene le statistiche di ascolto, che la scansione non conosce.
                    t.Rating = existing.Rating;
                    t.PlayCount = existing.PlayCount;
                    t.LastPlayedTicks = existing.LastPlayedTicks;
                    t.AddedTicks = existing.AddedTicks;
                    t.TrackGain ??= existing.TrackGain;
                    t.AlbumGain ??= existing.AlbumGain;
                    t.Peak ??= existing.Peak;
                    t.Quality ??= existing.Quality;
                    t.QualityCutoffHz ??= existing.QualityCutoffHz;
                }
                _byId[t.Id] = t;
            }
        }
        Changed?.Invoke();
    }

    public void Remove(IReadOnlyCollection<long> ids)
    {
        lock (_gate)
            foreach (var id in ids) _byId.Remove(id);
        Changed?.Invoke();
    }

    public Track? Get(long id)
    {
        lock (_gate) return _byId.GetValueOrDefault(id);
    }

    public List<Track> GetMany(IEnumerable<long> ids)
    {
        lock (_gate)
        {
            var list = new List<Track>();
            foreach (var id in ids)
                if (_byId.TryGetValue(id, out var t)) list.Add(t);
            return list;
        }
    }

    public List<Track> Snapshot()
    {
        lock (_gate) return [.. _byId.Values];
    }

    /// <summary>Gruppi (artisti, album, generi…) con il numero di brani, in ordine alfabetico.</summary>
    public List<LibraryGroup> GetGroups(LibraryGrouping grouping, IEnumerable<Track>? source = null)
    {
        var tracks = source ?? Snapshot();
        return tracks
            .GroupBy(t => KeyOf(t, grouping), StringComparer.OrdinalIgnoreCase)
            .Select(g => new LibraryGroup(g.Key, DisplayName(g.Key, grouping), g.Count()))
            .OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public static string KeyOf(Track t, LibraryGrouping grouping) => grouping switch
    {
        LibraryGrouping.Artist => t.Artist,
        LibraryGrouping.AlbumArtist => t.DisplayAlbumArtist,
        LibraryGrouping.Album => t.DisplayAlbumArtist + " — " + t.Album,
        LibraryGrouping.Genre => t.Genre,
        LibraryGrouping.Year => t.Year > 0 ? t.Year.ToString() : "",
        LibraryGrouping.Folder => FolderOf(t.Path),
        _ => "",
    };

    private static string DisplayName(string key, LibraryGrouping grouping) =>
        string.IsNullOrEmpty(key) || key == " — " ? "(sconosciuto)" : grouping == LibraryGrouping.Folder ? key.TrimStart('@', '/') : key;

    private static string FolderOf(string path)
    {
        var i = path.LastIndexOfAny(['/', '\\']);
        return i > 0 ? path[..i] : "";
    }

    /// <summary>Filtra per testo (indice full-text) e per gruppo, poi ordina in modo naturale per album.</summary>
    public List<Track> Query(string? searchText, LibraryGrouping? grouping = null, string? groupKey = null)
    {
        IEnumerable<Track> tracks;
        if (!string.IsNullOrWhiteSpace(searchText))
        {
            var ids = _database.Search(searchText);
            tracks = GetMany(ids);
        }
        else
        {
            tracks = Snapshot();
        }

        if (grouping is { } g && groupKey is not null)
            tracks = tracks.Where(t => string.Equals(KeyOf(t, g), groupKey, StringComparison.OrdinalIgnoreCase));

        return tracks
            .OrderBy(t => t.DisplayAlbumArtist, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(t => t.Year)
            .ThenBy(t => t.Album, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(t => t.DiscNumber)
            .ThenBy(t => t.TrackNumber)
            .ThenBy(t => t.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Voto in mezze stelle, da 0 (nessun voto) a 10 (cinque stelle).</summary>
    public void SetRating(Track track, int rating)
    {
        track.Rating = Math.Clamp(rating, 0, 10);
        _database.SetRating(track.Id, track.Rating);
    }

    /// <summary>Segna che il brano non si è potuto riprodurre (o, con null, che ora funziona).</summary>
    public void SetPlayError(Track track, string? reason)
    {
        if (track.PlayError == reason) return;
        track.PlayError = reason;
        _database.SetPlayError(track.Id, reason);
        PlayErrorsChanged?.Invoke();
    }

    /// <summary>Un brano è stato segnato come non riproducibile, o è tornato a funzionare.</summary>
    public event Action? PlayErrorsChanged;

    public void RecordPlay(Track track)
    {
        SetPlayError(track, null);
        var now = DateTime.UtcNow;
        track.PlayCount++;
        track.LastPlayedTicks = now.Ticks;
        _database.RecordPlay(track.Id, now);
    }
}
