namespace HsmProjector.Core.Bible;

/// <summary>
/// Speech recognisers confuse "fifteen/fifty", "fourteen/forty", "eight to nine/eighty nine".
/// When the heard verse does not exist in that chapter, try the likely intended alternatives and
/// keep the first one that does. Never touches a reference that is already valid, so a correctly
/// heard verse is never changed.
/// </summary>
public static class RefRepair
{
    // teen ↔ ty (acoustically close): 13↔30 … 19↔90
    private static IEnumerable<int> TeenTyAlternatives(int n)
    {
        if (n is >= 13 and <= 19) yield return (n - 10) * 10;           // sixteen → sixty
        if (n is 30 or 40 or 50 or 60 or 70 or 80 or 90) yield return n / 10 + 10; // sixty → sixteen
    }

    /// <summary>
    /// Returns a corrected reference, or the original if it is valid or cannot be improved.
    /// <paramref name="repaired"/> is true when the result differs from the input.
    /// </summary>
    public static BibleRef Repair(BibleRef r, BibleService bible, string? translation, out bool repaired)
    {
        repaired = false;
        bool Exists(int chapter, int verse) => bible.GetVerse(r.Book, chapter, verse, translation) is not null;

        // Already valid (single verse or range) → leave it alone.
        if (Exists(r.Chapter, r.Verse) && (r.EndVerse is not { } e0 || Exists(r.Chapter, e0))) return r;

        // 1. Verse mis-heard: teen/ty swap.
        foreach (var v in TeenTyAlternatives(r.Verse))
        {
            var cand = r with { Verse = v };
            if (Exists(cand.Chapter, v) && (cand.EndVerse is not { } e || (e > v && Exists(cand.Chapter, e))))
            { repaired = true; return cand; }
        }

        // 2. End of a range mis-heard the same way.
        if (r.EndVerse is { } end && Exists(r.Chapter, r.Verse))
        {
            foreach (var v in TeenTyAlternatives(end))
                if (v > r.Verse && Exists(r.Chapter, v)) { repaired = true; return r with { EndVerse = v }; }
            // an invalid end verse: fall back to the single verse
            repaired = true;
            return r with { EndVerse = null };
        }

        // 3. "eight to nine" heard as "eighty nine": a two-digit verse that is really a short range.
        if (r.EndVerse is null && r.Verse is >= 10 and <= 99)
        {
            var a = r.Verse / 10; var b = r.Verse % 10;
            if (b > a && Exists(r.Chapter, a) && Exists(r.Chapter, b))
            { repaired = true; return r with { Verse = a, EndVerse = b }; }
        }

        // 4. Chapter mis-heard (teen/ty).
        foreach (var c in TeenTyAlternatives(r.Chapter))
            if (Exists(c, r.Verse)) { repaired = true; return r with { Chapter = c }; }

        return r;
    }
}
