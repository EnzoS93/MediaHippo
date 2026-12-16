using System.Diagnostics;
using System.Threading.Channels;
using MediaHippo.Core.Portable;

namespace MediaHippo.Core.Library;

public sealed record ScanProgress(
    int FilesFound,
    int FilesToRead,
    int FilesRead,
    int Removed,
    string? CurrentFolder,
    bool Completed,
    TimeSpan Elapsed);

public sealed record ScanResult(int Added, int Updated, int Removed, int Unchanged, TimeSpan Elapsed);

/// <summary>
/// Scansione della libreria pensata per la SD:
/// 1. elenca le cartelle in ordine, usando solo dimensione e data dei file (nessuna apertura);
/// 2. confronta con il database e legge i tag solo dei file nuovi o modificati;
/// 3. legge i tag con pochi thread, nell'ordine delle cartelle, così la scheda lavora quasi in sequenza;
/// 4. salva a blocchi in transazioni, così la libreria si riempie mentre la scansione prosegue.
/// </summary>
public sealed class LibraryScanner
{
    public static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".flac", ".m4a", ".aac", ".mp4", ".ogg", ".oga", ".opus", ".wav", ".wv",
        ".ape", ".wma", ".aif", ".aiff", ".mpc", ".dsf", ".alac",
    };

    private const int BatchSize = 500;

    private readonly LibraryDatabase _database;
    private readonly PortablePaths _paths;
    private readonly ITagReader _tagReader;

    public LibraryScanner(LibraryDatabase database, PortablePaths paths, ITagReader tagReader)
    {
        _database = database;
        _paths = paths;
        _tagReader = tagReader;
    }

    /// <summary>Chiamato a ogni blocco salvato, con i brani appena aggiunti o aggiornati.</summary>
    public event Action<IReadOnlyList<Track>>? BatchSaved;

    /// <summary>Chiamato quando dei brani sono stati rimossi perché i file non esistono più.</summary>
    public event Action<IReadOnlyCollection<long>>? TracksRemoved;

    /// <summary>Scansione completa delle cartelle della libreria (in forma portatile).</summary>
    /// <param name="forceReread">
    /// Rilegge i tag di tutti i file, anche di quelli che non risultano cambiati
    /// (stessa dimensione e data): serve quando i tag sono stati modificati senza cambiare la data.
    /// </param>
    public Task<ScanResult> ScanAsync(
        IReadOnlyList<string> storedFolders,
        int readThreads,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default,
        bool forceReread = false)
    {
        var roots = storedFolders.Select(_paths.ToAbsolute).ToList();
        return ScanCoreAsync(roots, missingScopeIsRemoved: false, readThreads, progress, cancellationToken, forceReread);
    }

    /// <summary>
    /// Scansione limitata ad alcune cartelle (percorsi assoluti), usata dal monitor delle cartelle.
    /// Una cartella che non esiste più ma il cui genitore esiste viene svuotata dalla libreria;
    /// se manca anche il genitore (SD tolta) non si tocca nulla.
    /// </summary>
    public Task<ScanResult> ScanScopesAsync(
        IReadOnlyList<string> absoluteFolders,
        int readThreads,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
        => ScanCoreAsync(absoluteFolders, missingScopeIsRemoved: true, readThreads, progress, cancellationToken);

    private async Task<ScanResult> ScanCoreAsync(
        IReadOnlyList<string> absoluteFolders,
        bool missingScopeIsRemoved,
        int readThreads,
        IProgress<ScanProgress>? progress,
        CancellationToken cancellationToken,
        bool forceReread = false)
    {
        var scopes = absoluteFolders.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var clock = Stopwatch.StartNew();
        var index = _database.LoadFileIndex();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var work = Channel.CreateBounded<(string Absolute, string Stored, long Size, long Modified, bool IsNew)>(
            new BoundedChannelOptions(4096) { SingleWriter = true, FullMode = BoundedChannelFullMode.Wait });

        int found = 0, toRead = 0, read = 0, added = 0, updated = 0;
        string? currentFolder = null;

        void Report(bool completed, int removed = 0) => progress?.Report(new ScanProgress(
            found, toRead, Volatile.Read(ref read), removed, currentFolder, completed, clock.Elapsed));

        // Produttore: elenca i file e mette in coda solo quelli da leggere.
        var producer = Task.Run(async () =>
        {
            try
            {
                foreach (var root in scopes)
                {
                    if (!Directory.Exists(root)) continue;
                    foreach (var folder in EnumerateFoldersInOrder(root, cancellationToken))
                    {
                        currentFolder = folder;
                        foreach (var file in EnumerateAudioFiles(folder))
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            found++;
                            var storedPath = _paths.ToStored(file.FullName);
                            seen.Add(storedPath);
                            var size = file.Length;
                            var modified = file.LastWriteTimeUtc.Ticks;
                            var known = index.TryGetValue(storedPath, out var existing);
                            if (!forceReread && known && existing.Size == size && existing.Modified == modified) continue;
                            toRead++;
                            await work.Writer.WriteAsync((file.FullName, storedPath, size, modified, !known), cancellationToken);
                        }
                        if (found % 200 == 0) Report(false);
                    }
                }
            }
            finally
            {
                work.Writer.Complete();
            }
        }, cancellationToken);

        // Consumatori: leggono i tag con parallelismo limitato.
        var results = Channel.CreateUnbounded<(Track Track, bool IsNew)>();
        var readers = Enumerable.Range(0, Math.Clamp(readThreads, 1, 16)).Select(_ => Task.Run(async () =>
        {
            await foreach (var item in work.Reader.ReadAllAsync(cancellationToken))
            {
                var track = _tagReader.Read(item.Absolute);
                track.Path = item.Stored;
                track.FileSize = item.Size;
                track.ModifiedTicks = item.Modified;
                track.AddedTicks = DateTime.UtcNow.Ticks;
                Interlocked.Increment(ref read);
                await results.Writer.WriteAsync((track, item.IsNew), cancellationToken);
            }
        }, cancellationToken)).ToArray();

        var readersDone = Task.WhenAll(readers).ContinueWith(t => results.Writer.Complete(t.Exception), TaskScheduler.Default);

        // Scrittore unico: salva a blocchi.
        var batch = new List<Track>(BatchSize);
        await foreach (var (track, isNew) in results.Reader.ReadAllAsync(cancellationToken))
        {
            batch.Add(track);
            if (isNew) added++; else updated++;
            if (batch.Count >= BatchSize)
            {
                Flush(batch);
                Report(false);
            }
        }
        Flush(batch);

        await producer;
        await readersDone;

        // File spariti dal disco: vengono tolti dalla libreria solo se la loro cartella radice è raggiungibile,
        // così una SD non inserita non svuota la libreria.
        var reachableRoots = scopes
            .Where(f => Directory.Exists(f) || (missingScopeIsRemoved && ParentExists(f)))
            .Select(f => NormalizeStoredFolder(_paths.ToStored(f)))
            .ToList();
        var removedIds = index
            .Where(kv => !seen.Contains(kv.Key) && reachableRoots.Any(root => kv.Key.StartsWith(root, StringComparison.OrdinalIgnoreCase)))
            .Select(kv => kv.Value.Id)
            .ToList();
        if (removedIds.Count > 0)
        {
            _database.DeleteTracks(removedIds);
            TracksRemoved?.Invoke(removedIds);
        }

        if (added + updated + removedIds.Count > 1000) _database.Optimize();

        Report(true, removedIds.Count);
        return new ScanResult(added, updated, removedIds.Count, found - added - updated, clock.Elapsed);

        void Flush(List<Track> items)
        {
            if (items.Count == 0) return;
            var copy = items.ToArray();
            _database.UpsertTracks(copy);
            items.Clear();
            BatchSaved?.Invoke(copy);
        }
    }

    private static bool ParentExists(string folder)
    {
        var parent = Path.GetDirectoryName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return parent is not null && Directory.Exists(parent);
    }

    private string NormalizeStoredFolder(string stored)
    {
        var normalized = _paths.ToStored(_paths.ToAbsolute(stored));
        var separator = normalized.StartsWith(PortablePaths.SameDrivePrefix, StringComparison.Ordinal) ? '/' : Path.DirectorySeparatorChar;
        return normalized.EndsWith(separator) ? normalized : normalized + separator;
    }

    /// <summary>Cartelle in ordine alfabetico, in profondità: l'ordine in cui di solito sono scritte su disco.</summary>
    internal static IEnumerable<string> EnumerateFoldersInOrder(string root, CancellationToken cancellationToken)
    {
        var stack = new Stack<string>();
        stack.Push(root);
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System | FileAttributes.Hidden };
        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var folder = stack.Pop();
            yield return folder;
            string[] children;
            try { children = Directory.GetDirectories(folder, "*", options); }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }
            Array.Sort(children, StringComparer.OrdinalIgnoreCase);
            for (var i = children.Length - 1; i >= 0; i--) stack.Push(children[i]);
        }
    }

    private static IEnumerable<FileInfo> EnumerateAudioFiles(string folder)
    {
        FileInfo[] files;
        try
        {
            files = new DirectoryInfo(folder).GetFiles("*", new EnumerationOptions { IgnoreInaccessible = true });
        }
        catch (IOException) { yield break; }
        catch (UnauthorizedAccessException) { yield break; }
        Array.Sort(files, (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        foreach (var file in files)
            if (SupportedExtensions.Contains(file.Extension)) yield return file;
    }
}
