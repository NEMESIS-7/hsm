using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using HsmProjector.Core.Services;
using HsmProjector.Core.Storage;

namespace HsmProjector.Core.Songs;

/// <summary>One page of text pulled from the hymnal PDF (lines already de-spaced by the extractor).</summary>
public sealed record HymnalPage(int Page, List<string> Lines);

public sealed record HymnalSong(int Number, string Title, string RawLyrics, int Page);

public sealed class HymnalReport
{
    public List<HymnalSong> Songs { get; } = new();
    public List<string> Warnings { get; } = new();
}

/// <summary>
/// Turns the hymnal PDF text into library songs. The PDF quirks this handles:
/// each page is one song; the "12. TITLE" line can sit at the top or the bottom of the page's text (and be doubled);
/// every text block is on the page twice (layered copies), so adjacent identical blocks are collapsed;
/// sections are marked VERSE / CHORUS / BRIDGE with optional numbers; long sections become slides of ≤ 4 lines.
/// </summary>
public static class HymnalParser
{
    public const int MaxLinesPerSlide = 4;

    private static readonly Regex TitleRe = new(@"^\s*(\d{1,3})\s*\.\s*(\S.*?)\s*$", RegexOptions.CultureInvariant);
    private static readonly Regex HeaderRe = new(
        @"^\s*(VERSE|CHORUS|BRIDGE|PRE[- ]?CHORUS|REFRAIN|INTRO|OUTRO|TAG|ENDING)\s*[:.\-]?\s*(\d+)?\s*[:.]?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static HymnalReport Parse(IEnumerable<HymnalPage> pages)
    {
        var report = new HymnalReport();
        foreach (var page in pages)
        {
            var song = ParsePage(page, report.Warnings);
            if (song is not null) report.Songs.Add(song);
        }

        var numbers = report.Songs.Select(s => s.Number).ToList();
        foreach (var dup in numbers.GroupBy(n => n).Where(g => g.Count() > 1))
            report.Warnings.Add($"Song number {dup.Key} appears on more than one page.");
        if (numbers.Count > 0)
            foreach (var missing in Enumerable.Range(1, numbers.Max()).Except(numbers))
                report.Warnings.Add($"No song found for number {missing}.");
        return report;
    }

    public static HymnalSong? ParsePage(HymnalPage page, List<string>? warnings = null)
    {
        var lines = page.Lines.Select(Tidy).Where(l => l.Length > 0 && l != ".").ToList();
        var titleLine = lines.FirstOrDefault(l => TitleRe.IsMatch(l));
        if (titleLine is null) return null;                              // cover, blank page

        var m = TitleRe.Match(titleLine);
        var number = int.Parse(m.Groups[1].Value);
        var title = TitleCase(m.Groups[2].Value);
        var body = lines.Where(l => !l.Equals(titleLine, StringComparison.OrdinalIgnoreCase)).ToList();

        var collapsed = CollapseAdjacentRepeats(body);
        if (collapsed.Count == body.Count)
            warnings?.Add($"#{number} {title}: no doubled copy found on page {page.Page} — check it for missing or repeated lines.");
        if (collapsed.Count == 0)
        {
            warnings?.Add($"#{number} {title}: page {page.Page} has a title but no lyrics.");
            return new HymnalSong(number, title, "", page.Page);
        }
        if (collapsed.Any(l => l.Contains('�')))
            warnings?.Add($"#{number} {title}: contains unreadable characters (�) — fix in the editor.");

        return new HymnalSong(number, title, ToRawLyrics(collapsed), page.Page);
    }

    private static string Tidy(string line)
    {
        var s = Regex.Replace(line.Trim(), @"\s{2,}", " ");
        s = Regex.Replace(s, @"\s+([,.;:!?])", "$1");
        return s;
    }

    /// <summary>"THE LORD HE IS THE GOD" → "The Lord He Is The God".</summary>
    public static string TitleCase(string s)
    {
        var sb = new StringBuilder(s.Length);
        var up = true;
        foreach (var c in s.ToLowerInvariant())
        {
            sb.Append(up && char.IsLetter(c) ? char.ToUpperInvariant(c) : c);
            up = c is ' ' or '(' or '-' or '/' or '"';
            if (char.IsLetter(c) || char.IsDigit(c) || c is '\'' or '’') up = false;
        }
        return sb.ToString().Trim();
    }

    private static string Key(string l) => Regex.Replace(l.ToLowerInvariant(), @"\s+", " ").Trim();

    /// <summary>Collapse a run of lines that is immediately repeated (the layered duplicate), longest run first.</summary>
    public static List<string> CollapseAdjacentRepeats(List<string> lines, int minRun = 2)
    {
        var keys = lines.Select(Key).ToList();
        var result = new List<string>();
        var i = 0;
        while (i < lines.Count)
        {
            var collapsed = false;
            for (var run = (lines.Count - i) / 2; run >= minRun; run--)
            {
                if (!SameRange(keys, i, i + run, run)) continue;
                result.AddRange(lines.Skip(i).Take(run));
                i += run;
                while (i + run <= lines.Count && SameRange(keys, i - run, i, run)) i += run;   // 3rd, 4th… copy
                collapsed = true;
                break;
            }
            if (!collapsed) { result.Add(lines[i]); i++; }
        }
        return result;
    }

    private static bool SameRange(List<string> keys, int a, int b, int len)
    {
        if (b + len > keys.Count) return false;
        for (var k = 0; k < len; k++) if (keys[a + k] != keys[b + k]) return false;
        return true;
    }

    /// <summary>Editor format: [Label] then the section's lines in blank-line separated chunks of ≤ 4 lines.</summary>
    public static string ToRawLyrics(IReadOnlyList<string> lines)
    {
        var sections = new List<(string Label, List<string> Lines)>();
        foreach (var line in lines)
        {
            var h = HeaderRe.Match(line);
            if (h.Success)
            {
                var name = TitleCase(h.Groups[1].Value.Replace('-', ' '));
                sections.Add((h.Groups[2].Success ? $"{name} {h.Groups[2].Value}" : name, new List<string>()));
                continue;
            }
            if (sections.Count == 0) sections.Add(("Verse", new List<string>()));
            sections[^1].Lines.Add(line);
        }

        var parts = new List<string>();
        foreach (var (label, body) in sections.Where(s => s.Lines.Count > 0))
        {
            parts.Add($"[{label}]\n{string.Join("\n\n", Chunk(body).Select(c => string.Join("\n", c)))}");
        }
        return string.Join("\n\n", parts);
    }

    private static bool EndsPhrase(string line) => line.Length > 0 && (",.;:!?)".Contains(line[^1]));

    /// <summary>
    /// Up to <see cref="MaxLinesPerSlide"/> lines per slide, cutting after a line that finishes a phrase where possible
    /// (the PDF wraps long phrases over two lines, and a cut in the middle reads badly on screen).
    /// </summary>
    public static List<List<string>> Chunk(IReadOnlyList<string> lines)
    {
        var chunks = new List<List<string>>();
        var i = 0;
        while (i < lines.Count)
        {
            var take = Math.Min(MaxLinesPerSlide, lines.Count - i);
            if (lines.Count - i > MaxLinesPerSlide)
            {
                for (var n = take; n >= 2; n--)                  // longest window that ends on a finished phrase
                    if (EndsPhrase(lines[i + n - 1])) { take = n; break; }
            }
            if (lines.Count - i - take == 1 && take > 2) take--;     // never leave a single orphan line on its own slide
            chunks.Add(lines.Skip(i).Take(take).ToList());
            i += take;
        }
        return chunks;
    }
}

public sealed record ImportResult(int Added, int Updated);

public static class HymnalImporter
{
    public static List<HymnalPage> LoadPages(string jsonPath)
    {
        using var stream = File.OpenRead(jsonPath);
        return JsonSerializer.Deserialize<List<HymnalPage>>(stream, Json.Options) ?? new();
    }

    /// <summary>Add each song, or replace the one that already has the same hymnal number. Safe to run twice.</summary>
    public static ImportResult Import(IEnumerable<HymnalSong> songs, SongService library)
    {
        int added = 0, updated = 0;
        var existing = library.List().Where(s => s.Number is not null).ToDictionary(s => s.Number!.Value, s => s.Id);
        foreach (var song in songs.Where(s => s.RawLyrics.Length > 0))
        {
            existing.TryGetValue(song.Number, out var id);
            library.Save(id, song.Title, "", "", song.RawLyrics, number: song.Number);
            if (id is null) added++; else updated++;
        }
        return new ImportResult(added, updated);
    }
}
