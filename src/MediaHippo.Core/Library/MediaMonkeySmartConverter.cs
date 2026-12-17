using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MediaHippo.Core.Library;

/// <summary>Esito della conversione di una playlist automatica di MediaMonkey.</summary>
public sealed record MediaMonkeySmartResult(SmartPlaylist Smart, int SkippedRules);

/// <summary>
/// Converte le regole delle playlist automatiche di MediaMonkey nelle <see cref="SmartPlaylist"/> di MediaHippo.
/// MediaMonkey 5 le salva in JSON (colonna QueryDataJSON); le playlist più vecchie solo in formato INI (QueryData).
/// Le regole che MediaHippo non sa rappresentare vengono saltate e contate.
/// </summary>
public static partial class MediaMonkeySmartConverter
{
    /// <summary>Una condizione di MediaMonkey, già letta dal JSON o dall'INI.</summary>
    internal sealed record Condition(string Field, string Operator, string Value, int NestLevel, bool IsOperator, string NestOperator);

    private sealed record Query(
        List<Condition> Conditions, bool MatchAll, int Limit, string? LimitOrder, string? SortField, bool SortAscending);

    /// <param name="json">Contenuto di QueryDataJSON (può mancare).</param>
    /// <param name="ini">Contenuto di QueryData, usato se il JSON manca.</param>
    /// <param name="playlistName">Nome in MediaHippo della playlist di MediaMonkey con quell'id (null se non importata).</param>
    public static MediaMonkeySmartResult? Convert(string? json, string? ini, Func<long, string?> playlistName)
    {
        var query = !string.IsNullOrWhiteSpace(json) ? ParseJson(json) : null;
        query ??= !string.IsNullOrWhiteSpace(ini) ? ParseIni(ini) : null;
        if (query is null) return null;

        var smart = new SmartPlaylist { MatchAll = query.MatchAll };
        var skipped = 0;

        // Le condizioni con nestLevel > 0 dopo una riga "operatore" formano un gruppo (es. "genere contiene
        // uno qualsiasi tra …"). MediaHippo non ha gruppi: un gruppo di regole sullo stesso campo e con lo
        // stesso confronto diventa una regola con più valori separati da ";".
        var list = query.Conditions;
        for (var i = 0; i < list.Count; i++)
        {
            var c = list[i];
            if (c.IsOperator)
            {
                var group = new List<Condition>();
                while (i + 1 < list.Count && list[i + 1].NestLevel > c.NestLevel && !list[i + 1].IsOperator)
                    group.Add(list[++i]);
                var rules = ConvertGroup(group, c.NestOperator, playlistName);
                if (rules is null) skipped += Math.Max(1, group.Count);
                else smart.Rules.AddRange(rules);
                continue;
            }
            var converted = ConvertCondition(c, playlistName);
            if (converted is null) skipped++;
            else smart.Rules.AddRange(converted);
        }

        // Ordine e limite: con un limite conta l'ordine del limite, altrimenti quello di visualizzazione.
        var sort = query.SortField;
        var ascending = query.SortAscending;
        if (query.Limit > 0)
        {
            smart.Limit = query.Limit;
            switch (query.LimitOrder)
            {
                case "random":
                    smart.Random = true;
                    break;
                case { } order when order.Length > 0:
                    sort = order;
                    ascending = false;
                    break;
            }
        }
        if (sort == "random")
        {
            smart.Random = true;
        }
        else if (sort is not null && FieldOf(sort) is { } sortField and not SmartField.Playlist)
        {
            smart.SortBy = sortField;
            smart.SortDescending = !ascending;
        }
        return new MediaMonkeySmartResult(smart, skipped);
    }

    // ---------- Gruppi e condizioni ----------

    private static List<SmartRule>? ConvertGroup(List<Condition> group, string nestOperator, Func<long, string?> playlistName)
    {
        var rules = new List<SmartRule>();
        foreach (var c in group)
        {
            var converted = ConvertCondition(c, playlistName);
            if (converted is null) return null;
            rules.AddRange(converted);
        }
        if (rules.Count <= 1) return rules;

        var first = rules[0];
        if (rules.Any(r => r.Field != first.Field || r.Operator != first.Operator)) return null;
        // "a o b" si scrive come valori multipli solo per i confronti positivi; "non a e non b" per quelli negativi.
        var negative = first.Operator is SmartOperator.NotContains or SmartOperator.IsNot or SmartOperator.NotEquals;
        var isOr = !string.Equals(nestOperator, "and", StringComparison.OrdinalIgnoreCase);
        if (isOr == negative) return null;
        if (first.Operator is not (SmartOperator.Contains or SmartOperator.NotContains or SmartOperator.Is
            or SmartOperator.IsNot or SmartOperator.StartsWith or SmartOperator.Equals or SmartOperator.NotEquals))
            return null;
        return [new SmartRule { Field = first.Field, Operator = first.Operator, Value = string.Join(";", rules.Select(r => r.Value)) }];
    }

