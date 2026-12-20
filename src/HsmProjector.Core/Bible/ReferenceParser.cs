using System.Text.RegularExpressions;

namespace HsmProjector.Core.Bible;

/// <summary>A parsed scripture reference. Book is the canonical key (e.g. "john", "1corinthians").</summary>
public sealed record BibleRef(string Book, int Chapter, int Verse, int? EndVerse = null);

/// <summary>
/// Parses Bible scripture references from typed or spoken text.
/// Port of src/lib/referenceParser.js — behaviour is intentionally identical.
/// </summary>
public static class ReferenceParser
{
    // ─── Word-number map ──────────────────────────────────────────────────────
    private static readonly Dictionary<string, int> WordNumbers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["zero"] = 0, ["one"] = 1, ["two"] = 2, ["three"] = 3, ["four"] = 4, ["five"] = 5,
        ["six"] = 6, ["seven"] = 7, ["eight"] = 8, ["nine"] = 9, ["ten"] = 10, ["eleven"] = 11,
        ["twelve"] = 12, ["thirteen"] = 13, ["fourteen"] = 14, ["fifteen"] = 15, ["sixteen"] = 16,
        ["seventeen"] = 17, ["eighteen"] = 18, ["nineteen"] = 19, ["twenty"] = 20, ["thirty"] = 30,
        ["forty"] = 40, ["fifty"] = 50, ["sixty"] = 60, ["seventy"] = 70, ["eighty"] = 80, ["ninety"] = 90,
        ["twenty-one"] = 21, ["twenty-two"] = 22, ["twenty-three"] = 23, ["twenty-four"] = 24,
        ["twenty-five"] = 25, ["twenty-six"] = 26, ["twenty-seven"] = 27, ["twenty-eight"] = 28,
        ["twenty-nine"] = 29, ["thirty-one"] = 31, ["thirty-two"] = 32, ["thirty-three"] = 33,
        ["thirty-four"] = 34, ["thirty-five"] = 35, ["thirty-six"] = 36, ["thirty-seven"] = 37,
        ["thirty-eight"] = 38, ["thirty-nine"] = 39, ["forty-one"] = 41, ["forty-two"] = 42,
        ["forty-three"] = 43, ["forty-four"] = 44, ["forty-five"] = 45, ["forty-six"] = 46,
        ["forty-seven"] = 47, ["forty-eight"] = 48, ["forty-nine"] = 49,
        ["one hundred"] = 100, ["one hundred and nineteen"] = 119,
    };

    // ─── Book alias map ───────────────────────────────────────────────────────
    private static readonly Dictionary<string, string> BookAliases = BuildBookAliases();

    private static Dictionary<string, string> BuildBookAliases()
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Add(string canonical, params string[] aliases)
        {
            foreach (var a in aliases) d[a] = canonical;
        }

        Add("genesis", "genesis", "gen", "ge");
        Add("exodus", "exodus", "exo", "ex");
        Add("leviticus", "leviticus", "lev", "le");
        Add("numbers", "numbers", "num", "nu");
        Add("deuteronomy", "deuteronomy", "deut", "dt");
        Add("joshua", "joshua", "josh", "jos");
        Add("judges", "judges", "judg", "jdg");
        Add("ruth", "ruth", "rut");
        Add("1samuel", "1samuel", "1sam", "1sa");
        Add("2samuel", "2samuel", "2sam", "2sa");
        Add("1kings", "1kings", "1kgs", "1ki");
        Add("2kings", "2kings", "2kgs", "2ki");
        Add("1chronicles", "1chronicles", "1chr", "1ch");
        Add("2chronicles", "2chronicles", "2chr", "2ch");
        Add("ezra", "ezra", "ezr");
        Add("nehemiah", "nehemiah", "neh");
        Add("esther", "esther", "est");
        Add("job", "job");
        Add("psalms", "psalms", "psalm", "psa", "ps");
        Add("proverbs", "proverbs", "prov", "pro", "prv");
        Add("ecclesiastes", "ecclesiastes", "eccl", "ecc");
        Add("songofsolomon", "songofsolomon", "song", "sos", "ss");
        Add("isaiah", "isaiah", "isa");
        Add("jeremiah", "jeremiah", "jer");
        Add("lamentations", "lamentations", "lam");
        Add("ezekiel", "ezekiel", "ezek", "eze");
        Add("daniel", "daniel", "dan");
        Add("hosea", "hosea", "hos");
        Add("joel", "joel", "joe");
        Add("amos", "amos", "amo");
        Add("obadiah", "obadiah", "oba", "ob");
        Add("jonah", "jonah", "jon");
        Add("micah", "micah", "mic");
        Add("nahum", "nahum", "nah");
        Add("habakkuk", "habakkuk", "hab");
        Add("zephaniah", "zephaniah", "zeph", "zep");
        Add("haggai", "haggai", "hag");
        Add("zechariah", "zechariah", "zech", "zec");
        Add("malachi", "malachi", "mal");
        Add("matthew", "matthew", "matt", "mat", "mt");
        Add("mark", "mark", "mrk", "mk");
        Add("luke", "luke", "luk", "lk");
        Add("john", "john", "joh", "jhn", "jn");
        Add("acts", "acts", "act");
        Add("romans", "romans", "rom", "ro");
        Add("1corinthians", "1corinthians", "1cor", "1co");
        Add("2corinthians", "2corinthians", "2cor", "2co");
        Add("galatians", "galatians", "gal");
        Add("ephesians", "ephesians", "eph");
        Add("philippians", "philippians", "phil", "php");
        Add("colossians", "colossians", "col");
        Add("1thessalonians", "1thessalonians", "1thess", "1th");
        Add("2thessalonians", "2thessalonians", "2thess", "2th");
        Add("1timothy", "1timothy", "1tim", "1ti");
        Add("2timothy", "2timothy", "2tim", "2ti");
        Add("titus", "titus", "tit");
        Add("philemon", "philemon", "phlm", "phm");
        Add("hebrews", "hebrews", "heb");
        Add("james", "james", "jas", "jms");
        Add("1peter", "1peter", "1pet", "1pe");
        Add("2peter", "2peter", "2pet", "2pe");
        Add("1john", "1john", "1joh", "1jn");
        Add("2john", "2john", "2joh", "2jn");
        Add("3john", "3john", "3joh", "3jn");
        Add("jude", "jude", "jud");
        Add("revelation", "revelation", "revelations", "rev", "re");
        return d;
    }

    // Regex alternation of all word numbers, longest first, hyphens as [-]
    private static readonly string WordNumAlternation = string.Join("|",
        WordNumbers.Keys.OrderByDescending(k => k.Length).Select(k => k.Replace("-", "[-]")));

    private static readonly string N = $"(?:[0-9]+|{WordNumAlternation})";
    private const RegexOptions Opts = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    // Optional end of a verse range: "-30", "– 30", " to 30", " through 30", " thru 30"
    private static readonly string RangeTail = $@"(?:\s*[-–]\s*|\s+(?:to|through|thru)\s+)({N})";

    private static readonly Regex PatA = new(
        $@"^\s+(?:chapter\s+)?({N})\s+(?:and\s+)?(?:verses?|v\.?)\s+({N})(?:{RangeTail})?", Opts);   // "chapter 8 and verse 28" too
    private static readonly Regex PatB = new($@"^\s+([0-9]+):([0-9]+)(?:{RangeTail})?", Opts);
    private static readonly Regex PatC = new(@"^\s+([0-9]+)\s+and\s+([0-9]+)", Opts);
    private static readonly Regex PatD = new(
        $@"^\s+({N})\s+({N})(?:{RangeTail})?", Opts);

    private sealed record AliasEntry(string Alias, string Canonical, Regex Pattern);

    private static readonly List<AliasEntry> SortedAliases = BuildSortedAliases();

    private static Regex AliasRegex(string alias) =>
        new($@"(?:^|(?<=[\s,;.!?])){Regex.Escape(alias)}(?=[\s,;.!?]|$)", Opts);

    private static List<AliasEntry> BuildSortedAliases()
    {
        var entries = new List<AliasEntry>();

        // Multi-word specials
        foreach (var (alias, canonical) in new[]
                 {
                     ("song of solomon", "songofsolomon"),
                     ("song of songs", "songofsolomon"),
                     ("song solomon", "songofsolomon"),        // speech engines often drop the "of"
                     ("songs of solomon", "songofsolomon"),
                 })
            entries.Add(new AliasEntry(alias, canonical, AliasRegex(alias)));

        // Numeric + ordinal prefixed books ("1 Corinthians", "First Corinthians")
        var prefixedRoots = new HashSet<string>();
        foreach (var key in BookAliases.Keys)
        {
            if (key.Length > 1 && key[0] is '1' or '2' or '3' && key.Length > 1)
                prefixedRoots.Add(key[1..]);
        }

        foreach (var root in prefixedRoots)
        {
            foreach (var (num, ord) in new[] { ("1", "first"), ("2", "second"), ("3", "third") })
            {
                if (!BookAliases.TryGetValue($"{num}{root}", out var canonical)) continue;
                var numAlias = $"{num} {root}";
                var ordAlias = $"{ord} {root}";
                entries.Add(new AliasEntry(numAlias, canonical, AliasRegex(numAlias)));
                entries.Add(new AliasEntry(ordAlias, canonical, AliasRegex(ordAlias)));
            }
        }

        // Single-token aliases (not number-prefixed)
        foreach (var (alias, canonical) in BookAliases)
        {
            if (alias.Contains(' ')) continue;
            if (alias[0] is '1' or '2' or '3') continue;
            entries.Add(new AliasEntry(alias, canonical, AliasRegex(alias)));
        }

        // Longest alias first so greedier matches win (stable for ties)
        return entries.OrderByDescending(e => e.Alias.Length).ToList();
    }

    // ─── Helpers ──────────────────────────────────────────────────────────────

    private static int? ParseNum(string? token)
    {
        if (token is null) return null;
        var t = token.Trim();
        if (t.Length > 0 && t.All(c => c is >= '0' and <= '9'))
            return int.TryParse(t, out var n) ? n : null;
        return WordNumbers.TryGetValue(t, out var w) ? w : null;
    }

    private static int? ParseInt(string s) => int.TryParse(s, out var n) ? n : null;

    private sealed record ChapterVerse(int Chapter, int Verse, int? EndVerse, int ConsumedLength);

    private static ChapterVerse? ParseChapterVerse(string after)
    {
        var mA = PatA.Match(after);
        if (mA.Success)
        {
            var ch = ParseNum(mA.Groups[1].Value);
            var vs = ParseNum(mA.Groups[2].Value);
            if (ch is null || vs is null) return null;
            return new ChapterVerse(ch.Value, vs.Value,
                mA.Groups[3].Success ? ParseNum(mA.Groups[3].Value) : null, mA.Length);
        }

        var mB = PatB.Match(after);
        if (mB.Success)
        {
            var ch = ParseInt(mB.Groups[1].Value);
            var vs = ParseInt(mB.Groups[2].Value);
            if (ch is null || vs is null) return null;
            return new ChapterVerse(ch.Value, vs.Value,
                mB.Groups[3].Success ? ParseNum(mB.Groups[3].Value) : null, mB.Length);
        }

        var mC = PatC.Match(after);
        if (mC.Success)
        {
            var ch = ParseInt(mC.Groups[1].Value);
            var vs = ParseInt(mC.Groups[2].Value);
            if (ch is null || vs is null) return null;
            return new ChapterVerse(ch.Value, vs.Value, null, mC.Length);
        }

        var mD = PatD.Match(after);
        if (mD.Success)
        {
            var ch = ParseNum(mD.Groups[1].Value);
            var vs = ParseNum(mD.Groups[2].Value);
            if (ch is not null && vs is not null)
                return new ChapterVerse(ch.Value, vs.Value,
                    mD.Groups[3].Success ? ParseNum(mD.Groups[3].Value) : null, mD.Length);
        }

        return null;
    }

    private static BibleRef? MakeRef(string book, int chapter, int verse, int? endVerse)
    {
        if (string.IsNullOrEmpty(book) || chapter < 1 || verse < 1) return null;
        // A "range" that does not run forward (e.g. "3 16 to 3") is just noise after a single verse.
        if (endVerse is { } e && e <= verse) endVerse = null;
        return new BibleRef(book, chapter, verse, endVerse);
    }

    /// <summary>Earliest valid reference at or after startIndex, or null.</summary>
    private static (BibleRef Ref, int EndIndex)? ExtractOne(string text, int startIndex)
    {
        var remaining = text[startIndex..];
        (BibleRef Ref, int EndIndex)? best = null;
        var bestIndex = int.MaxValue;

        foreach (var entry in SortedAliases)
        {
            var match = entry.Pattern.Match(remaining);
            if (!match.Success) continue;
            if (match.Index >= bestIndex) continue;

            var bookMatchEnd = match.Index + match.Length;
            var cv = ParseChapterVerse(remaining[bookMatchEnd..]);
            if (cv is null) continue;

            var r = MakeRef(entry.Canonical, cv.Chapter, cv.Verse, cv.EndVerse);
            if (r is null) continue;

            bestIndex = match.Index;
            best = (r, startIndex + bookMatchEnd + cv.ConsumedLength);
        }

        return best;
    }

    // ─── Public API ───────────────────────────────────────────────────────────

    /// <summary>All references found in the text (empty if none). Never throws.</summary>
    public static IReadOnlyList<BibleRef> ParseAll(string? text)
    {
        var results = new List<BibleRef>();
        if (string.IsNullOrWhiteSpace(text)) return results;
        var trimmed = text.Trim();

        var pos = 0;
        while (pos < trimmed.Length)
        {
            var hit = ExtractOne(trimmed, pos);
            if (hit is { } h)
            {
                results.Add(h.Ref);
                pos = h.EndIndex;
            }
            else
            {
                pos++;
            }
        }
        return results;
    }

    /// <summary>First reference found, or null.</summary>
    public static BibleRef? Parse(string? text)
    {
        var all = ParseAll(text);
        return all.Count > 0 ? all[0] : null;
    }
}
