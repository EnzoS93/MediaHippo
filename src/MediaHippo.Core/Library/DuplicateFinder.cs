using System.Globalization;
using System.Text;

namespace MediaHippo.Core.Library;

/// <summary>Un gruppo di brani doppi; <see cref="Best"/> è la copia consigliata da tenere.</summary>
public sealed record DuplicateGroup(IReadOnlyList<Track> Tracks, Track Best)
{
    /// <summary>Le copie che si possono eliminare tenendo la migliore.</summary>
    public IEnumerable<Track> Worse => Tracks.Where(t => !ReferenceEquals(t, Best));
}

/// <summary>
/// Trova i brani doppi: stesso artista e stesso titolo (senza badare a maiuscole, accenti,
/// punteggiatura e diciture come "Remastered"), con durate che differiscono di pochi secondi.
/// </summary>
public static class DuplicateFinder
{
    /// <summary>Differenza massima di durata tra due copie dello stesso brano.</summary>
    public const int DurationToleranceMs = 3000;

    private static readonly string[] NoiseWords =
        ["remaster", "remastered", "remasterizzato", "album version", "single version", "radio edit", "explicit", "mono", "stereo"];

    public static List<DuplicateGroup> Find(IEnumerable<Track> tracks)
    {
        var groups = new List<DuplicateGroup>();
        var byKey = tracks
            .Where(t => !string.IsNullOrWhiteSpace(t.Title))
            .GroupBy(t => Normalize(t.Artist) + "\u0001" + Normalize(t.Title))
            .Where(g => g.Count() > 1 && g.Key.Length > 1);

        foreach (var sameName in byKey)
        {
            // Dentro lo stesso nome, separa le versioni con durate diverse (es. live e studio).
            var sorted = sameName.OrderBy(t => t.DurationMs).ToList();
            var cluster = new List<Track> { sorted[0] };
            for (var i = 1; i <= sorted.Count; i++)
            {
                if (i < sorted.Count && sorted[i].DurationMs - cluster[^1].DurationMs <= DurationToleranceMs)
                {
                    cluster.Add(sorted[i]);
                    continue;
                }
                if (cluster.Count > 1) groups.Add(new DuplicateGroup(cluster, PickBest(cluster)));
                if (i < sorted.Count) cluster = [sorted[i]];
            }
        }
        return groups
            .OrderBy(g => g.Best.DisplayAlbumArtist, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(g => g.Best.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// La copia da tenere: prima senza perdita (FLAC, ALAC, WAV…), poi bitrate più alto,
    /// poi con copertina, voto e ascolti, infine il file più grande.
    /// </summary>
    public static Track PickBest(IReadOnlyList<Track> copies) =>
        copies.OrderByDescending(t => IsLossless(t) ? 1 : 0)
            .ThenByDescending(t => t.Bitrate)
            .ThenByDescending(t => t.HasEmbeddedCover ? 1 : 0)
            .ThenByDescending(t => t.Rating)
            .ThenByDescending(t => t.PlayCount)
            .ThenByDescending(t => t.FileSize)
            .First();

    private static bool IsLossless(Track t)
    {
        var codec = t.Codec.ToLowerInvariant();
        var ext = Path.GetExtension(t.Path).ToLowerInvariant();
        return codec.Contains("flac") || codec.Contains("alac") || codec.Contains("pcm") || codec.Contains("wav")
               || ext is ".flac" or ".wav" or ".aiff" or ".aif" or ".ape" or ".wv";
    }

    /// <summary>Minuscole, senza accenti, punteggiatura, parentesi di "rumore" e spazi doppi.</summary>
    public static string Normalize(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var lower = text.ToLowerInvariant();
        // Toglie le parentesi che contengono solo diciture di versione: "Song (Remastered 2011)".
        var sb = new StringBuilder(lower.Length);
        var i = 0;
        while (i < lower.Length)
        {
            var c = lower[i];
            if (c is '(' or '[')
            {
                var close = lower.IndexOf(c == '(' ? ')' : ']', i + 1);
                if (close > i)
                {
                    var inner = lower[(i + 1)..close];
                    if (NoiseWords.Any(inner.Contains)) { i = close + 1; continue; }
                }
            }
            sb.Append(c);
            i++;
        }
        var trailingDash = sb.ToString();
        var dash = trailingDash.LastIndexOf(" - ", StringComparison.Ordinal);
        if (dash > 0 && NoiseWords.Any(trailingDash[dash..].Contains)) trailingDash = trailingDash[..dash];

        var decomposed = trailingDash.Normalize(NormalizationForm.FormD);
        var result = new StringBuilder(decomposed.Length);
        var lastSpace = true;
        foreach (var ch in decomposed)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(ch)) { result.Append(ch); lastSpace = false; }
            else if (!lastSpace) { result.Append(' '); lastSpace = true; }
        }
        return result.ToString().Trim();
    }
}
