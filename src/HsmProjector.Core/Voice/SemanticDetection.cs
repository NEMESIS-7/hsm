using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using HsmProjector.Core.Search;
using HsmProjector.Core.Services;
using HsmProjector.Core.Storage;

namespace HsmProjector.Core.Voice;

public sealed record PhraseEntry(string Phrase, string Reference);

public sealed record SemanticResult(string Reference, double Confidence, string Method);

/// <summary>Offline verse-phrase matcher over data/verse-phrases.json. Port of localPhraseIndex.js.</summary>
public sealed class LocalPhraseIndex
{
    private const double MinConfidence = 0.55;
    private List<(PhraseEntry Entry, string Normalized)> _phrases = new();

    public int Count => _phrases.Count;

    public void Load(IEnumerable<PhraseEntry> phrases) =>
        _phrases = phrases.Where(p => !string.IsNullOrWhiteSpace(p.Phrase))
            .Select(p => (p, FuzzyMatcher.Normalize(p.Phrase))).ToList();

    public void LoadFromFile(string path)
    {
        if (!File.Exists(path)) return;
        using var stream = File.OpenRead(path);
        var list = JsonSerializer.Deserialize<List<PhraseEntry>>(stream, Json.Options) ?? new();
        Load(list);
    }

    /// <summary>Best known phrase that appears (approximately) inside the transcript.</summary>
    public IReadOnlyList<SemanticResult> MatchAll(string? text, int limit = 5)
    {
        var t = FuzzyMatcher.Normalize(text);
        if (t.Length == 0 || _phrases.Count == 0) return Array.Empty<SemanticResult>();

        return _phrases
            .Where(p => p.Normalized.Length >= 8)
            .Select(p => (p.Entry, Confidence: 1 - FuzzyMatcher.Score(p.Normalized, t)))
            .Where(x => x.Confidence >= MinConfidence)
            .GroupBy(x => x.Entry.Reference)
            .Select(g => g.OrderByDescending(x => x.Confidence).First())
            .OrderByDescending(x => x.Confidence)
            .Take(limit)
            .Select(x => new SemanticResult(x.Entry.Reference, Math.Round(x.Confidence, 2), Methods.SemanticLocal))
            .ToList();
    }

    public SemanticResult? Match(string? text) => MatchAll(text, 1).FirstOrDefault();
}

/// <summary>
/// Verse detection from paraphrased speech. Online: Claude API (haiku). Offline / no key /
/// rate-limited / failure: LocalPhraseIndex. Port of SemanticDetectionService.js.
/// </summary>
public sealed class SemanticDetectionService
{
    private const string ApiUrl = "https://api.anthropic.com/v1/messages";
    private const string Model = "claude-haiku-4-5";
    private const int MinIntervalMs = 2500;

    private const string SystemPrompt = """
        You are a Bible verse reference detector for a church presentation software.
        Analyse the provided sermon speech transcript and detect if it contains a Bible verse quotation or paraphrase.

        Respond ONLY with valid JSON — no markdown, no explanation, nothing else.

        If a verse is detected:
        {"detected":true,"reference":"Book Chapter:Verse","confidence":0.0}

        If no verse detected:
        {"detected":false}

        Rules:
        - confidence is 0.0 to 1.0 (1.0 = exact quote, 0.75+ = clear paraphrase)
        - reference must be a valid Bible reference like "John 3:16" or "Psalm 23:1"
        - Only report confidence >= 0.75
        - If multiple verses, report the most prominent one
        """;

    private readonly HttpClient _http;
    private readonly LocalPhraseIndex _local;
    private long _lastCallTicks;

    /// <summary>Full-Bible quote index for the offline path. Optional; set once it has been built.</summary>
    public BibleTextIndex? TextIndex { get; set; }

    public SemanticDetectionService(LocalPhraseIndex local, HttpClient? http = null)
    {
        _local = local;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
    }

