using System.Text.Json;

namespace HsmProjector.Core.Bible;

public sealed record VerseResult(string Reference, string Text, string Translation);

public sealed record VerseLine(int Verse, string Text);

public sealed record VerseRangeResult(string Reference, string Text, IReadOnlyList<VerseLine> Verses, string Translation);

public sealed record ChapterResult(string Reference, IReadOnlyDictionary<int, string> Verses, string Translation);

/// <summary>
/// Multi-translation Bible lookups. Port of src/services/BibleService.js.
/// All lookups return null on invalid input — they never throw.
/// </summary>
public sealed class BibleService
{
    // translation → book → chapter → verse → text
    private readonly Dictionary<string, Dictionary<string, Dictionary<int, SortedDictionary<int, string>>>> _translations = new();
    private string? _defaultTranslation;

    private static readonly Dictionary<string, string> BookDisplay = new()
    {
        ["genesis"] = "Genesis", ["exodus"] = "Exodus", ["leviticus"] = "Leviticus",
        ["numbers"] = "Numbers", ["deuteronomy"] = "Deuteronomy", ["joshua"] = "Joshua",
        ["judges"] = "Judges", ["ruth"] = "Ruth",
        ["1samuel"] = "1 Samuel", ["2samuel"] = "2 Samuel",
        ["1kings"] = "1 Kings", ["2kings"] = "2 Kings",
        ["1chronicles"] = "1 Chronicles", ["2chronicles"] = "2 Chronicles",
        ["ezra"] = "Ezra", ["nehemiah"] = "Nehemiah", ["esther"] = "Esther", ["job"] = "Job",
        ["psalms"] = "Psalm", ["proverbs"] = "Proverbs", ["ecclesiastes"] = "Ecclesiastes",
        ["songofsolomon"] = "Song of Solomon",
        ["isaiah"] = "Isaiah", ["jeremiah"] = "Jeremiah", ["lamentations"] = "Lamentations",
        ["ezekiel"] = "Ezekiel", ["daniel"] = "Daniel", ["hosea"] = "Hosea", ["joel"] = "Joel",
        ["amos"] = "Amos", ["obadiah"] = "Obadiah", ["jonah"] = "Jonah", ["micah"] = "Micah",
        ["nahum"] = "Nahum", ["habakkuk"] = "Habakkuk", ["zephaniah"] = "Zephaniah",
        ["haggai"] = "Haggai", ["zechariah"] = "Zechariah", ["malachi"] = "Malachi",
        ["matthew"] = "Matthew", ["mark"] = "Mark", ["luke"] = "Luke", ["john"] = "John",
        ["acts"] = "Acts", ["romans"] = "Romans",
        ["1corinthians"] = "1 Corinthians", ["2corinthians"] = "2 Corinthians",
        ["galatians"] = "Galatians", ["ephesians"] = "Ephesians",
        ["philippians"] = "Philippians", ["colossians"] = "Colossians",
        ["1thessalonians"] = "1 Thessalonians", ["2thessalonians"] = "2 Thessalonians",
        ["1timothy"] = "1 Timothy", ["2timothy"] = "2 Timothy",
        ["titus"] = "Titus", ["philemon"] = "Philemon", ["hebrews"] = "Hebrews",
        ["james"] = "James",
        ["1peter"] = "1 Peter", ["2peter"] = "2 Peter",
        ["1john"] = "1 John", ["2john"] = "2 John", ["3john"] = "3 John",
        ["jude"] = "Jude", ["revelation"] = "Revelation",
    };

    // ─── Translation management ───────────────────────────────────────────────

    /// <summary>Load a translation from nested data: book → chapter → verse → text.</summary>
    public void LoadTranslation(string? key, IReadOnlyDictionary<string, Dictionary<string, Dictionary<string, string>>>? data)
    {
        if (string.IsNullOrWhiteSpace(key) || data is null) return;

        var books = new Dictionary<string, Dictionary<int, SortedDictionary<int, string>>>();
        foreach (var (book, chapters) in data)
        {
            var chDict = new Dictionary<int, SortedDictionary<int, string>>();
            foreach (var (ch, verses) in chapters)
            {
                if (!int.TryParse(ch, out var chNum)) continue;
                var vDict = new SortedDictionary<int, string>();
                foreach (var (v, text) in verses)
                    if (int.TryParse(v, out var vNum)) vDict[vNum] = text;
                chDict[chNum] = vDict;
            }
            books[book.ToLowerInvariant()] = chDict;
        }

        var lower = key.ToLowerInvariant();
        _translations[lower] = books;
        _defaultTranslation ??= lower; // first loaded becomes default
    }

    /// <summary>Load a translation from a JSON file shaped { book: { chapter: { verse: text } } }.</summary>
    public void LoadTranslationFromFile(string key, string path)
    {
        using var stream = File.OpenRead(path);
        var data = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, Dictionary<string, string>>>>(stream);
        LoadTranslation(key, data);
    }

