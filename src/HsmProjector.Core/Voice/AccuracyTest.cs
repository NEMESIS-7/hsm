using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using HsmProjector.Core.Bible;

namespace HsmProjector.Core.Voice;

public enum AccuracyOutcome
{
    /// <summary>Exactly the reference that was meant.</summary>
    Correct,
    /// <summary>Heard a bad number, but <see cref="RefRepair"/> fixed it to the right verse.</summary>
    Repaired,
    /// <summary>Right book, wrong chapter or verse.</summary>
    WrongVerse,
    /// <summary>Right start verse, but the end of the range is missing or different.</summary>
    PartialRange,
    /// <summary>A different book.</summary>
    WrongBook,
    /// <summary>No reference could be read from what was heard.</summary>
    NothingUnderstood,
}

public sealed record AccuracyResult(AccuracyOutcome Outcome, BibleRef? Got, string Heard)
{
    public bool IsHit => Outcome is AccuracyOutcome.Correct or AccuracyOutcome.Repaired;
}

/// <summary>One thing to read aloud in the accuracy test.</summary>
public sealed record AccuracyPrompt(BibleRef Expected, string Display);

/// <summary>Builds the list of references to read, and scores what the recogniser heard. Same chain as live detection.</summary>
public static class AccuracyTest
{
    // Books the small Vosk model can't hear, plus other hard cases, are always included.
    private static readonly (string Book, int C, int V, int? E)[] Pool =
    {
        ("john",3,16,null),("romans",8,28,null),("philippians",4,13,null),("psalms",23,1,null),("isaiah",40,31,null),
        ("jeremiah",29,11,null),("proverbs",3,5,6),("matthew",6,33,null),("joshua",1,9,null),("hebrews",11,1,null),
        ("ephesians",2,8,9),("galatians",5,22,23),("colossians",3,23,null),("1thessalonians",5,18,null),("2timothy",3,16,null),
        ("1corinthians",13,4,7),("habakkuk",2,3,null),("haggai",2,9,null),("zechariah",4,6,null),("malachi",3,10,null),
        ("psalms",119,105,null),("psalms",46,10,null),("psalms",91,1,2),("psalms",150,6,null),("genesis",1,1,null),
        ("exodus",14,14,null),("deuteronomy",31,6,null),("1john",1,9,null),("3john",1,2,null),("revelation",21,4,null),
        ("james",1,5,null),("acts",1,8,null),("luke",15,20,null),("mark",16,15,null),("nehemiah",8,10,null),
        ("lamentations",3,22,23),("2chronicles",7,14,null),("1samuel",17,47,null),("2kings",6,16,null),("ezekiel",37,5,null),
        ("daniel",3,17,null),("micah",6,8,null),("nahum",1,7,null),("zephaniah",3,17,null),("philemon",1,6,null),
        ("jude",1,24,null),("obadiah",1,15,null),("titus",2,11,null),("1peter",5,7,null),("2peter",3,9,null),
        ("songofsolomon",2,4,null),("ecclesiastes",3,1,null),("job",19,25,null),("ruth",1,16,null),("esther",4,14,null),
        ("judges",6,12,null),("leviticus",19,18,null),("numbers",6,24,26),("joel",2,28,null),("amos",5,24,null),
        ("jonah",2,2,null),("hosea",6,6,null),("romans",12,2,null),("galatians",2,20,null),("philippians",4,6,7),
        ("2corinthians",5,17,null),("1timothy",4,12,null),("hebrews",13,8,null),("2thessalonians",3,3,null),("colossians",1,15,null),
        ("1kings",18,21,null),("2samuel",22,3,null),("1chronicles",16,34,null),("ezra",7,10,null),("psalms",139,14,null),
    };

    private static readonly string[] MustInclude =
        { "philippians", "galatians", "colossians", "1thessalonians", "2thessalonians", "habakkuk", "haggai", "zechariah", "malachi", "3john" };

    /// <summary>A reproducible, varied list. Books the small model can't hear and range references are always included.</summary>
    public static IReadOnlyList<AccuracyPrompt> BuildPrompts(BibleService bible, int count = 50, int seed = 1)
    {
        var rng = new Random(seed);
        var must = Pool.Where(p => MustInclude.Contains(p.Book)).GroupBy(p => p.Book).Select(g => g.First()).ToList();
        var rest = Pool.Except(must).OrderBy(_ => rng.Next()).ToList();
        var picked = must.Concat(rest).Take(Math.Max(count, must.Count)).OrderBy(_ => rng.Next()).ToList();
        return picked.Select(p =>
        {
            var r = new BibleRef(p.Book, p.C, p.V, p.E);
            return new AccuracyPrompt(r, bible.FormatReference(p.Book, p.C, p.V, p.E));
        }).ToList();
    }

