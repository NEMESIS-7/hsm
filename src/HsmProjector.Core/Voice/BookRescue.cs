using System.Text;
using HsmProjector.Core.Bible;

namespace HsmProjector.Core.Voice;

/// <summary>
/// Fallback for books the Bible-grammar recogniser cannot hear (the small Vosk model has no
/// "Philippians", "Galatians", …). A second, free-vocabulary pass hears *something* that sounds like
/// the book ("philippines", "gala tions", "the salon ians"); this maps it back by sound.
/// A candidate only counts when a number follows it ("… 4 13"), so ordinary speech is left alone.
/// </summary>
public static class BookRescue
{
    /// <summary>Spoken form of every book the grammar model is known to miss.</summary>
    public static readonly IReadOnlyList<string> WeakBooks = new[]
    {
        "philippians", "galatians", "colossians", "thessalonians", "habakkuk", "haggai", "zechariah", "malachi",
    };

    private static readonly (string Name, string Key)[] Targets =
        WeakBooks.Select(b => (b, Skeleton(b))).ToArray();

    /// <summary>Consonant skeleton: spelling variants that sound alike collapse to the same key.</summary>
    public static string Skeleton(string word)
    {
        var s = new string(word.ToLowerInvariant().Where(char.IsLetter).ToArray());
        s = s.Replace("ph", "f").Replace("ck", "k").Replace("ch", "k").Replace("th", "t").Replace("sh", "s")
             .Replace("ce", "se").Replace("ci", "si").Replace("cy", "sy")
             .Replace('c', 'k').Replace('q', 'k').Replace('z', 's').Replace('v', 'b').Replace("x", "ks");
        var sb = new StringBuilder();
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            var skip = i > 0 && "aeiouyhw".Contains(c);
            if (skip) continue;
            if (sb.Length > 0 && sb[^1] == c) continue;
            sb.Append(c);
        }
        return sb.ToString();
    }

    private static int Distance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
            for (var j = 1; j <= b.Length; j++)
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1),
                                   d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
        return d[a.Length, b.Length];
    }

    private static string? MatchBook(string joined)
    {
        if (joined.Length < 4) return null;
        var key = Skeleton(joined);
        foreach (var (name, targetKey) in Targets)
        {
            if (joined.Length < name.Length * 0.6 || joined.Length > name.Length * 1.7) continue;
            var allowed = targetKey.Length >= 5 ? 1 : 0;
            if (Distance(key, targetKey) <= allowed) return name;
        }
        return null;
    }

    private static bool IsNumber(string token) => token.Length > 0 && token.All(char.IsDigit);

    /// <summary>
    /// Replace sound-alike words with the real book name. <paramref name="normalized"/> must already have
    /// spoken numbers turned into digits (<see cref="VoiceTextNormalizer.Normalize"/>).
    /// </summary>
    public static string Rewrite(string normalized, out IReadOnlyList<string> rescued)
    {
        var found = new List<string>();
        var tokens = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var output = new List<string>();
        var i = 0;
        while (i < tokens.Length)
        {
            string? hit = null;
            var used = 0;
            for (var len = Math.Min(4, tokens.Length - i); len >= 1 && hit is null; len--)
            {
                var next = i + len;
                if (next >= tokens.Length) continue;
                var after = tokens[next];
                if (!IsNumber(after) && after != "chapter") continue;     // a number must follow
                var window = tokens.Skip(i).Take(len).ToArray();
                if (!window.All(t => t.All(char.IsLetter))) continue;      // words only, no digits
                hit = MatchBook(string.Concat(window));
                used = len;
            }
            if (hit is null) { output.Add(tokens[i]); i++; continue; }
            output.Add(hit);
            found.Add(hit);
            i += used;
        }
        rescued = found;
        return string.Join(' ', output);
    }

    /// <summary>
    /// Combine the Bible-grammar transcript with the free-vocabulary transcript of the same utterance.
    /// Uses the free text only when it contains a rescued book that forms a real reference.
    /// </summary>
    public static string Merge(string grammarText, string freeText)
    {
        if (string.IsNullOrWhiteSpace(freeText)) return grammarText;
        var rewritten = Rewrite(VoiceTextNormalizer.Normalize(freeText), out var rescued);
        if (rescued.Count == 0) return grammarText;
        var refs = ReferenceParser.ParseAll(rewritten);
        var ok = refs.Any(r => rescued.Any(b => r.Book.EndsWith(b, StringComparison.Ordinal)));
        return ok ? rewritten : grammarText;
    }
}
