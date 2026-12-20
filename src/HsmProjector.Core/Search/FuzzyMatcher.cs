using System.Text;

namespace HsmProjector.Core.Search;

/// <summary>
/// Approximate substring matching (Sellers' algorithm) — the C# stand-in for Fuse.js.
/// Score is 0 (exact) → 1 (no match): best edit distance of the pattern anywhere
/// inside the text, divided by the pattern length.
/// </summary>
public static class FuzzyMatcher
{
    /// <summary>Lowercase, strip punctuation, collapse whitespace.</summary>
    public static string Normalize(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var sb = new StringBuilder(s.Length);
        var lastSpace = true;
        foreach (var c in s.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c)) { sb.Append(c); lastSpace = false; }
            else if (!lastSpace) { sb.Append(' '); lastSpace = true; }
        }
        return sb.ToString().Trim();
    }

    /// <summary>Best approximate occurrence of <paramref name="pattern"/> within <paramref name="text"/> (both pre-normalised).</summary>
    public static double Score(string pattern, string text)
    {
        if (pattern.Length == 0 || text.Length == 0) return 1;
        if (text.Contains(pattern, StringComparison.Ordinal)) return 0;

        var m = pattern.Length;
        var prev = new int[m + 1];
        var curr = new int[m + 1];
        for (var i = 0; i <= m; i++) prev[i] = i; // column for empty text prefix

        var best = prev[m];
        foreach (var tc in text)
        {
            curr[0] = 0; // match may start anywhere in text
            for (var i = 1; i <= m; i++)
            {
                var cost = pattern[i - 1] == tc ? 0 : 1;
                curr[i] = Math.Min(Math.Min(curr[i - 1] + 1, prev[i] + 1), prev[i - 1] + cost);
            }
            if (curr[m] < best) best = curr[m];
            (prev, curr) = (curr, prev);
        }
        return Math.Min(1.0, (double)best / m);
    }
}
