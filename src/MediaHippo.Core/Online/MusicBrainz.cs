using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace MediaHippo.Core.Online;

/// <summary>Un'uscita (album, singolo…) trovata online, da mostrare nell'elenco dei risultati.</summary>
public sealed record ReleaseCandidate(
    string Id, string Title, string Artist, string Date, string Country, string Format, int TrackCount, int Score,
    string Kind = "", int Quality = 0)
{
    public string Year => Date.Length >= 4 ? Date[..4] : "";

    /// <summary>Riga di dettaglio per l'elenco: anno, tipo, paese, formato, brani.</summary>
    public string Details => string.Join(" · ", new[] { Year, Kind, Country, Format, TrackCount > 0 ? $"{TrackCount} brani" : "" }
        .Where(s => s.Length > 0));
}

/// <summary>Un brano di un'uscita.</summary>
public sealed record OnlineTrack(int Disc, int Number, string Title, string Artist, int LengthMs);

/// <summary>Un'uscita completa: tag dell'album e brani.</summary>
public sealed record OnlineRelease(
    string Id, string Title, string AlbumArtist, int Year, string Genre, bool HasFrontCover, IReadOnlyList<OnlineTrack> Tracks);

/// <summary>
/// Client minimo per MusicBrainz (tag) e Cover Art Archive (copertine). Rispetta il limite
/// di una richiesta al secondo chiesto da MusicBrainz. JSON letto a mano: compatibile con Native AOT.
/// </summary>
public sealed class MusicBrainzClient : IDisposable
{
    private const string Api = "https://musicbrainz.org/ws/2/";
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTime _last = DateTime.MinValue;

