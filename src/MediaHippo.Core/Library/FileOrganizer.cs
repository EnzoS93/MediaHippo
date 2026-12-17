using System.Text;
using MediaHippo.Core.Portable;

namespace MediaHippo.Core.Library;

/// <summary>Uno spostamento previsto: da dove a dove (percorsi assoluti).</summary>
public sealed record FileMove(Track Track, string From, string To)
{
    public bool Changes => !string.Equals(From, To, StringComparison.Ordinal);
}

/// <summary>Esito dell'organizzazione.</summary>
public sealed record OrganizeResult(int Moved, int Unchanged, IReadOnlyList<string> Errors, string? LogPath);

/// <summary>
/// Rinomina e sposta i file in base ai tag, con uno schema come
/// "&lt;Artista album&gt;\&lt;Album&gt;\&lt;Traccia&gt; - &lt;Titolo&gt;". Aggiorna la libreria senza perdere
/// voti, ascolti e playlist, e scrive un registro per poter rimettere tutto com'era.
/// </summary>
public sealed class FileOrganizer(LibraryDatabase database, PortablePaths paths)
{
    // Cartelle musicali e destinazioni: non vengono mai tolte, anche se restano vuote.
    private readonly HashSet<string> _protected = new(StringComparer.OrdinalIgnoreCase);

    public const string DefaultPattern = @"<Artista album>\<Album>\<Traccia> - <Titolo>";

    /// <summary>Destinazione speciale: il file resta nella sua cartella e cambia solo nome (ultima parte dello schema).</summary>
    public const string KeepFolder = ".";

    /// <summary>Segnaposto disponibili, con la descrizione mostrata nella finestra.</summary>
    public static readonly IReadOnlyList<(string Token, string Description)> Tokens =
    [
        ("<Artista album>", "artista dell'album, o del brano se manca"),
        ("<Artista>", "artista del brano"),
        ("<Album>", "titolo dell'album"),
        ("<Titolo>", "titolo del brano"),
        ("<Traccia>", "numero di traccia a due cifre"),
        ("<Disco>", "numero del disco"),
        ("<Anno>", "anno"),
        ("<Genere>", "genere"),
        ("<Iniziale>", "prima lettera dell'artista dell'album"),
    ];

