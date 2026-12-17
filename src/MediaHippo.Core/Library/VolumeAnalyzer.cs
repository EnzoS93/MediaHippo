using MediaHippo.Core.Audio;
using MediaHippo.Core.Portable;

namespace MediaHippo.Core.Library;

/// <summary>Esito di un'analisi del volume.</summary>
public sealed record VolumeAnalysisResult(int Analyzed, int Failed, int AlbumsWithGain, bool Cancelled);

/// <summary>
/// Calcola ReplayGain (riferimento -18 LUFS) per i brani indicati e lo salva nella libreria.
/// Il guadagno dell'album si calcola solo quando tutti i brani di quell'album sono nell'elenco,
/// altrimenti si tiene quello che c'era.
/// </summary>
public sealed class VolumeAnalyzer(IAudioEngine engine, LibraryDatabase database, PortablePaths paths)
{
    /// <summary>Due file alla volta: sulla SD di più non rende, la lettura diventa il collo di bottiglia.</summary>
    public int Parallelism { get; init; } = 2;

    public static string AlbumKey(Track t) =>
        string.IsNullOrWhiteSpace(t.Album) ? "" : $"{t.DisplayAlbumArtist}\u001f{t.Album}".ToLowerInvariant();

    /// <param name="tracks">Brani da analizzare.</param>
    /// <param name="library">Tutta la libreria, per sapere se un album è completo.</param>
    public Task<VolumeAnalysisResult> AnalyzeAsync(IReadOnlyList<Track> tracks, IReadOnlyCollection<Track> library,
        IProgress<(int Done, int Total)>? progress = null, CancellationToken cancellation = default) =>
        Task.Run(() => Analyze(tracks, library, progress, cancellation), cancellation);

    private VolumeAnalysisResult Analyze(IReadOnlyList<Track> tracks, IReadOnlyCollection<Track> library,
        IProgress<(int Done, int Total)>? progress, CancellationToken cancellation)
    {
        var blocks = new Dictionary<Track, IReadOnlyList<double>>();
        var pending = new List<Track>();
        int done = 0, failed = 0;
        var gate = new Lock();

        // In ordine di cartella: lettura quasi sequenziale, adatta alla SD.
        var ordered = tracks.Distinct().OrderBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToList();
        try
        {
            Parallel.ForEach(ordered,
                new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Parallelism), CancellationToken = cancellation },
                track =>
                {
                    var meter = engine.Analyze(paths.ToAbsolute(track.Path), cancellation);
                    var loudness = meter?.IntegratedLoudness;
                    lock (gate)
                    {
                        if (meter is null || loudness is null) failed++;
                        else
                        {
                            track.TrackGain = Math.Round(LoudnessMeter.ReferenceLufs - loudness.Value, 2);
                            track.Peak = Math.Round(meter.Peak, 6);
                            blocks[track] = meter.Blocks;
                            pending.Add(track);
                            if (pending.Count >= 50) { database.SaveGains(pending); pending.Clear(); }
                        }
                        done++;
                    }
                    progress?.Report((done, ordered.Count));
                });
        }
        catch (OperationCanceledException)
        {
        }

        // Guadagno dell'album: tutti i blocchi dei suoi brani insieme, come un unico lungo brano.
        var albums = 0;
        var albumTracks = library.Where(t => AlbumKey(t) != "").ToLookup(AlbumKey);
        foreach (var group in blocks.Keys.Where(t => AlbumKey(t) != "").GroupBy(AlbumKey))
        {
            var all = albumTracks[group.Key].ToList();
            if (!all.All(blocks.ContainsKey)) continue;
            var loudness = LoudnessMeter.Integrated(all.SelectMany(t => blocks[t]));
            if (loudness is null) continue;
            var gain = Math.Round(LoudnessMeter.ReferenceLufs - loudness.Value, 2);
            foreach (var t in all) { t.AlbumGain = gain; if (!pending.Contains(t)) pending.Add(t); }
            albums++;
        }
        database.SaveGains(pending);
        return new VolumeAnalysisResult(blocks.Count, failed, albums, cancellation.IsCancellationRequested);
    }
}
