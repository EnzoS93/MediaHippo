using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MediaHippo.Core.Library;

/// <summary>Campo di un brano su cui si può fare una regola.</summary>
public enum SmartField
{
    Title, Artist, AlbumArtist, Album, Genre, Path,
    Year, Rating, PlayCount, DurationSeconds, Bitrate,
    LastPlayed, Added,
    /// <summary>Appartenenza a un'altra playlist (valore = nome della playlist).</summary>
    Playlist,
}

/// <summary>Confronto di una regola. Quali hanno senso dipende dal tipo di campo.</summary>
public enum SmartOperator
{
    // Testo
    Contains, NotContains, Is, IsNot, StartsWith,
    // Numeri
    Equals, NotEquals, AtLeast, AtMost,
    // Date (valore = numero di giorni)
    InLastDays, NotInLastDays,
}

public enum SmartFieldKind { Text, Number, Date, Playlist }

/// <summary>
/// Una regola: campo, confronto e valore scritto come testo. Più valori separati da ";" valgono
/// come "uno qualsiasi" (per i confronti negativi: "nessuno").
/// </summary>
public sealed class SmartRule
{
    public SmartField Field { get; set; }
    public SmartOperator Operator { get; set; }
    public string Value { get; set; } = "";
}

/// <summary>
/// Le regole di una playlist automatica: i brani che le soddisfano (tutte o almeno una),
/// in un certo ordine, al massimo <see cref="Limit"/> (0 = nessun limite).
/// </summary>
public sealed class SmartPlaylist
{
    public bool MatchAll { get; set; } = true;
    public List<SmartRule> Rules { get; set; } = [];
    public SmartField? SortBy { get; set; }
    public bool SortDescending { get; set; }
    public int Limit { get; set; }

    /// <summary>
    /// Ordine casuale: i brani vengono mescolati (sempre allo stesso modo nella stessa giornata)
    /// prima di applicare il limite. Se c'è anche <see cref="SortBy"/>, il risultato viene poi ordinato.
    /// </summary>
    public bool Random { get; set; }

    public static SmartFieldKind KindOf(SmartField field) => field switch
    {
        SmartField.Year or SmartField.Rating or SmartField.PlayCount
            or SmartField.DurationSeconds or SmartField.Bitrate => SmartFieldKind.Number,
        SmartField.LastPlayed or SmartField.Added => SmartFieldKind.Date,
        SmartField.Playlist => SmartFieldKind.Playlist,
        _ => SmartFieldKind.Text,
    };

    public static IReadOnlyList<SmartOperator> OperatorsFor(SmartField field) => KindOf(field) switch
    {
        SmartFieldKind.Number => [SmartOperator.Equals, SmartOperator.NotEquals, SmartOperator.AtLeast, SmartOperator.AtMost],
        SmartFieldKind.Date => [SmartOperator.InLastDays, SmartOperator.NotInLastDays],
        SmartFieldKind.Playlist => [SmartOperator.Is, SmartOperator.IsNot],
        _ => [SmartOperator.Contains, SmartOperator.NotContains, SmartOperator.Is, SmartOperator.IsNot, SmartOperator.StartsWith],
    };

