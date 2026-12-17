namespace MediaHippo.Core.Library;

/// <summary>
/// Risolve le regole "è nella playlist …": restituisce gli id dei brani di una playlist dato il nome,
/// calcolando anche le playlist automatiche (che possono a loro volta usare altre playlist).
/// Va creata per una sola valutazione: tiene in memoria i risultati.
/// </summary>
public sealed class PlaylistMembership
{
    private readonly LibraryDatabase _database;
    private readonly IReadOnlyList<Track> _tracks;
    private readonly DateTime? _nowUtc;
    private readonly Dictionary<string, (long Id, SmartPlaylist? Smart)> _byName;
    private readonly Dictionary<string, IReadOnlySet<long>> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _inProgress = new(StringComparer.OrdinalIgnoreCase);

    public PlaylistMembership(LibraryDatabase database, IReadOnlyList<Track> tracks, DateTime? nowUtc = null)
    {
        _database = database;
        _tracks = tracks;
        _nowUtc = nowUtc;
        _byName = new Dictionary<string, (long, SmartPlaylist?)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, name, rules) in database.LoadAllPlaylists())
            _byName.TryAdd(name, (id, SmartPlaylist.FromJson(rules)));
    }

    public IReadOnlySet<long>? Lookup(string name)
    {
        if (_cache.TryGetValue(name, out var cached)) return cached;
        if (!_byName.TryGetValue(name, out var playlist)) return null;
        // Una playlist che rimanda a sé stessa (anche indirettamente) viene trattata come vuota.
        if (!_inProgress.Add(name)) return new HashSet<long>();
        try
        {
            IReadOnlySet<long> ids = playlist.Smart is { } smart
                ? smart.Evaluate(_tracks, _nowUtc, Lookup).Select(t => t.Id).ToHashSet()
                : _database.LoadPlaylistTrackIds(playlist.Id).ToHashSet();
            _cache[name] = ids;
            return ids;
        }
        finally
        {
            _inProgress.Remove(name);
        }
    }

    /// <summary>Valuta una playlist automatica con il supporto delle regole sulle playlist.</summary>
    public List<Track> Evaluate(SmartPlaylist smart) => smart.Evaluate(_tracks, _nowUtc, Lookup);
}
