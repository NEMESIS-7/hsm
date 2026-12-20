using HsmProjector.Core.Bible;
using HsmProjector.Core.Search;
using HsmProjector.Core.Services;

namespace HsmProjector.Core.Voice;

/// <summary>
/// Offline "which verse is the preacher quoting?" over the full Bible text (all ~31,000 verses), so
/// detection is not limited to the ~350 curated phrases.
///
/// It matches runs of three consecutive words (trigrams). A trigram that occurs in only one or two
/// verses ("thoughts of peace") is strong evidence; a common one ("and the lord") is nearly worthless, so
/// each is weighted by rarity (IDF). Confidence grows with the total weight of the trigrams the transcript
/// shares with a verse, so a partial quote of a long verse and a quote buried in a sermon sentence both
/// work, while ordinary speech that happens to share a few common words scores near zero.
/// </summary>
public sealed class BibleTextIndex
{
    private sealed class Verse
    {
        public string Reference = "";
        public int Trigrams;
    }

    private readonly List<Verse> _verses = new();
    private readonly Dictionary<string, List<int>> _postings = new();
    private double _n;

    /// <summary>Evidence (sum of trigram IDF) at which confidence reaches ~63%.</summary>
    private const double EvidenceScale = 25.0;

    public int Count => _verses.Count;

    public static string[] Tokenize(string? text) =>
        FuzzyMatcher.Normalize(text).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Stem).ToArray();

    // Cheap suffix stripping so "loved/loves/loveth" and "strengtheneth/strengthens" line up.
    private static string Stem(string w)
    {
        foreach (var suf in new[] { "eth", "est", "ing", "ed", "es", "s", "d" })
            if (w.Length > suf.Length + 3 && w.EndsWith(suf, StringComparison.Ordinal)) return w[..^suf.Length];
        return w;
    }

    private static IEnumerable<string> Trigrams(string[] t)
    {
        for (var i = 0; i + 2 < t.Length; i++) yield return t[i] + " " + t[i + 1] + " " + t[i + 2];
    }

    public void Build(BibleService bible, string? translation = null)
    {
        _verses.Clear(); _postings.Clear();
        foreach (var (book, ch, v, text) in bible.EnumerateVerses(translation))
        {
            var grams = Trigrams(Tokenize(text)).Distinct().ToList();
            if (grams.Count == 0) continue;
            var id = _verses.Count;
            _verses.Add(new Verse { Reference = bible.FormatReference(book, ch, v), Trigrams = grams.Count });
            foreach (var g in grams)
            {
                if (!_postings.TryGetValue(g, out var list)) _postings[g] = list = new();
                list.Add(id);
            }
        }
        _n = _verses.Count;
    }

    private double Idf(int docFreq) => Math.Log(1 + _n / docFreq);

    /// <summary>Best-matching verses for the transcript, most confident first.</summary>
    public IReadOnlyList<SemanticResult> Match(string? transcript, int limit = 3, double minConfidence = 0.6)
    {
        if (_verses.Count == 0) return Array.Empty<SemanticResult>();
        var grams = Trigrams(Tokenize(transcript)).Distinct().ToList();
        if (grams.Count == 0) return Array.Empty<SemanticResult>();

        var evidence = new Dictionary<int, double>();
        foreach (var g in grams)
        {
            if (!_postings.TryGetValue(g, out var list)) continue;
            var w = Idf(list.Count);
            foreach (var id in list) evidence[id] = evidence.GetValueOrDefault(id) + w;
        }

        return evidence
            .Select(kv => (Verse: _verses[kv.Key], Conf: 1 - Math.Exp(-kv.Value / EvidenceScale)))
            .Where(x => x.Conf >= minConfidence)
            .GroupBy(x => x.Verse.Reference).Select(g => g.OrderByDescending(x => x.Conf).First())
            .OrderByDescending(x => x.Conf)
            .Take(limit)
            .Select(x => new SemanticResult(x.Verse.Reference, Math.Round(Math.Min(x.Conf, 0.99), 2), Methods.SemanticLocal))
            .ToList();
    }
}