    /// <summary>
    /// Applica le regole alla libreria. <paramref name="playlists"/> restituisce gli id dei brani di una
    /// playlist dato il nome (null se non esiste); <paramref name="nowUtc"/> serve ai test.
    /// </summary>
    public List<Track> Evaluate(IEnumerable<Track> tracks, DateTime? nowUtc = null, Func<string, IReadOnlySet<long>?>? playlists = null)
    {
        var nowDate = nowUtc ?? DateTime.UtcNow;
        var now = nowDate.Ticks;
        var rules = Rules.Select(r => Compile(r, now, playlists)).Where(r => r is not null).Cast<Func<Track, bool>>().ToList();
        IEnumerable<Track> result = rules.Count == 0
            ? tracks
            : MatchAll
                ? tracks.Where(t => rules.All(r => r(t)))
                : tracks.Where(t => rules.Any(r => r(t)));

        if (Random)
        {
            // Stesso miscuglio per tutta la giornata, così il conteggio e la vista non cambiano a ogni aggiornamento.
            var seed = (int)(Fnv(ToJson()) ^ (uint)(nowDate.Year * 1000 + nowDate.DayOfYear));
            var shuffled = result.ToArray();
            new Random(seed).Shuffle(shuffled);
            result = Limit > 0 ? shuffled.Take(Limit) : shuffled;
            if (SortBy is { } by) result = Sort(result, by, SortDescending);
            return result.ToList();
        }

        if (SortBy is { } sort)
        {
            result = Sort(result, sort, SortDescending);
        }
        else
        {
            result = result.OrderBy(t => t.DisplayAlbumArtist, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(t => t.Album, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(t => t.DiscNumber).ThenBy(t => t.TrackNumber);
        }
        if (Limit > 0) result = result.Take(Limit);
        return result.ToList();
    }

    private static IEnumerable<Track> Sort(IEnumerable<Track> result, SmartField sort, bool descending) =>
        KindOf(sort) == SmartFieldKind.Text
            ? (descending
                ? result.OrderByDescending(t => TextOf(t, sort), StringComparer.CurrentCultureIgnoreCase)
                : result.OrderBy(t => TextOf(t, sort), StringComparer.CurrentCultureIgnoreCase))
            : (descending
                ? result.OrderByDescending(t => NumberOf(t, sort))
                : result.OrderBy(t => NumberOf(t, sort)));

    private static uint Fnv(string text)
    {
        var hash = 2166136261u;
        foreach (var c in text) hash = (hash ^ c) * 16777619u;
        return hash;
    }

    private static Func<Track, bool>? Compile(SmartRule rule, long nowTicks, Func<string, IReadOnlySet<long>?>? playlists)
    {
        var field = rule.Field;
        var values = rule.Value.Split(';', StringSplitOptions.TrimEntries);
        // Un valore vuoto resta un valore (es. "è" vuoto = campo sconosciuto); i vuoti in mezzo a una lista si ignorano.
        if (values.Length > 1) values = values.Where(v => v.Length > 0).DefaultIfEmpty("").ToArray();
        switch (KindOf(field))
        {
            case SmartFieldKind.Text:
            {
                var cmp = StringComparison.CurrentCultureIgnoreCase;
                return rule.Operator switch
                {
                    SmartOperator.Contains => t => values.Any(v => TextOf(t, field).Contains(v, cmp)),
                    SmartOperator.NotContains => t => !values.Any(v => TextOf(t, field).Contains(v, cmp)),
                    SmartOperator.Is => t => values.Any(v => string.Equals(TextOf(t, field), v, cmp)),
                    SmartOperator.IsNot => t => !values.Any(v => string.Equals(TextOf(t, field), v, cmp)),
                    SmartOperator.StartsWith => t => values.Any(v => TextOf(t, field).StartsWith(v, cmp)),
                    _ => null,
                };
            }
            case SmartFieldKind.Number:
            {
                var numbers = new List<double>();
                foreach (var v in values)
                    if (double.TryParse(v.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)) numbers.Add(parsed);
                if (numbers.Count == 0) return null;
                var n = numbers[0];
                return rule.Operator switch
                {
                    SmartOperator.Equals => t => numbers.Contains(NumberOf(t, field)),
                    SmartOperator.NotEquals => t => !numbers.Contains(NumberOf(t, field)),
                    SmartOperator.AtLeast => t => NumberOf(t, field) >= n,
                    SmartOperator.AtMost => t => NumberOf(t, field) <= n,
                    _ => null,
                };
            }
            case SmartFieldKind.Playlist:
            {
                if (playlists is null) return null;
                var sets = values.Select(playlists).Where(s => s is not null).Cast<IReadOnlySet<long>>().ToList();
                return rule.Operator switch
                {
                    SmartOperator.Is => t => sets.Any(s => s.Contains(t.Id)),
                    SmartOperator.IsNot => t => !sets.Any(s => s.Contains(t.Id)),
                    _ => null,
                };
            }
            default:
            {
                var value = values[0];
                if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var days)) return null;
                var since = nowTicks - TimeSpan.FromDays(days).Ticks;
                return rule.Operator switch
                {
                    SmartOperator.InLastDays => t => DateOf(t, field) is var d && d > 0 && d >= since,
                    // "Non negli ultimi N giorni" comprende anche "mai".
                    SmartOperator.NotInLastDays => t => DateOf(t, field) is var d && (d == 0 || d < since),
                    _ => null,
                };
            }
        }
    }

    private static string TextOf(Track t, SmartField field) => field switch
    {
        SmartField.Title => t.Title,
        SmartField.Artist => t.Artist,
        SmartField.AlbumArtist => t.DisplayAlbumArtist,
        SmartField.Album => t.Album,
        SmartField.Genre => t.Genre,
        SmartField.Path => t.Path,
        _ => NumberOf(t, field).ToString(CultureInfo.InvariantCulture),
    };

    private static double NumberOf(Track t, SmartField field) => field switch
    {
        SmartField.Year => t.Year,
        SmartField.Rating => t.Rating / 2.0, // nelle regole il voto si scrive in stelle, anche 3.5
        SmartField.PlayCount => t.PlayCount,
        SmartField.DurationSeconds => t.DurationMs / 1000.0,
        SmartField.Bitrate => t.Bitrate,
        SmartField.LastPlayed => t.LastPlayedTicks,
        SmartField.Added => t.AddedTicks,
        _ => 0,
    };

    private static long DateOf(Track t, SmartField field) =>
        field == SmartField.LastPlayed ? t.LastPlayedTicks : t.AddedTicks;

    public string ToJson() => JsonSerializer.Serialize(this, SmartJsonContext.Default.SmartPlaylist);

    public static SmartPlaylist? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize(json, SmartJsonContext.Default.SmartPlaylist); }
        catch (JsonException) { return new SmartPlaylist(); }
    }
}

[JsonSourceGenerationOptions(UseStringEnumConverter = true)]
[JsonSerializable(typeof(SmartPlaylist))]
internal partial class SmartJsonContext : JsonSerializerContext;
