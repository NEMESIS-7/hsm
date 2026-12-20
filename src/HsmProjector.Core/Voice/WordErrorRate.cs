using HsmProjector.Core.Search;

namespace HsmProjector.Core.Voice;

public sealed record WerResult(int ReferenceWords, int Substitutions, int Deletions, int Insertions)
{
    public int Errors => Substitutions + Deletions + Insertions;
    /// <summary>Word error rate: errors ÷ words in the reference. 0 = perfect; can exceed 1 when there are many insertions.</summary>
    public double Rate => ReferenceWords == 0 ? (Insertions == 0 ? 0 : 1) : (double)Errors / ReferenceWords;
    public double Accuracy => Math.Max(0, 1 - Rate);
}

/// <summary>
/// How closely a transcript matches what was really said (the "reference"): the standard word error rate. Case and punctuation
/// are ignored and numbers are compared as spoken, so "John 3:16" and "john three sixteen" are not confused by formatting.
/// </summary>
public static class WordErrorRate
{
    public static string[] Words(string? text) =>
        FuzzyMatcher.Normalize(text).Split(' ', StringSplitOptions.RemoveEmptyEntries);

    public static WerResult Compute(string reference, string hypothesis)
    {
        var r = Words(reference);
        var h = Words(hypothesis);
        var d = new int[r.Length + 1, h.Length + 1];
        for (var i = 0; i <= r.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= h.Length; j++) d[0, j] = j;
        for (var i = 1; i <= r.Length; i++)
            for (var j = 1; j <= h.Length; j++)
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (r[i - 1] == h[j - 1] ? 0 : 1));

        // Walk back through the table to split the errors into substitutions / deletions / insertions.
        int sub = 0, del = 0, ins = 0, a = r.Length, b = h.Length;
        while (a > 0 || b > 0)
        {
            if (a > 0 && b > 0 && d[a, b] == d[a - 1, b - 1] + (r[a - 1] == h[b - 1] ? 0 : 1))
            {
                if (r[a - 1] != h[b - 1]) sub++;
                a--; b--;
            }
            else if (a > 0 && d[a, b] == d[a - 1, b] + 1) { del++; a--; }
            else { ins++; b--; }
        }
        return new WerResult(r.Length, sub, del, ins);
    }
}
