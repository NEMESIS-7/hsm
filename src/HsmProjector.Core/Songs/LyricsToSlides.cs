using System.Text.RegularExpressions;
using HsmProjector.Core.Search;

namespace HsmProjector.Core.Songs;

/// <summary>
/// Turns plain lyrics (stanzas separated by blank lines, no section names) into the editor's
/// "[Verse 1] … [Chorus] …" text, which <c>SongService.ParseLyrics</c> then splits into slides.
/// A stanza that occurs more than once is the Chorus; the rest are numbered verses.
/// A stanza longer than <c>maxLines</c> is split into even parts (separated by a blank line = separate slides).
/// </summary>
public static class LyricsToSlides
{
    public const int DefaultMaxLines = 4;

    public static string Build(string? plain, int maxLines = DefaultMaxLines)
    {
        if (string.IsNullOrWhiteSpace(plain)) return "";
        maxLines = Math.Max(1, maxLines);

        var stanzas = Regex.Split(plain.Replace("\r\n", "\n").Trim(), @"\n\s*\n")
            .Select(Clean).Where(s => s.Count > 0).ToList();
        if (stanzas.Count == 0) return "";

        var keys = stanzas.Select(s => FuzzyMatcher.Normalize(string.Join(' ', s))).ToList();
        // The chorus is the repeated stanza that occurs most often (ties → the first one).
        var chorusKey = keys.GroupBy(k => k).Where(g => g.Count() > 1 && g.Key.Length > 0)
            .OrderByDescending(g => g.Count()).ThenBy(g => keys.IndexOf(g.Key))
            .Select(g => g.Key).FirstOrDefault();

        var sections = new List<string>();
        var verse = 0;
        for (var i = 0; i < stanzas.Count; i++)
        {
            var label = chorusKey is not null && keys[i] == chorusKey ? "Chorus" : $"Verse {++verse}";
            sections.Add($"[{label}]\n{string.Join("\n\n", Split(stanzas[i], maxLines).Select(p => string.Join("\n", p)))}");
        }
        return string.Join("\n\n", sections);
    }

    /// <summary>Drops section tags like "[Chorus]" and "(x2)" credits lines, trims each line.</summary>
    private static List<string> Clean(string stanza) =>
        stanza.Split('\n').Select(l => l.Trim())
            .Where(l => l.Length > 0 && !Regex.IsMatch(l, @"^\[[^\]]*\]$"))
            .ToList();

    private static IEnumerable<List<string>> Split(List<string> lines, int maxLines)
    {
        if (lines.Count <= maxLines) { yield return lines; yield break; }
        var parts = (int)Math.Ceiling(lines.Count / (double)maxLines);
        var size = (int)Math.Ceiling(lines.Count / (double)parts);
        for (var i = 0; i < lines.Count; i += size) yield return lines.Skip(i).Take(size).ToList();
    }
}
