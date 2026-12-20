using System.Text.RegularExpressions;
using HsmProjector.Core.Bible;

namespace HsmProjector.Core.Voice;

/// <summary>
/// Converts spoken word-numbers to digits so ReferenceParser can match them.
/// "john three sixteen" → "john 3 16"; "romans eight twenty eight" → "romans 8 28".
/// Ordinals (first/second/third) are left alone. Port of normaliseVoiceText in voiceService.js.
/// </summary>
public static class VoiceTextNormalizer
{
    private static readonly (string Word, int Value)[] Tens =
    {
        ("twenty", 20), ("thirty", 30), ("forty", 40), ("fifty", 50),
        ("sixty", 60), ("seventy", 70), ("eighty", 80), ("ninety", 90),
    };

    private static readonly (string Word, int Value)[] Ones =
    {
        ("one", 1), ("two", 2), ("three", 3), ("four", 4), ("five", 5),
        ("six", 6), ("seven", 7), ("eight", 8), ("nine", 9),
    };

    private static readonly (string Word, int Value)[] Singles =
    {
        ("zero", 0), ("one", 1), ("two", 2), ("three", 3), ("four", 4), ("five", 5), ("six", 6),
        ("seven", 7), ("eight", 8), ("nine", 9), ("ten", 10), ("eleven", 11), ("twelve", 12),
        ("thirteen", 13), ("fourteen", 14), ("fifteen", 15), ("sixteen", 16), ("seventeen", 17),
        ("eighteen", 18), ("nineteen", 19), ("twenty", 20), ("thirty", 30), ("forty", 40),
        ("fifty", 50), ("sixty", 60), ("seventy", 70), ("eighty", 80), ("ninety", 90),
    };

    private static readonly (Regex Re, string Replacement)[] Compound =
        Tens.SelectMany(t => Ones.Select(o =>
            (new Regex($@"\b{t.Word}\s+{o.Word}\b", RegexOptions.CultureInvariant), (t.Value + o.Value).ToString())))
            .ToArray();

    private static readonly (Regex Re, string Replacement)[] Single =
        Singles.Select(s => (new Regex($@"\b{s.Word}\b", RegexOptions.CultureInvariant), s.Value.ToString())).ToArray();

    private const string OnesRe = "one|two|three|four|five|six|seven|eight|nine";
    private const string TeensRe = "ten|eleven|twelve|thirteen|fourteen|fifteen|sixteen|seventeen|eighteen|nineteen";
    private const string TensRe = "twenty|thirty|forty|fifty|sixty|seventy|eighty|ninety";

    // "one hundred and thirty nine" / "one hundred nineteen" / "one hundred" → digits.
    // Runs before the compound-tens pass so the tail is still words.
    private static readonly Regex Hundreds = new(
        $@"\b({OnesRe})\s+hundred(?:\s+(?:and\s+)?(?:({TensRe})(?:\s+({OnesRe}))?|({TeensRe})|({OnesRe})))?\b",
        RegexOptions.CultureInvariant);

    private static int Value(string w) =>
        Array.Find(Singles, s => s.Word == w).Value;

    private static string ReplaceHundreds(string t) => Hundreds.Replace(t, m =>
    {
        var total = Value(m.Groups[1].Value) * 100;
        if (m.Groups[2].Success) total += Value(m.Groups[2].Value);
        if (m.Groups[3].Success) total += Value(m.Groups[3].Value);
        if (m.Groups[4].Success) total += Value(m.Groups[4].Value);
        if (m.Groups[5].Success) total += Value(m.Groups[5].Value);
        return total.ToString();
    });

    // Speech engines hear the "to" in "verse four to seven" as the number two: "verse 4 2 7", "romans 8 28 2 30".
    // A range end that is larger than the verse before the stray "2" can only mean "to".
    private static readonly Regex VerseTwoEnd = new(@"\b(verses?\s+)(\d+)\s+2\s+(\d+)\b", RegexOptions.CultureInvariant);
    private static readonly Regex BareTwoEnd = new(@"\b(\d+)\s+(\d+)\s+2\s+(\d+)\b", RegexOptions.CultureInvariant);

    private static string FixRangeTo(string t)
    {
        t = VerseTwoEnd.Replace(t, m => int.Parse(m.Groups[3].Value) > int.Parse(m.Groups[2].Value)
            ? $"{m.Groups[1].Value}{m.Groups[2].Value} to {m.Groups[3].Value}" : m.Value);
        return BareTwoEnd.Replace(t, m => int.Parse(m.Groups[3].Value) > int.Parse(m.Groups[2].Value)
            ? $"{m.Groups[1].Value} {m.Groups[2].Value} to {m.Groups[3].Value}" : m.Value);
    }

    public static string Normalize(string text)
    {
        var t = ReplaceHundreds(text.ToLowerInvariant());
        foreach (var (re, rep) in Compound) t = re.Replace(t, rep);
        foreach (var (re, rep) in Single) t = re.Replace(t, rep);
        return FixRangeTo(t);
    }

    /// <summary>Normalise then parse every reference in the spoken text.</summary>
    public static IReadOnlyList<BibleRef> ParseSpoken(string text) =>
        ReferenceParser.ParseAll(Normalize(text));
}
