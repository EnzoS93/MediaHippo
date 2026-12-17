using MediaHippo.Core.Audio;
using MediaHippo.Core.Portable;

namespace MediaHippo.Core.Library;

/// <summary>Esito dell'analisi di un file senza perdita.</summary>
public enum AudioQuality
{
    /// <summary>Nessun segno di falso.</summary>
    Good = 0,
    /// <summary>Spettro tagliato come un MP3 o AAC: il file viene da una fonte con perdita.</summary>
    FromLossy = 1,
    /// <summary>Alta risoluzione solo di nome: è un CD (44,1/48 kHz) ricampionato.</summary>
    Upsampled = 2,
    /// <summary>Dichiarato a 24 bit ma con gli 8 bit bassi sempre a zero: è un 16 bit.</summary>
    Fake24Bit = 3,
}

/// <summary>I problemi che il pannello Salute raccoglie.</summary>
public enum HealthIssue
{
    Unplayable,
    MissingFile,
    Damaged,
    FakeLossless,
    NoCover,
    MissingTags,
    NoYearOrGenre,
    NotAnalyzed,
    NotFoundFromMediaMonkey,
}

/// <summary>
/// Controlla la libreria: file che mancano, che non si riproducono o sembrano danneggiati, copertine e tag
/// mancanti, falsi senza perdita. I controlli sono veloci (una lettura della cartella per ogni cartella);
/// i falsi lossless vengono dall'analisi audio salvata nella libreria.
/// </summary>
public static class LibraryHealth
{
    /// <summary>Le immagini di cartella che valgono come copertina (le stesse che mostra il lettore).</summary>
    public static readonly string[] FolderImages = ["cover.jpg", "folder.jpg", "front.jpg", "cover.png", "folder.png", "albumart.jpg"];

    public static string Title(HealthIssue issue) => issue switch
    {
        HealthIssue.Unplayable => "Non riproducibili",
        HealthIssue.MissingFile => "File mancanti",
        HealthIssue.Damaged => "Forse danneggiati",
        HealthIssue.FakeLossless => "Falsi lossless",
        HealthIssue.NoCover => "Senza copertina",
        HealthIssue.MissingTags => "Tag mancanti",
        HealthIssue.NoYearOrGenre => "Senza anno o genere",
        HealthIssue.NotAnalyzed => "Lossless da analizzare",
        HealthIssue.NotFoundFromMediaMonkey => "Non trovati da MediaMonkey",
        _ => issue.ToString(),
    };

    /// <param name="mediaMonkeyMissing">Brani dell'ultima importazione da MediaMonkey che non avevano un file.</param>
    public static Dictionary<HealthIssue, List<Track>> Check(IReadOnlyCollection<Track> tracks, PortablePaths paths,
        IReadOnlyList<Track>? mediaMonkeyMissing = null)
    {
        var result = Enum.GetValues<HealthIssue>().ToDictionary(i => i, _ => new List<Track>());
        if (mediaMonkeyMissing is { Count: > 0 })
            result[HealthIssue.NotFoundFromMediaMonkey] = MediaMonkeyImporter.StillMissing(mediaMonkeyMissing, tracks, paths.ToAbsolute)
                .OrderByDescending(t => t.Rating).ThenByDescending(t => t.PlayCount).ToList();
        foreach (var folder in tracks.GroupBy(t => Path.GetDirectoryName(paths.ToAbsolute(t.Path)) ?? "", StringComparer.OrdinalIgnoreCase))
        {
            var files = ListFiles(folder.Key);
            var folderCover = files is not null && FolderImages.Any(files.Contains);
            foreach (var t in folder)
            {
                var exists = files is not null && files.Contains(Path.GetFileName(paths.ToAbsolute(t.Path)));
                if (t.PlayError is not null) result[HealthIssue.Unplayable].Add(t);
                if (!exists)
                {
                    result[HealthIssue.MissingFile].Add(t);
                    continue;
                }
                if (t.DurationMs <= 0 || t.SampleRate <= 0) result[HealthIssue.Damaged].Add(t);
                if (t.Quality is AudioQuality.FromLossy or AudioQuality.Upsampled or AudioQuality.Fake24Bit)
                    result[HealthIssue.FakeLossless].Add(t);
                if (t.IsLossless && t.Quality is null) result[HealthIssue.NotAnalyzed].Add(t);
                if (!t.HasEmbeddedCover && !folderCover) result[HealthIssue.NoCover].Add(t);
                if (MissingTags(t).Count > 0) result[HealthIssue.MissingTags].Add(t);
                if (t.Year <= 0 || string.IsNullOrWhiteSpace(t.Genre)) result[HealthIssue.NoYearOrGenre].Add(t);
            }
        }
        return result;
    }

