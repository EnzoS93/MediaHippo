namespace MediaHippo.Core.Library;

/// <summary>
/// Tiene d'occhio le cartelle della libreria mentre l'app è aperta.
/// Raccoglie le modifiche per qualche secondo (una copia di un album genera centinaia di eventi)
/// e poi segnala le cartelle da riscansionare. Se una cartella radice non è raggiungibile
/// (SD tolta) la ricontrolla periodicamente e, quando ricompare, ne chiede una scansione.
/// </summary>
public sealed class FolderWatcher : IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<string, FileSystemWatcher?> _roots = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly Timer _debounce;
    private readonly Timer _availability;
    private readonly TimeSpan _quietTime;
    private bool _disposed;

    public FolderWatcher(TimeSpan? quietTime = null, TimeSpan? availabilityCheck = null)
    {
        _quietTime = quietTime ?? TimeSpan.FromSeconds(3);
        _debounce = new Timer(_ => Flush());
        var check = availabilityCheck ?? TimeSpan.FromSeconds(10);
        _availability = new Timer(_ => CheckAvailability(), null, check, check);
    }

    /// <summary>Cartelle (percorsi assoluti) da riscansionare. Viene chiamato su un thread in background.</summary>
    public event Action<IReadOnlyList<string>>? FoldersChanged;

    /// <summary>Sostituisce le cartelle osservate.</summary>
    public void SetRoots(IEnumerable<string> absoluteRoots)
    {
        lock (_gate)
        {
            foreach (var watcher in _roots.Values) watcher?.Dispose();
            _roots.Clear();
            _pending.Clear();
            foreach (var root in absoluteRoots.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase))
                _roots[root] = TryWatch(root);
        }
    }

    public IReadOnlyList<string> WatchedRoots
    {
        get { lock (_gate) return _roots.Where(r => r.Value is not null).Select(r => r.Key).ToList(); }
    }

    private FileSystemWatcher? TryWatch(string root)
    {
        if (!Directory.Exists(root)) return null;
        try
        {
            var watcher = new FileSystemWatcher(root)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                InternalBufferSize = 64 * 1024,
            };
            watcher.Created += (_, e) => OnPath(root, e.FullPath);
            watcher.Changed += (_, e) => OnPath(root, e.FullPath);
            watcher.Deleted += (_, e) => OnPath(root, e.FullPath);
            watcher.Renamed += (_, e) => { OnPath(root, e.OldFullPath); OnPath(root, e.FullPath); };
            // Buffer pieno o unità rimossa: si ricomincia e si riscansiona tutta la radice.
            watcher.Error += (_, _) => OnError(root);
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return null;
        }
    }

    private void OnPath(string root, string fullPath)
    {
        var scope = ScopeFor(root, fullPath);
        if (scope is null) return;
        lock (_gate)
        {
            if (_disposed) return;
            _pending.Add(scope);
            _debounce.Change(_quietTime, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>
    /// La cartella da riscansionare per un percorso cambiato: per un file audio la sua cartella,
    /// per una cartella sé stessa. Altri file (copertine, .tmp) vengono ignorati.
    /// </summary>
    internal static string? ScopeFor(string root, string fullPath)
    {
        var extension = Path.GetExtension(fullPath);
        if (LibraryScanner.SupportedExtensions.Contains(extension))
            return Path.GetDirectoryName(fullPath) ?? root;
        if (Directory.Exists(fullPath)) return fullPath;
        // Percorso sparito senza estensione audio: probabilmente una cartella cancellata o rinominata.
        return string.IsNullOrEmpty(extension) ? fullPath : null;
    }

    private void OnError(string root)
    {
        lock (_gate)
        {
            if (_disposed || !_roots.TryGetValue(root, out var watcher)) return;
            watcher?.Dispose();
            _roots[root] = null;
        }
        CheckAvailability();
    }

    private void CheckAvailability()
    {
        var reappeared = new List<string>();
        lock (_gate)
        {
            if (_disposed) return;
            foreach (var root in _roots.Keys.ToList())
            {
                if (_roots[root] is not null) continue;
                var watcher = TryWatch(root);
                if (watcher is null) continue;
                _roots[root] = watcher;
                reappeared.Add(root);
            }
        }
        if (reappeared.Count > 0) FoldersChanged?.Invoke(reappeared);
    }

    private void Flush()
    {
        List<string> scopes;
        lock (_gate)
        {
            if (_disposed || _pending.Count == 0) return;
            scopes = Collapse(_pending);
            _pending.Clear();
        }
        FoldersChanged?.Invoke(scopes);
    }

    /// <summary>Toglie le cartelle già comprese in un'altra della lista.</summary>
    public static List<string> Collapse(IEnumerable<string> folders)
    {
        var sorted = folders.Select(f => f.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(f => f.Length)
            .ToList();
        var result = new List<string>();
        foreach (var folder in sorted)
        {
            var covered = result.Any(r => folder.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
            if (!covered) result.Add(folder);
        }
        return result;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var watcher in _roots.Values) watcher?.Dispose();
            _roots.Clear();
        }
        _debounce.Dispose();
        _availability.Dispose();
    }
}