    /// <summary>Una lista vuota = condizione che non serve in MediaHippo (es. "file accessibile").</summary>
    internal static List<SmartRule>? ConvertCondition(Condition c, Func<long, string?> playlistName)
    {
        var op = c.Operator.Trim().ToLowerInvariant();
        var value = c.Value.Trim();

        if (c.Field == "status") return op == "is accessible" ? [] : null;
        if (c.Field.Length == 0)
        {
            // Campo vuoto = "brano nella playlist" con l'id della playlist come valore.
            if (!long.TryParse(value, out var id) || playlistName(id) is not { } name) return null;
            return op switch
            {
                "=" => [new SmartRule { Field = SmartField.Playlist, Operator = SmartOperator.Is, Value = name }],
                "!=" => [new SmartRule { Field = SmartField.Playlist, Operator = SmartOperator.IsNot, Value = name }],
                _ => null,
            };
        }

        if (FieldOf(c.Field) is not { } field) return null;
        if (field == SmartField.Rating) return ConvertRating(op, value);

        switch (SmartPlaylist.KindOf(field))
        {
            case SmartFieldKind.Text:
            {
                var textOp = op switch
                {
                    "contains" => SmartOperator.Contains,
                    "does not contain" or "not contains" => SmartOperator.NotContains,
                    "=" or "is" => SmartOperator.Is,
                    "!=" or "is not" => SmartOperator.IsNot,
                    "starts with" => SmartOperator.StartsWith,
                    "is unknown" => SmartOperator.Is,
                    "is known" => SmartOperator.IsNot,
                    _ => (SmartOperator?)null,
                };
                if (textOp is null) return null;
                if (op is "is unknown" or "is known") value = "";
                return [new SmartRule { Field = field, Operator = textOp.Value, Value = value }];
            }
            case SmartFieldKind.Date:
            {
                if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var days) || days < 0) return null;
                return op switch
                {
                    "< (days ago)" => [new SmartRule { Field = field, Operator = SmartOperator.InLastDays, Value = days.ToString(CultureInfo.InvariantCulture) }],
                    "> (days ago)" => [new SmartRule { Field = field, Operator = SmartOperator.NotInLastDays, Value = days.ToString(CultureInfo.InvariantCulture) }],
                    _ => null,
                };
            }
            default:
            {
                double? number = field == SmartField.Year ? YearOf(value) : ParseNumber(value);
                if (number is not { } n) return null;
                if (field == SmartField.Bitrate && n > 2000) n = Math.Round(n / 1000); // MediaMonkey usa bit/s
                if (field == SmartField.DurationSeconds) return null; // unità non verificata: meglio saltarla
                string Text(double v) => v.ToString(CultureInfo.InvariantCulture);
                return op switch
                {
                    "=" => [new SmartRule { Field = field, Operator = SmartOperator.Equals, Value = Text(n) }],
                    "!=" => [new SmartRule { Field = field, Operator = SmartOperator.NotEquals, Value = Text(n) }],
                    ">=" => [new SmartRule { Field = field, Operator = SmartOperator.AtLeast, Value = Text(n) }],
                    "<=" => [new SmartRule { Field = field, Operator = SmartOperator.AtMost, Value = Text(n) }],
                    ">" => [new SmartRule { Field = field, Operator = SmartOperator.AtLeast, Value = Text(n + 1) }],
                    "<" => [new SmartRule { Field = field, Operator = SmartOperator.AtMost, Value = Text(n - 1) }],
                    _ => null,
                };
            }
        }
    }

    /// <summary>
    /// MediaMonkey usa 0–100 (10 per mezza stella) e -1 per "senza voto"; nelle regole di MediaHippo il voto
    /// si scrive in stelle (anche 3.5) e "senza voto" vale 0. Si prendono tutti i valori possibili di
    /// MediaMonkey che soddisfano la condizione e si guarda in quali voti di MediaHippo diventano.
    /// </summary>
    private static List<SmartRule>? ConvertRating(string op, string value)
    {
        var listed = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(ParseNumber).ToList();
        if (listed.Count == 0 || listed.Any(v => v is null)) return null;
        var values = listed.Select(v => v!.Value).ToList();
        var n = values[0];

        Func<double, bool>? test = op switch
        {
            "=" => v => values.Contains(v),
            "!=" => v => !values.Contains(v),
            ">=" => v => v >= n,
            "<=" => v => v <= n,
            ">" => v => v > n,
            "<" => v => v < n,
            _ => null,
        };
        if (test is null) return null;

        static int Halves(int mm) => MediaMonkeyImporter.ToHalfStars(mm) ?? 0;
        static string Stars(int halves) => (halves / 2.0).ToString(CultureInfo.InvariantCulture);
        static SmartRule Rule(SmartOperator op, string value) => new() { Field = SmartField.Rating, Operator = op, Value = value };

        var possible = new[] { -1, 0, 10, 20, 30, 40, 50, 60, 70, 80, 90, 100 };
        var all = possible.Select(Halves).Distinct().Order().ToList();
        var chosen = possible.Where(v => test(v)).Select(Halves).Distinct().Order().ToList();
        var excluded = all.Except(chosen).ToList();

        if (excluded.Count == 0) return []; // la condizione non filtra nulla
        if (chosen.Count == 0) return [Rule(SmartOperator.Equals, "-1")];
        var contiguous = chosen[^1] - chosen[0] == chosen.Count - 1;
        if (contiguous && chosen[^1] == 10 && chosen.Count > 1) return [Rule(SmartOperator.AtLeast, Stars(chosen[0]))];
        if (contiguous && chosen[0] == 0 && chosen.Count > 1) return [Rule(SmartOperator.AtMost, Stars(chosen[^1]))];
        if (chosen.Count <= excluded.Count) return [Rule(SmartOperator.Equals, string.Join(";", chosen.Select(Stars)))];
        return [Rule(SmartOperator.NotEquals, string.Join(";", excluded.Select(Stars)))];
    }

    private static SmartField? FieldOf(string field) => field switch
    {
        "title" => SmartField.Title,
        "artist" => SmartField.Artist,
        "albumArtist" => SmartField.AlbumArtist,
        "album" => SmartField.Album,
        "genre" => SmartField.Genre,
        "path" => SmartField.Path,
        "year" => SmartField.Year,
        "rating" => SmartField.Rating,
        "playCounter" => SmartField.PlayCount,
        "bitrate" => SmartField.Bitrate,
        "length" => SmartField.DurationSeconds,
        "dateAdded" => SmartField.Added,
        "lastPlayed" => SmartField.LastPlayed,
        _ => null,
    };

    private static double? ParseNumber(string text) =>
        double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    /// <summary>Anno da "01/01/2023", "2023-01-01", "20230101" o "2023".</summary>
    private static double? YearOf(string text)
    {
        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
            return n <= 0 ? null : MediaMonkeyImporter.ToYear(n);
        var match = FourDigits().Match(text);
        return match.Success ? int.Parse(match.Value, CultureInfo.InvariantCulture) : null;
    }

    [GeneratedRegex(@"\b\d{4}\b")]
    private static partial Regex FourDigits();

    // ---------- Lettura del JSON di MediaMonkey 5 ----------

    private static Query? ParseJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var conditions = new List<Condition>();
            if (root.TryGetProperty("conditions", out var cond) && cond.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in data.EnumerateArray())
                {
                    conditions.Add(new Condition(
                        Field: Str(item, "field"),
                        Operator: Str(item, "operator"),
                        Value: Str(item, "value"),
                        NestLevel: item.TryGetProperty("nestLevel", out var nl) && nl.TryGetInt32(out var level) ? level : 0,
                        IsOperator: item.TryGetProperty("isOperator", out var io) && io.ValueKind == JsonValueKind.True,
                        NestOperator: Str(item, "nestOperator")));
                }
            }
            // Limiti per durata o dimensione: MediaHippo non li ha, risultano come regola non convertita.
            if (root.TryGetProperty("limit", out var kind) && kind.ValueKind == JsonValueKind.String && kind.GetString() is { } k && k != "files" && k.Length > 0)
                conditions.Add(new Condition("?limit", "?", "", 0, false, ""));
            var matchAll = !root.TryGetProperty("matchAllCriteria", out var ma) || ma.ValueKind != JsonValueKind.False;
            var limit = 0;
            string? limitOrder = null;
            if (root.TryGetProperty("limit", out var lim) && lim.ValueKind == JsonValueKind.String && lim.GetString() == "files"
                && root.TryGetProperty("limitValue", out var lv) && lv.TryGetInt32(out var count))
            {
                limit = count;
                limitOrder = Str(root, "limitOrder") switch
                {
                    "always random track" or "random" => "random",
                    "most recently added" => "dateAdded",
                    "most recently played" => "lastPlayed",
                    "most often played" or "most played" => "playCounter",
                    "highest rated" or "best rated" => "rating",
                    _ => null,
                };
            }
            string? sortField = null;
            var ascending = true;
            if (root.TryGetProperty("sortOrders", out var so) && so.ValueKind == JsonValueKind.Array && so.GetArrayLength() > 0)
            {
                var first = so[0];
                sortField = Str(first, "field");
                ascending = !first.TryGetProperty("ascending", out var asc) || asc.ValueKind != JsonValueKind.False;
            }
            return new Query(conditions, matchAll, limit, limitOrder, sortField, ascending);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) ? v.ValueKind switch
        {
            JsonValueKind.String => v.GetString() ?? "",
            JsonValueKind.Number => v.GetRawText(),
            _ => "",
        } : "";

    // ---------- Lettura dell'INI (MediaMonkey 4 e playlist predefinite) ----------

    private static Query? ParseIni(string ini)
    {
        var sections = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string>? current = null;
        foreach (var raw in ini.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                sections[line[1..^1]] = current;
                continue;
            }
            var eq = line.IndexOf('=');
            if (current is not null && eq > 0) current[line[..eq]] = line[(eq + 1)..];
        }
        if (!sections.TryGetValue("Adv", out var adv)) return null;
        string Get(Dictionary<string, string> s, string key) => s.TryGetValue(key, out var v) ? v : "";
        int GetInt(Dictionary<string, string> s, string key) => int.TryParse(Get(s, key), out var v) ? v : 0;

        var conditions = new List<Condition>();
        for (var i = 1; i <= GetInt(adv, "ConditionsCount"); i++)
        {
            if (!sections.TryGetValue($"AdvCond{i}", out var c)) continue;
            var code = GetInt(c, "Condition");
            var field = Get(c, "DBField") switch
            {
                "" => "",
                "STAT" => "status",
                "Songs.SongTitle" => "title",
                "Songs.Artist" => "artist",
                "Songs.AlbumArtist" => "albumArtist",
                "Songs.Album" => "album",
                "Genres.GenreName" or "Songs.Genre" => "genre",
                "Songs.SongPath" => "path",
                "Songs.Year" => "year",
                "Songs.Rating" => "rating",
                "Songs.PlayCounter" => "playCounter",
                "Songs.Bitrate" => "bitrate",
                "Songs.DateAdded" => "dateAdded",
                "Songs.LastTimePlayed" => "lastPlayed",
                var other => "?" + other,
            };
            // Codici dei confronti, ricavati confrontando QueryData e QueryDataJSON delle stesse playlist.
            var op = code switch
            {
                2 => "contains",
                39 => "!=",
                40 or 47 => ">=",
                41 => "=",
                42 => "<=",
                201 => "is accessible",
                401 => "< (days ago)",
                601 => "=",
                10601 => "!=",
                701 => "is unknown",
                _ => "?" + code,
            };
            conditions.Add(new Condition(field, op, Get(c, "Value"), GetInt(c, "nestLevel"), GetInt(c, "isOperator") != 0, Get(c, "nestOperator")));
        }

        if (GetInt(adv, "LimitLen") != 0 || GetInt(adv, "LimitMB") != 0)
            conditions.Add(new Condition("?limit", "?", "", 0, false, ""));
        var limit = GetInt(adv, "LimitTop") != 0 ? GetInt(adv, "Top") : 0;
        var limitOrder = GetInt(adv, "LimitOrderIndex") switch
        {
            1 => "random",
            8 => "playCounter",
            10 => "dateAdded",
            _ => null,
        };
        string? sortField = null;
        var ascending = true;
        if (sections.TryGetValue("AdvSO1", out var so))
        {
            var order = Get(so, "Order");
            sortField = order.StartsWith("%RANDOM%", StringComparison.Ordinal) ? "random"
                : order.StartsWith("Songs.SongTitle", StringComparison.Ordinal) ? "title"
                : order.StartsWith("Songs.Artist", StringComparison.Ordinal) ? "artist"
                : order.StartsWith("Songs.Album", StringComparison.Ordinal) ? "album"
                : order.StartsWith("Songs.DateAdded", StringComparison.Ordinal) ? "dateAdded"
                : null;
            ascending = Get(so, "Asc") != "0";
        }
        return new Query(conditions, GetInt(adv, "UseORcon") == 0, limit, limitOrder, sortField, ascending);
    }
}