    public async Task<SemanticResult?> DetectAsync(string? text, AppSettings settings, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        if (words < settings.SemanticDetection.MinWordsBeforeCheck) return null;

        var threshold = settings.SemanticDetection.ConfidenceThreshold;
        var apiKey = settings.Anthropic.ApiKey;

        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            var now = Environment.TickCount64;
            if (now - Interlocked.Read(ref _lastCallTicks) >= MinIntervalMs)
            {
                Interlocked.Exchange(ref _lastCallTicks, now);
                try
                {
                    var ai = await CallClaudeAsync(text, apiKey, threshold, ct);
                    if (ai is not null) return ai;
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
                {
                    System.Diagnostics.Debug.WriteLine($"[Semantic] Claude API failed, using offline: {ex.Message}");
                }
            }
        }

        // Offline: curated phrases (handle paraphrase-ish famous lines) and the full-Bible quote index.
        var best = new[] { _local.Match(text), TextIndex?.Match(text, 1, threshold).FirstOrDefault() }
            .Where(r => r is not null).OrderByDescending(r => r!.Confidence).FirstOrDefault();
        return best is not null && best.Confidence >= threshold ? best : null;
    }

    private async Task<SemanticResult?> CallClaudeAsync(string text, string apiKey, double threshold, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["model"] = Model,
            ["max_tokens"] = 128,
            ["system"] = SystemPrompt,
            ["messages"] = new JsonArray(new JsonObject
            {
                ["role"] = "user",
                ["content"] = $"Sermon transcript:\n\"{text}\"",
            }),
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, ApiUrl) { Content = JsonContent.Create(body) };
        req.Headers.Add("x-api-key", apiKey);
        req.Headers.Add("anthropic-version", "2023-06-01");

        using var resp = await _http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        var json = await resp.Content.ReadFromJsonAsync<JsonNode>(cancellationToken: ct);
        var raw = json?["content"]?[0]?["text"]?.GetValue<string>()?.Trim();
        return ParseClaudeReply(raw, threshold);
    }

    /// <summary>Parses the model's JSON reply (tolerating markdown fences). Null if no verse / below threshold.</summary>
    public static SemanticResult? ParseClaudeReply(string? raw, double threshold)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var cleaned = Regex.Replace(Regex.Replace(raw, @"^```[a-z]*\n?", "", RegexOptions.IgnoreCase), @"\n?```$", "").Trim();

        JsonNode? node;
        try { node = JsonNode.Parse(cleaned); }
        catch (JsonException) { return null; }

        if (node?["detected"]?.GetValue<bool>() != true) return null;
        var reference = node["reference"]?.GetValue<string>();
        var confidence = node["confidence"]?.GetValue<double>() ?? 0;
        if (string.IsNullOrWhiteSpace(reference) || confidence < threshold) return null;
        return new SemanticResult(reference, confidence, Methods.SemanticAi);
    }
}

/// <summary>
/// Debounced transcript accumulator: after silence following a final transcript, flushes the
/// accumulated text if it has enough words. Port of semanticBuffer.js.
/// </summary>
public sealed class SemanticBuffer : IDisposable
{
    private readonly int _debounceMs;
    private readonly int _minWords;
    private readonly Action<string> _onFlush;
    private readonly List<string> _segments = new();
    private readonly object _lock = new();
    private string _partial = "";
    private Timer? _timer;

    public SemanticBuffer(Action<string> onFlush, int debounceMs = 2500, int minWords = 8)
    {
        _onFlush = onFlush;
        _debounceMs = debounceMs;
        _minWords = minWords;
    }

    public void Append(string? text, bool isFinal)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        lock (_lock)
        {
            if (isFinal)
            {
                _segments.Add(text.Trim());
                _partial = "";
                _timer?.Dispose();
                _timer = new Timer(_ => DoFlush(), null, _debounceMs, Timeout.Infinite);
            }
            else _partial = text.Trim();
        }
    }

    public string GetText()
    {
        lock (_lock) return GetTextUnlocked();
    }

    private string GetTextUnlocked() =>
        string.Join(" ", _partial.Length > 0 ? _segments.Append(_partial) : _segments);

    public int WordCount => GetText().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    public void Clear()
    {
        lock (_lock) ClearUnlocked();
    }

    private void ClearUnlocked()
    {
        _segments.Clear();
        _partial = "";
        _timer?.Dispose();
        _timer = null;
    }

    public void Flush() => DoFlush();

    private void DoFlush()
    {
        string snapshot;
        lock (_lock)
        {
            _timer?.Dispose();
            _timer = null;
            snapshot = GetTextUnlocked();
            if (snapshot.Length == 0 ||
                snapshot.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length < _minWords) return;
            ClearUnlocked();
        }
        _onFlush(snapshot);
    }

    public void Dispose() => Clear();
}