    /// <summary>Every verse of a translation (for building search indexes).</summary>
    public IEnumerable<(string Book, int Chapter, int Verse, string Text)> EnumerateVerses(string? translation = null)
    {
        var key = (translation ?? _defaultTranslation)?.ToLowerInvariant();
        if (key is null || !_translations.TryGetValue(key, out var books)) yield break;
        foreach (var (book, chapters) in books)
            foreach (var (ch, verses) in chapters)
                foreach (var (v, text) in verses)
                    yield return (book, ch, v, text);
    }

    public bool HasTranslation(string? key) =>
        !string.IsNullOrEmpty(key) && _translations.ContainsKey(key.ToLowerInvariant());

    public IReadOnlyList<string> ListTranslations() => _translations.Keys.ToList();

    public void SetDefaultTranslation(string? key)
    {
        if (HasTranslation(key)) _defaultTranslation = key!.ToLowerInvariant();
    }

    // ─── Lookups ──────────────────────────────────────────────────────────────

    public VerseResult? GetVerse(string? book, int chapter, int verse, string? translation = null)
    {
        if (string.IsNullOrEmpty(book) || chapter < 1 || verse < 1) return null;
        var chapterData = FindChapter(book, chapter, translation, out var key);
        if (chapterData is null || key is null) return null;
        if (!chapterData.TryGetValue(verse, out var text)) return null;
        return new VerseResult(FormatReference(book, chapter, verse), text, key);
    }

    public VerseRangeResult? GetVerseRange(string? book, int chapter, int startVerse, int endVerse, string? translation = null)
    {
        if (string.IsNullOrEmpty(book) || chapter < 1 || startVerse < 1 || endVerse < startVerse) return null;
        var chapterData = FindChapter(book, chapter, translation, out var key);
        if (chapterData is null || key is null) return null;

        var collected = new List<VerseLine>();
        for (var v = startVerse; v <= endVerse; v++)
            if (chapterData.TryGetValue(v, out var text)) collected.Add(new VerseLine(v, text));

        if (collected.Count == 0) return null;

        var actualStart = collected[0].Verse;
        var actualEnd = collected[^1].Verse;
        var reference = actualStart == actualEnd
            ? FormatReference(book, chapter, actualStart)
            : FormatReference(book, chapter, actualStart, actualEnd);

        return new VerseRangeResult(reference, string.Join(" ", collected.Select(c => c.Text)), collected, key);
    }

    public ChapterResult? GetChapter(string? book, int chapter, string? translation = null)
    {
        if (string.IsNullOrEmpty(book) || chapter < 1) return null;
        var chapterData = FindChapter(book, chapter, translation, out var key);
        if (chapterData is null || key is null || chapterData.Count == 0) return null;

        var displayName = BookDisplay.GetValueOrDefault(book.ToLowerInvariant(), book);
        return new ChapterResult($"{displayName} {chapter}", chapterData, key);
    }

    /// <summary>
    /// Look up a parsed reference. Returns a single verse (as a one-verse result)
    /// or a range; both are normalised to <see cref="VerseRangeResult"/>.
    /// </summary>
    public VerseRangeResult? GetByRef(BibleRef? r, string? translation = null)
    {
        if (r is null) return null;
        if (r.EndVerse is { } end)
            return GetVerseRange(r.Book, r.Chapter, r.Verse, end, translation);

        var v = GetVerse(r.Book, r.Chapter, r.Verse, translation);
        return v is null
            ? null
            : new VerseRangeResult(v.Reference, v.Text, new[] { new VerseLine(r.Verse, v.Text) }, v.Translation);
    }

    /// <summary>
    /// Look up free-form text such as "John 3:16" or "Psalm 23" (chapter only → verse 1).
    /// </summary>
    public VerseRangeResult? Lookup(string? query, string? translation = null)
    {
        if (string.IsNullOrWhiteSpace(query)) return null;
        var r = ReferenceParser.Parse(query);
        if (r is null)
        {
            var m = System.Text.RegularExpressions.Regex.Match(query.Trim(), @"^(.+?)\s+([0-9]+)$");
            if (m.Success) r = ReferenceParser.Parse($"{m.Groups[1].Value} {m.Groups[2].Value}:1");
        }
        return GetByRef(r, translation);
    }

    // ─── Formatting ───────────────────────────────────────────────────────────

    public string FormatReference(string? book, int chapter, int verse, int? endVerse = null)
    {
        var display = book is null ? "" : BookDisplay.GetValueOrDefault(book.ToLowerInvariant(), book);
        var baseRef = $"{display} {chapter}:{verse}";
        return endVerse is { } e && e != verse ? $"{baseRef}-{e}" : baseRef;
    }

    // ─── Internals ────────────────────────────────────────────────────────────

    private string? ResolveTranslation(string? key)
    {
        if (!string.IsNullOrEmpty(key))
        {
            var lower = key.ToLowerInvariant();
            return _translations.ContainsKey(lower) ? lower : null;
        }
        return _defaultTranslation;
    }

    private SortedDictionary<int, string>? FindChapter(string book, int chapter, string? translation, out string? key)
    {
        key = ResolveTranslation(translation);
        if (key is null) return null;
        return _translations[key].TryGetValue(book.ToLowerInvariant(), out var chapters)
               && chapters.TryGetValue(chapter, out var data)
            ? data
            : null;
    }
}
