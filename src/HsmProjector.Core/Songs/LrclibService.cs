using System.Text.Json.Nodes;

namespace HsmProjector.Core.Songs;

/// <summary>One lyric result from LRCLIB. Only plain lyrics are kept (timed lyrics are ignored).</summary>
public sealed record LyricCandidate(string Title, string Artist, string Album, int DurationSeconds, string PlainLyrics)
{
    public string Duration => DurationSeconds > 0 ? $"{DurationSeconds / 60}:{DurationSeconds % 60:00}" : "";
}

/// <summary>
/// Online lyric lookup against LRCLIB (https://lrclib.net — free, no key).
/// Only the title and artist the operator can see are sent. The search endpoint returns the lyrics
/// in the same response, so one request per lookup. Results are a draft for the operator to review.
/// </summary>
public sealed class LrclibService
{
    private const string SearchUrl = "https://lrclib.net/api/search";
    private readonly HttpClient _http;

    public LrclibService(HttpClient? http = null)
    {
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        if (!_http.DefaultRequestHeaders.UserAgent.Any())
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("HsmProjector/1.0 (church lyric lookup)");
    }

    public static string BuildSearchUrl(string? title, string? artist)
    {
        var t = (title ?? "").Trim();
        var a = (artist ?? "").Trim();
        if (t.Length > 0 && a.Length > 0)
            return $"{SearchUrl}?track_name={Uri.EscapeDataString(t)}&artist_name={Uri.EscapeDataString(a)}";
        if (t.Length > 0) return $"{SearchUrl}?track_name={Uri.EscapeDataString(t)}";
        return $"{SearchUrl}?q={Uri.EscapeDataString(a)}";
    }

    /// <summary>Search by title (and optional artist). Throws HttpRequestException/TaskCanceledException when offline.</summary>
    public async Task<IReadOnlyList<LyricCandidate>> SearchAsync(string? title, string? artist, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(artist)) return Array.Empty<LyricCandidate>();
        using var resp = await _http.GetAsync(BuildSearchUrl(title, artist), ct);
        resp.EnsureSuccessStatusCode();
        return ParseSearch(await resp.Content.ReadAsStringAsync(ct));
    }

    /// <summary>
    /// Index of the most likely wanted result: exact title (ignoring case/punctuation) and artist first,
    /// then exact title, then title that contains/starts with the query, else the first one.
    /// </summary>
    public static int PickBest(IReadOnlyList<LyricCandidate> found, string? title, string? artist)
    {
        if (found.Count == 0) return -1;
        var t = Search.FuzzyMatcher.Normalize(title);
        var a = Search.FuzzyMatcher.Normalize(artist);
        int Score(LyricCandidate c)
        {
            var ct = Search.FuzzyMatcher.Normalize(c.Title);
            var ca = Search.FuzzyMatcher.Normalize(c.Artist);
            var s = 0;
            if (t.Length > 0) s += ct == t ? 4 : (ct.StartsWith(t) || t.StartsWith(ct) ? 2 : (ct.Contains(t) ? 1 : 0));
            if (a.Length > 0 && ca.Length > 0) s += ca == a ? 3 : (ca.Contains(a) || a.Contains(ca) ? 2 : 0);
            // Remixes / live / acoustic versions rarely have the lyrics the church wants.
            if (System.Text.RegularExpressions.Regex.IsMatch(c.Title + " " + c.Album, @"\b(remix|live|karaoke|instrumental|sped up|slowed)\b",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase)) s -= 1;
            return s;
        }
        var best = 0;
        for (var i = 1; i < found.Count; i++) if (Score(found[i]) > Score(found[best])) best = i;
        return best;
    }

    /// <summary>Parses LRCLIB search JSON; skips instrumentals and entries with no lyrics; drops duplicate lyric texts.</summary>
    public static IReadOnlyList<LyricCandidate> ParseSearch(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Array.Empty<LyricCandidate>();
        JsonNode? node;
        try { node = JsonNode.Parse(json); }
        catch (System.Text.Json.JsonException) { return Array.Empty<LyricCandidate>(); }
        if (node is not JsonArray arr) return Array.Empty<LyricCandidate>();

        var seen = new HashSet<string>();
        var list = new List<LyricCandidate>();
        foreach (var item in arr)
        {
            if (item is null) continue;
            var instrumental = item["instrumental"]?.GetValue<bool>() ?? false;
            var lyrics = item["plainLyrics"]?.GetValue<string>()?.Trim() ?? "";
            if (instrumental || lyrics.Length == 0) continue;
            if (!seen.Add(Search.FuzzyMatcher.Normalize(lyrics))) continue;     // same lyrics under another album
            list.Add(new LyricCandidate(
                item["trackName"]?.GetValue<string>() ?? item["name"]?.GetValue<string>() ?? "",
                item["artistName"]?.GetValue<string>() ?? "",
                item["albumName"]?.GetValue<string>() ?? "",
                (int)Math.Round(item["duration"]?.GetValue<double>() ?? 0),
                lyrics));
        }
        return list;
    }
}
