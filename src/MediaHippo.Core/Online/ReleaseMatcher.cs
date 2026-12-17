using System.Globalization;
using System.Text;
using MediaHippo.Core.Library;

namespace MediaHippo.Core.Online;

/// <summary>Abbina i brani locali ai brani di un'uscita trovata online.</summary>
public static class ReleaseMatcher
{
    /// <summary>
    /// Per ogni brano locale il brano online più simile (titolo, numero di traccia e durata),
    /// senza usare due volte lo stesso. Null se nessuno è abbastanza simile.
    /// </summary>
    public static List<(Track Local, OnlineTrack? Online)> Match(IReadOnlyList<Track> local, IReadOnlyList<OnlineTrack> online)
    {
        var pairs = new List<(int L, int O, double Score)>();
        for (var l = 0; l < local.Count; l++)
            for (var o = 0; o < online.Count; o++)
                pairs.Add((l, o, Score(local[l], online[o], local.Count == 1)));

        var result = new OnlineTrack?[local.Count];
        var usedLocal = new bool[local.Count];
        var usedOnline = new bool[online.Count];
        foreach (var (l, o, score) in pairs.OrderByDescending(p => p.Score))
        {
            if (score < 0.45 || usedLocal[l] || usedOnline[o]) continue;
            usedLocal[l] = usedOnline[o] = true;
            result[l] = online[o];
        }
        return [.. local.Select((t, i) => (t, result[i]))];
    }

    private static double Score(Track t, OnlineTrack o, bool single)
    {
        var title = Similarity(t.Title.Length > 0 ? t.Title : Path.GetFileNameWithoutExtension(t.Path), o.Title);
        // Il nome del file spesso contiene il titolo ("03 - Titolo"): si prende il migliore dei due.
        title = Math.Max(title, Similarity(Path.GetFileNameWithoutExtension(t.Path), o.Title) * 0.9);
        var score = title * 0.7;
        if (t.TrackNumber > 0 && t.TrackNumber == o.Number && (t.DiscNumber <= 1 || t.DiscNumber == o.Disc)) score += 0.2;
        if (t.DurationMs > 0 && o.LengthMs > 0)
        {
            var diff = Math.Abs(t.DurationMs - o.LengthMs) / 1000.0;
            score += diff <= 3 ? 0.15 : diff <= 10 ? 0.05 : -0.15;
        }
        return single ? Math.Max(score, title * 0.7 + 0.1) : score;
    }

    /// <summary>Somiglianza 0–1 tra due titoli, ignorando maiuscole, accenti, punteggiatura e numeri iniziali.</summary>
    public static double Similarity(string a, string b)
    {
        a = Normalize(a);
        b = Normalize(b);
        if (a.Length == 0 || b.Length == 0) return 0;
        if (a == b) return 1;
        if (a.Contains(b) || b.Contains(a)) return 0.9 * Math.Min(a.Length, b.Length) / Math.Max(a.Length, b.Length) + 0.1;
        var distance = Levenshtein(a, b);
        return 1 - (double)distance / Math.Max(a.Length, b.Length);
    }

    private static string Normalize(string s)
    {
        var decomposed = s.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            sb.Append(char.IsLetterOrDigit(c) ? c : ' ');
        }
        var words = sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        // "03 titolo": il numero di traccia davanti non fa parte del titolo.
        while (words.Count > 1 && words[0].All(char.IsDigit)) words.RemoveAt(0);
        return string.Join(' ', words);
    }

    private static int Levenshtein(string a, string b)
    {
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) prev[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (var j = 1; j <= b.Length; j++)
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }
}