    public MusicBrainzClient(HttpMessageHandler? handler = null)
    {
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = TimeSpan.FromSeconds(20);
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("MediaHippo", "1.0"));
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("(lettore musicale personale)"));
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    /// <summary>Cerca le uscite che contengono un brano con questo titolo e artista.</summary>
    public async Task<List<ReleaseCandidate>> SearchByRecordingAsync(string title, string artist, string album, CancellationToken ct)
    {
        var query = new StringBuilder();
        Append(query, "recording", title);
        Append(query, "artist", artist);
        Append(query, "release", album);
        if (query.Length == 0) return [];
        var json = await GetAsync($"recording?limit=100&fmt=json&query={Uri.EscapeDataString(query.ToString())}", ct);
        return ParseRecordingSearch(json);
    }

    /// <summary>Cerca un album per titolo e artista.</summary>
    public async Task<List<ReleaseCandidate>> SearchReleasesAsync(string album, string artist, CancellationToken ct)
    {
        var query = new StringBuilder();
        Append(query, "release", album);
        Append(query, "artist", artist);
        if (query.Length == 0) return [];
        var json = await GetAsync($"release?limit=25&fmt=json&query={Uri.EscapeDataString(query.ToString())}", ct);
        return ParseReleaseSearch(json);
    }

    /// <summary>Tutti i dati di un'uscita, brani compresi.</summary>
    public async Task<OnlineRelease> GetReleaseAsync(string id, CancellationToken ct)
    {
        var json = await GetAsync($"release/{Uri.EscapeDataString(id)}?fmt=json&inc=recordings+artist-credits+genres+release-groups", ct);
        return ParseRelease(json);
    }

    /// <summary>Copertina frontale (JPEG/PNG) da Cover Art Archive, o null se non c'è.</summary>
    /// <param name="size">250, 500 o 1200 pixel; 0 = originale.</param>
    public async Task<byte[]?> GetFrontCoverAsync(string releaseId, int size, CancellationToken ct)
    {
        var suffix = size > 0 ? $"-{size}" : "";
        using var response = await _http.GetAsync($"https://coverartarchive.org/release/{Uri.EscapeDataString(releaseId)}/front{suffix}", ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsByteArrayAsync(ct);
    }

    private async Task<string> GetAsync(string relative, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            // MusicBrainz risponde 503 quando è sovraccarico o si va troppo veloci: si riprova un paio di volte.
            for (var attempt = 0; ; attempt++)
            {
                var wait = _last.AddMilliseconds(1100) - DateTime.UtcNow;
                if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
                _last = DateTime.UtcNow;
                using var response = await _http.GetAsync(Api + relative, ct);
                if (response.StatusCode == (HttpStatusCode)503)
                {
                    if (attempt >= 3) throw new HttpRequestException("MusicBrainz è occupato in questo momento, riprova tra poco.");
                    var retry = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(1 + attempt);
                    await Task.Delay(retry + TimeSpan.FromMilliseconds(300 * attempt), ct);
                    continue;
                }
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadAsStringAsync(ct);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private static void Append(StringBuilder query, string field, string value)
    {
        value = value.Trim();
        if (value.Length == 0) return;
        if (query.Length > 0) query.Append(" AND ");
        // Sintassi Lucene: tra virgolette, con le virgolette interne protette.
        query.Append(field).Append(":\"").Append(value.Replace("\\", "\\\\").Replace("\"", "\\\"")).Append('"');
    }

    // ---------- Lettura del JSON ----------

    public static List<ReleaseCandidate> ParseRecordingSearch(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var list = new List<ReleaseCandidate>();
        var seen = new HashSet<string>();
        if (!doc.RootElement.TryGetProperty("recordings", out var recordings)) return list;
        foreach (var rec in recordings.EnumerateArray())
        {
            var score = Int(rec, "score");
            if (!rec.TryGetProperty("releases", out var releases)) continue;
            foreach (var rel in releases.EnumerateArray())
            {
                var candidate = Candidate(rel, score);
                if (candidate is not null && seen.Add(candidate.Id)) list.Add(candidate);
            }
        }
        return Rank(list);
    }

    public static List<ReleaseCandidate> ParseReleaseSearch(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var list = new List<ReleaseCandidate>();
        if (!doc.RootElement.TryGetProperty("releases", out var releases)) return list;
        foreach (var rel in releases.EnumerateArray())
            if (Candidate(rel, Int(rel, "score")) is { } c) list.Add(c);
        return Rank(list);
    }

    /// <summary>
    /// A parità di punteggio prima gli album ufficiali in studio (non raccolte, live, bootleg),
    /// e tra questi i più vecchi, di solito l'edizione originale.
    /// </summary>
    private static List<ReleaseCandidate> Rank(List<ReleaseCandidate> list) =>
        [.. list.OrderByDescending(c => c.Score / 10).ThenByDescending(c => c.Quality)
            .ThenBy(c => string.IsNullOrEmpty(c.Date) ? "9999" : c.Date, StringComparer.Ordinal)];

    private static readonly Dictionary<string, string> TypeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Album"] = "Album", ["Single"] = "Singolo", ["EP"] = "EP", ["Broadcast"] = "Trasmissione", ["Other"] = "Altro",
        ["Compilation"] = "Raccolta", ["Live"] = "Live", ["Soundtrack"] = "Colonna sonora", ["Remix"] = "Remix",
        ["DJ-mix"] = "DJ mix", ["Mixtape/Street"] = "Mixtape", ["Demo"] = "Demo", ["Interview"] = "Intervista",
    };

    private static (string Kind, int Quality) KindOf(JsonElement rel)
    {
        var status = Str(rel, "status");
        var quality = status.Equals("Official", StringComparison.OrdinalIgnoreCase) ? 2 : status.Length == 0 ? 1 : 0;
        var parts = new List<string>();
        if (rel.TryGetProperty("release-group", out var rg) && rg.ValueKind == JsonValueKind.Object)
        {
            var primary = Str(rg, "primary-type");
            var secondary = rg.TryGetProperty("secondary-types", out var st) && st.ValueKind == JsonValueKind.Array
                ? st.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList() : [];
            if (primary.Length > 0) parts.Add(TypeNames.GetValueOrDefault(primary, primary));
            parts.AddRange(secondary.Select(x => TypeNames.GetValueOrDefault(x, x)));
            if (primary.Equals("Album", StringComparison.OrdinalIgnoreCase)) quality += secondary.Count == 0 ? 2 : 1;
        }
        if (status.Equals("Bootleg", StringComparison.OrdinalIgnoreCase)) parts.Add("Bootleg");
        return (string.Join(", ", parts), quality);
    }

    private static ReleaseCandidate? Candidate(JsonElement rel, int score)
    {
        var id = Str(rel, "id");
        if (id.Length == 0) return null;
        var formats = new List<string>();
        var tracks = Int(rel, "track-count");
        if (rel.TryGetProperty("media", out var media))
        {
            var sum = 0;
            foreach (var m in media.EnumerateArray())
            {
                var f = Str(m, "format");
                if (f.Length > 0 && !formats.Contains(f)) formats.Add(f);
                sum += Int(m, "track-count");
            }
            if (tracks == 0) tracks = sum;
        }
        var (kind, quality) = KindOf(rel);
        return new ReleaseCandidate(id, Str(rel, "title"), Credit(rel), Str(rel, "date"), Str(rel, "country"),
            string.Join(", ", formats), tracks, score, kind, quality);
    }

    public static OnlineRelease ParseRelease(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var rel = doc.RootElement;
        var tracks = new List<OnlineTrack>();
        if (rel.TryGetProperty("media", out var media))
        {
            var disc = 0;
            foreach (var m in media.EnumerateArray())
            {
                disc = Int(m, "position") is > 0 and var p ? p : disc + 1;
                if (!m.TryGetProperty("tracks", out var list)) continue;
                foreach (var t in list.EnumerateArray())
                {
                    var number = int.TryParse(Str(t, "number"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : Int(t, "position");
                    var title = Str(t, "title");
                    var artist = Credit(t);
                    var length = Int(t, "length");
                    if (t.TryGetProperty("recording", out var r) && r.ValueKind == JsonValueKind.Object)
                    {
                        if (title.Length == 0) title = Str(r, "title");
                        if (artist.Length == 0) artist = Credit(r);
                        if (length == 0) length = Int(r, "length");
                    }
                    tracks.Add(new OnlineTrack(disc, number, title, artist, length));
                }
            }
        }
        var date = Str(rel, "date");
        if (date.Length == 0 && rel.TryGetProperty("release-group", out var rg) && rg.ValueKind == JsonValueKind.Object)
            date = Str(rg, "first-release-date");
        var year = date.Length >= 4 && int.TryParse(date[..4], out var y) ? y : 0;
        var cover = rel.TryGetProperty("cover-art-archive", out var caa) && caa.ValueKind == JsonValueKind.Object
                    && caa.TryGetProperty("front", out var front) && front.ValueKind == JsonValueKind.True;
        return new OnlineRelease(Str(rel, "id"), Str(rel, "title"), Credit(rel), year, TopGenre(rel), cover, tracks);
    }

    /// <summary>Il genere con più voti, dall'uscita o dal suo gruppo; con la prima lettera maiuscola.</summary>
    private static string TopGenre(JsonElement rel)
    {
        foreach (var source in new[] { rel, rel.TryGetProperty("release-group", out var rg) ? rg : default })
        {
            if (source.ValueKind != JsonValueKind.Object || !source.TryGetProperty("genres", out var genres)) continue;
            var best = genres.EnumerateArray().OrderByDescending(g => Int(g, "count")).Select(g => Str(g, "name")).FirstOrDefault(n => n.Length > 0);
            if (best is not null) return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(best);
        }
        return "";
    }

    /// <summary>"Artista1 feat. Artista2": nomi e frasi di unione dell'artist-credit.</summary>
    private static string Credit(JsonElement e)
    {
        if (!e.TryGetProperty("artist-credit", out var credits) || credits.ValueKind != JsonValueKind.Array) return "";
        var sb = new StringBuilder();
        foreach (var c in credits.EnumerateArray())
        {
            var name = Str(c, "name");
            if (name.Length == 0 && c.TryGetProperty("artist", out var a)) name = Str(a, "name");
            sb.Append(name).Append(Str(c, "joinphrase"));
        }
        return sb.ToString().Trim();
    }

    private static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static int Int(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return 0;
        return v.ValueKind switch
        {
            JsonValueKind.Number when v.TryGetInt32(out var i) => i,
            JsonValueKind.String when int.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) => s,
            _ => 0,
        };
    }

    public void Dispose()
    {
        _http.Dispose();
        _gate.Dispose();
    }
}