    /// <summary>Run <paramref name="heard"/> through the live chain (numbers → parser → repair) and compare with what was meant.</summary>
    public static AccuracyResult Score(BibleRef expected, string heard, BibleService? bible)
    {
        var refs = ReferenceParser.ParseAll(VoiceTextNormalizer.Normalize(heard ?? ""));
        if (refs.Count == 0) return new AccuracyResult(AccuracyOutcome.NothingUnderstood, null, heard ?? "");

        // Prefer the reference in the utterance that has the right book (a sentence might mention several).
        var parsed = refs.FirstOrDefault(r => r.Book == expected.Book) ?? refs[0];
        var repaired = false;
        var got = bible is null ? parsed : RefRepair.Repair(parsed, bible, null, out repaired);

        AccuracyOutcome outcome;
        if (got == expected) outcome = repaired ? AccuracyOutcome.Repaired : AccuracyOutcome.Correct;
        else if (got.Book != expected.Book) outcome = AccuracyOutcome.WrongBook;
        else if (got.Chapter == expected.Chapter && got.Verse == expected.Verse) outcome = AccuracyOutcome.PartialRange;
        else outcome = AccuracyOutcome.WrongVerse;
        return new AccuracyResult(outcome, got, heard ?? "");
    }

    public static string Format(BibleRef? r, BibleService? bible = null) =>
        r is null ? "(none)" : bible?.FormatReference(r.Book, r.Chapter, r.Verse, r.EndVerse)
                               ?? $"{r.Book} {r.Chapter}:{r.Verse}{(r.EndVerse is { } e ? "-" + e : "")}";
}

// ─── Saved session (written by the app's test window, replayed by VoiceBench) ──────────────────────

public sealed class AccuracyItem
{
    public int Index { get; set; }
    public string File { get; set; } = "";          // wav file name inside the session folder
    public string Expected { get; set; } = "";      // for display, e.g. "Romans 8:28"
    public string Book { get; set; } = "";
    public int Chapter { get; set; }
    public int Verse { get; set; }
    public int? EndVerse { get; set; }
    public string Heard { get; set; } = "";
    public string Got { get; set; } = "";
    public AccuracyOutcome Outcome { get; set; }
    public int RecognizeMs { get; set; }
    public bool Skipped { get; set; }

    [JsonIgnore] public BibleRef ExpectedRef => new(Book, Chapter, Verse, EndVerse);
}

public sealed class AccuracySession
{
    public string Created { get; set; } = DateTime.Now.ToString("s");
    public string Device { get; set; } = "";
    public string Engine { get; set; } = "";
    public string Model { get; set; } = "";
    public string Notes { get; set; } = "";
    public List<AccuracyItem> Items { get; set; } = new();

    private static readonly JsonSerializerOptions Opts = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public void Save(string folder)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "session.json"), JsonSerializer.Serialize(this, Opts));
    }

    public static AccuracySession Load(string folder) =>
        JsonSerializer.Deserialize<AccuracySession>(File.ReadAllText(Path.Combine(folder, "session.json")), Opts) ?? new();

    /// <summary>Plain-language summary: headline accuracy, how the misses split, and every miss.</summary>
    public string Summarize()
    {
        var scored = Items.Where(i => !i.Skipped).ToList();
        if (scored.Count == 0) return "Nothing was recorded.";
        var hits = scored.Count(i => i.Outcome is AccuracyOutcome.Correct or AccuracyOutcome.Repaired);
        var sb = new StringBuilder();
        sb.AppendLine($"{hits} of {scored.Count} references understood correctly ({100.0 * hits / scored.Count:0}%).");
        foreach (var g in scored.GroupBy(i => i.Outcome).OrderBy(g => g.Key))
            sb.AppendLine($"  {Label(g.Key),-28}{g.Count(),3}");
        var avg = scored.Where(i => i.RecognizeMs > 0).Select(i => i.RecognizeMs).DefaultIfEmpty(0).Average();
        if (avg > 0) sb.AppendLine($"Average time to read a recording: {avg:0} ms");
        var misses = scored.Where(i => i.Outcome is not (AccuracyOutcome.Correct or AccuracyOutcome.Repaired)).ToList();
        if (misses.Count > 0)
        {
            sb.AppendLine().AppendLine("Misses (meant → understood, what the engine heard):");
            foreach (var m in misses) sb.AppendLine($"  {m.Expected} → {(m.Got.Length == 0 ? "(none)" : m.Got)}   “{m.Heard}”");
        }
        return sb.ToString().TrimEnd();
    }

    public static string Label(AccuracyOutcome o) => o switch
    {
        AccuracyOutcome.Correct => "Correct",
        AccuracyOutcome.Repaired => "Correct after repair",
        AccuracyOutcome.WrongVerse => "Right book, wrong verse",
        AccuracyOutcome.PartialRange => "Range end missed",
        AccuracyOutcome.WrongBook => "Wrong book",
        _ => "Nothing understood",
    };
}
