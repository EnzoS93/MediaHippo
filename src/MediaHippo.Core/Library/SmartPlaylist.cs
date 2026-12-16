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

public enum SmartFieldKind { Text, Number, Date }

/// <summary>Una regola: campo, confronto e valore scritto come testo.</summary>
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

    public static SmartFieldKind KindOf(SmartField field) => field switch
    {
        SmartField.Year or SmartField.Rating or SmartField.PlayCount
            or SmartField.DurationSeconds or SmartField.Bitrate => SmartFieldKind.Number,
        SmartField.LastPlayed or SmartField.Added => SmartFieldKind.Date,
        _ => SmartFieldKind.Text,
    };

    public static IReadOnlyList<SmartOperator> OperatorsFor(SmartField field) => KindOf(field) switch
    {
        SmartFieldKind.Number => [SmartOperator.Equals, SmartOperator.NotEquals, SmartOperator.AtLeast, SmartOperator.AtMost],
        SmartFieldKind.Date => [SmartOperator.InLastDays, SmartOperator.NotInLastDays],
        _ => [SmartOperator.Contains, SmartOperator.NotContains, SmartOperator.Is, SmartOperator.IsNot, SmartOperator.StartsWith],
    };

    /// <summary>Applica le regole alla libreria. <paramref name="nowUtc"/> serve ai test.</summary>
    public List<Track> Evaluate(IEnumerable<Track> tracks, DateTime? nowUtc = null)
    {
        var now = (nowUtc ?? DateTime.UtcNow).Ticks;
        var rules = Rules.Select(r => Compile(r, now)).Where(r => r is not null).Cast<Func<Track, bool>>().ToList();
        IEnumerable<Track> result = rules.Count == 0
            ? tracks
            : MatchAll
                ? tracks.Where(t => rules.All(r => r(t)))
                : tracks.Where(t => rules.Any(r => r(t)));

        if (SortBy is { } sort)
        {
            result = KindOf(sort) == SmartFieldKind.Text
                ? (SortDescending
                    ? result.OrderByDescending(t => TextOf(t, sort), StringComparer.CurrentCultureIgnoreCase)
                    : result.OrderBy(t => TextOf(t, sort), StringComparer.CurrentCultureIgnoreCase))
                : (SortDescending
                    ? result.OrderByDescending(t => NumberOf(t, sort))
                    : result.OrderBy(t => NumberOf(t, sort)));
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

    private static Func<Track, bool>? Compile(SmartRule rule, long nowTicks)
    {
        var field = rule.Field;
        var value = rule.Value.Trim();
        switch (KindOf(field))
        {
            case SmartFieldKind.Text:
            {
                var cmp = StringComparison.CurrentCultureIgnoreCase;
                return rule.Operator switch
                {
                    SmartOperator.Contains => t => TextOf(t, field).Contains(value, cmp),
                    SmartOperator.NotContains => t => !TextOf(t, field).Contains(value, cmp),
                    SmartOperator.Is => t => string.Equals(TextOf(t, field), value, cmp),
                    SmartOperator.IsNot => t => !string.Equals(TextOf(t, field), value, cmp),
                    SmartOperator.StartsWith => t => TextOf(t, field).StartsWith(value, cmp),
                    _ => null,
                };
            }
            case SmartFieldKind.Number:
            {
                if (!double.TryParse(value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var n)) return null;
                return rule.Operator switch
                {
                    SmartOperator.Equals => t => NumberOf(t, field) == n,
                    SmartOperator.NotEquals => t => NumberOf(t, field) != n,
                    SmartOperator.AtLeast => t => NumberOf(t, field) >= n,
                    SmartOperator.AtMost => t => NumberOf(t, field) <= n,
                    _ => null,
                };
            }
            default:
            {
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
        SmartField.Rating => t.Rating,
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