    /// <summary>File che seguono i brani quando una cartella si svuota (copertine, libretti, cue).</summary>
    private static readonly HashSet<string> Companions = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".txt", ".nfo", ".pdf", ".cue", ".log", ".m3u", ".m3u8" };

    /// <summary>
    /// Calcola dove andrebbe ogni brano. <paramref name="destinationRoot"/> null = resta nella sua cartella
    /// della libreria (la radice in <paramref name="libraryRoots"/> che lo contiene).
    /// </summary>
    public List<FileMove> Plan(IEnumerable<Track> tracks, string pattern, IReadOnlyList<string> libraryRoots, string? destinationRoot)
    {
        var roots = libraryRoots.Select(r => Path.TrimEndingDirectorySeparator(Path.GetFullPath(r))).ToList();
        _protected.UnionWith(roots);
        if (destinationRoot is not null && destinationRoot != KeepFolder)
            _protected.Add(Path.TrimEndingDirectorySeparator(Path.GetFullPath(destinationRoot)));
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var wanted = new List<(Track Track, string From, string To)>();
        foreach (var track in tracks.Distinct())
        {
            var from = paths.ToAbsolute(track.Path);
            var keep = destinationRoot == KeepFolder;
            var root = keep ? Path.GetDirectoryName(from)! : destinationRoot ?? roots
                .Where(r => from.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(r => r.Length).FirstOrDefault() ?? Path.GetDirectoryName(from)!;
            var rendered = Render(pattern, track);
            if (keep) rendered = Path.GetFileName(rendered);
            var relative = rendered + Path.GetExtension(from).ToLowerInvariant();
            wanted.Add((track, from, Path.GetFullPath(Path.Combine(root, relative))));
        }

        // Se due brani vogliono lo stesso nome, lo prende chi è già al suo posto o nella cartella giusta
        // (l'originale, non una copia sparsa altrove); gli altri ricevono " (2)", " (3)"…
        var moves = new List<FileMove>();
        foreach (var (track, from, target) in wanted
                     .OrderBy(w => string.Equals(w.From, w.To, StringComparison.OrdinalIgnoreCase) ? 0
                         : string.Equals(Path.GetDirectoryName(w.From), Path.GetDirectoryName(w.To), StringComparison.OrdinalIgnoreCase) ? 1 : 2)
                     .ThenBy(w => w.From, StringComparer.OrdinalIgnoreCase))
        {
            var to = target;
            if (!string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
            {
                var stem = Path.Combine(Path.GetDirectoryName(to)!, Path.GetFileNameWithoutExtension(to));
                var ext = Path.GetExtension(to);
                for (var n = 2; taken.Contains(to) || (File.Exists(to) && !SameFile(from, to)); n++)
                    to = $"{stem} ({n}){ext}";
            }
            taken.Add(to);
            moves.Add(new FileMove(track, from, to));
        }
        return moves;
    }

    /// <summary>Applica lo schema ai tag di un brano: percorso relativo senza estensione.</summary>
    public static string Render(string pattern, Track t)
    {
        var albumArtist = t.DisplayAlbumArtist;
        var parts = pattern.Replace('/', '\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var rendered = parts.Select(part =>
        {
            var s = part
                .Replace("<Artista album>", Clean(albumArtist, "Artista sconosciuto"), StringComparison.OrdinalIgnoreCase)
                .Replace("<Artista>", Clean(t.Artist, "Artista sconosciuto"), StringComparison.OrdinalIgnoreCase)
                .Replace("<Album>", Clean(t.Album, "Album sconosciuto"), StringComparison.OrdinalIgnoreCase)
                .Replace("<Titolo>", Clean(t.Title, Path.GetFileNameWithoutExtension(t.Path)), StringComparison.OrdinalIgnoreCase)
                .Replace("<Traccia>", t.TrackNumber > 0 ? t.TrackNumber.ToString("00") : "00", StringComparison.OrdinalIgnoreCase)
                .Replace("<Disco>", t.DiscNumber > 0 ? t.DiscNumber.ToString() : "1", StringComparison.OrdinalIgnoreCase)
                .Replace("<Anno>", t.Year > 0 ? t.Year.ToString() : "", StringComparison.OrdinalIgnoreCase)
                .Replace("<Genere>", Clean(t.Genre, "Genere sconosciuto"), StringComparison.OrdinalIgnoreCase)
                .Replace("<Iniziale>", Initial(albumArtist), StringComparison.OrdinalIgnoreCase);
            return Clean(s, "_");
        });
        return string.Join(Path.DirectorySeparatorChar, rendered);
    }

    private static string Initial(string artist)
    {
        var c = artist.TrimStart().FirstOrDefault();
        return char.IsLetter(c) ? char.ToUpperInvariant(c).ToString() : "#";
    }

    /// <summary>Toglie i caratteri non ammessi da Windows, gli spazi e i punti finali (vietati nelle cartelle).</summary>
    private static string Clean(string value, string fallback)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var c in value)
            sb.Append(c switch
            {
                '<' or '>' or '"' or '|' or '?' or '*' => '_',
                ':' => '-',
                '/' or '\\' => '-',
                _ when c < 32 => ' ',
                _ => c,
            });
        var s = sb.ToString().Trim().TrimEnd('.').Trim();
        if (s.Length > 120) s = s[..120].Trim();
        return s.Length == 0 ? fallback : s;
    }

    private static bool SameFile(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Sposta i file. Un errore su un file non ferma gli altri. Le cartelle rimaste vuote (o con sole
    /// copertine e libretti, che seguono i brani) vengono tolte.
    /// </summary>
    public OrganizeResult Execute(IReadOnlyList<FileMove> moves, IProgress<(int Done, int Total)>? progress = null,
        CancellationToken cancellation = default)
    {
        var errors = new List<string>();
        var log = new StringBuilder();
        var moved = 0;
        var unchanged = 0;
        var sourceDirs = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var done = 0;
        foreach (var move in moves)
        {
            if (cancellation.IsCancellationRequested) break;
            progress?.Report((++done, moves.Count));
            if (!move.Changes) { unchanged++; continue; }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(move.To)!);
                if (string.Equals(move.From, move.To, StringComparison.OrdinalIgnoreCase))
                {
                    // Cambia solo maiuscole/minuscole: su Windows serve un passaggio intermedio.
                    var temp = move.To + ".mhtmp";
                    File.Move(move.From, temp);
                    File.Move(temp, move.To);
                }
                else
                {
                    File.Move(move.From, move.To);
                }
                var stored = paths.ToStored(move.To);
                database.UpdatePath(move.Track.Id, stored);
                move.Track.Path = stored;
                log.Append(move.From).Append('\t').Append(move.To).AppendLine();
                moved++;
                var dir = Path.GetDirectoryName(move.From)!;
                if (!sourceDirs.TryGetValue(dir, out var targets)) sourceDirs[dir] = targets = new(StringComparer.OrdinalIgnoreCase);
                targets.Add(Path.GetDirectoryName(move.To)!);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors.Add($"{Path.GetFileName(move.From)}: {ex.Message}");
            }
        }

        foreach (var (dir, targets) in sourceDirs)
            TidyFolder(dir, targets.Count == 1 ? targets.First() : null, log, errors, _protected);

        string? logPath = null;
        if (moved > 0)
        {
            paths.EnsureDataDirectory();
            logPath = Path.Combine(paths.DataDirectory, $"organizza-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            File.WriteAllText(logPath, "# Da\tA\n" + log);
        }
        return new OrganizeResult(moved, unchanged, errors, logPath);
    }

    /// <summary>Se nella cartella restano solo file "di contorno", li porta dove sono andati i brani e la toglie.</summary>
    private static void TidyFolder(string dir, string? target, StringBuilder log, List<string> errors, HashSet<string> keep)
    {
        try
        {
            while (Directory.Exists(dir) && !keep.Contains(Path.TrimEndingDirectorySeparator(dir))
                   && Path.GetPathRoot(dir) != dir && !Directory.EnumerateDirectories(dir).Any())
            {
                var files = Directory.GetFiles(dir);
                if (files.Any(f => !Companions.Contains(Path.GetExtension(f)))) return;
                if (files.Length > 0)
                {
                    if (target is null || string.Equals(target, dir, StringComparison.OrdinalIgnoreCase)) return;
                    foreach (var f in files)
                    {
                        var to = Path.Combine(target, Path.GetFileName(f));
                        if (File.Exists(to)) continue;
                        File.Move(f, to);
                        log.Append(f).Append('\t').Append(to).AppendLine();
                    }
                    if (Directory.GetFiles(dir).Length > 0) return;
                }
                Directory.Delete(dir);
                dir = Path.GetDirectoryName(dir)!;
                target = null; // le cartelle sopra si tolgono solo se completamente vuote
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            errors.Add($"{dir}: {ex.Message}");
        }
    }
}