    /// <summary>I tag essenziali che mancano: titolo, artista, album e numero di traccia.</summary>
    public static List<string> MissingTags(Track t)
    {
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(t.Title)) missing.Add("titolo");
        if (string.IsNullOrWhiteSpace(t.Artist)) missing.Add("artista");
        if (string.IsNullOrWhiteSpace(t.Album)) missing.Add("album");
        if (t.TrackNumber <= 0) missing.Add("traccia");
        return missing;
    }

    /// <summary>Spiegazione breve del problema di un brano, per la colonna Note.</summary>
    public static string Describe(Track t, HealthIssue issue) => issue switch
    {
        HealthIssue.Unplayable => t.PlayError ?? "",
        HealthIssue.MissingFile => "Il file non è più nella cartella",
        HealthIssue.Damaged => "Durata o formato non leggibili",
        HealthIssue.FakeLossless => t.Quality switch
        {
            AudioQuality.FromLossy => $"Spettro tagliato a {t.QualityCutoffHz / 1000.0:0.#} kHz: viene da un MP3 o AAC",
            AudioQuality.Upsampled => $"Spettro tagliato a {t.QualityCutoffHz / 1000.0:0.#} kHz: è un CD ricampionato",
            AudioQuality.Fake24Bit => "Dichiarato a 24 bit, ma è a 16 bit",
            _ => "",
        },
        HealthIssue.NoCover => "Nessuna copertina nel file né nella cartella",
        HealthIssue.NotAnalyzed => "Non ancora controllato: usa Analizza i file lossless",
        HealthIssue.NotFoundFromMediaMonkey => (t.Rating > 0 ? $"Voto {t.Rating / 2.0:0.#} stelle, " : "")
            + (t.PlayCount == 1 ? "1 ascolto" : $"{t.PlayCount:N0} ascolti") + " in MediaMonkey; nessun file corrispondente",
        HealthIssue.MissingTags => "Manca " + string.Join(", ", MissingTags(t)),
        HealthIssue.NoYearOrGenre => t.Year <= 0 && string.IsNullOrWhiteSpace(t.Genre) ? "Mancano anno e genere"
            : t.Year <= 0 ? "Manca l'anno" : "Manca il genere",
        _ => "",
    };

    private static HashSet<string>? ListFiles(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return null;
            return Directory.EnumerateFiles(folder).Select(Path.GetFileName).OfType<string>()
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return null;
        }
    }
}

/// <summary>Esito di un'analisi della qualità.</summary>
public sealed record QualityAnalysisResult(int Analyzed, int Suspicious, int Failed, bool Cancelled);

/// <summary>Analizza i file senza perdita alla ricerca di falsi e salva l'esito nella libreria.</summary>
public sealed class QualityAnalyzer(IAudioEngine engine, LibraryDatabase database, PortablePaths paths)
{
    public int Parallelism { get; init; } = 2;

    public Task<QualityAnalysisResult> AnalyzeAsync(IReadOnlyList<Track> tracks,
        IProgress<(int Done, int Total)>? progress = null, CancellationToken cancellation = default) =>
        Task.Run(() => Analyze(tracks, progress, cancellation), cancellation);

    private QualityAnalysisResult Analyze(IReadOnlyList<Track> tracks, IProgress<(int Done, int Total)>? progress,
        CancellationToken cancellation)
    {
        var ordered = tracks.Where(t => t.IsLossless).Distinct().OrderBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToList();
        var pending = new List<Track>();
        int done = 0, analyzed = 0, suspicious = 0, failed = 0;
        var gate = new Lock();
        try
        {
            Parallel.ForEach(ordered,
                new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Parallelism), CancellationToken = cancellation },
                track =>
                {
                    var probe = engine.ProbeQuality(paths.ToAbsolute(track.Path), cancellation);
                    lock (gate)
                    {
                        if (probe is null) failed++;
                        else
                        {
                            // Troppo corto o silenzioso: lo si segna buono per non riprovarci ogni volta.
                            var (quality, cutoff) = probe.Result() ?? (AudioQuality.Good, null);
                            track.Quality = quality;
                            track.QualityCutoffHz = cutoff;
                            if (quality != AudioQuality.Good) suspicious++;
                            analyzed++;
                            pending.Add(track);
                            if (pending.Count >= 50) { database.SaveQuality(pending); pending.Clear(); }
                        }
                        done++;
                    }
                    progress?.Report((done, ordered.Count));
                });
        }
        catch (OperationCanceledException)
        {
        }
        database.SaveQuality(pending);
        return new QualityAnalysisResult(analyzed, suspicious, failed, cancellation.IsCancellationRequested);
    }
}
