using HsmProjector.Core.Services;
using HsmProjector.Core.Songs;
using HsmProjector.Core.Storage;
using Xunit;
using Xunit.Abstractions;

namespace HsmProjector.Tests;

public class HymnalParserTests
{
    private readonly ITestOutputHelper _out;
    public HymnalParserTests(ITestOutputHelper output) => _out = output;

    private static HymnalPage P(int n, params string[] lines) => new(n, lines.ToList());

    [Fact]
    public void TitleAtTheEnd_AndDoubledBody_IsCleaned()
    {
        // page 2 of the real hymnal: the title is the LAST extracted line, the body is on the page twice
        var body = new[] { "THE LORD, HE IS THE GOD,", "HE IS THE GOD,", "FOR HE ANSWERETH BY FIRE (FIRE),", "THE MIGHTY CREATOR," };
        var song = HymnalParser.ParsePage(P(2, body.Concat(body).Append("1.THE LORD HE IS THE GOD").ToArray()))!;
        Assert.Equal(1, song.Number);
        Assert.Equal("The Lord He Is The God", song.Title);
        var slides = SongService.ParseLyrics(song.RawLyrics);
        Assert.Equal(string.Join("\n", body), string.Join("\n", slides.Select(s => s.Text)));
    }

    [Fact]
    public void TitleAtTheStart_Doubled_IsRemovedFromTheLyrics()
    {
        var song = HymnalParser.ParsePage(P(44, "43. GLORY OF THE LORD", "43. GLORY OF THE LORD", "MY LIFE IS CHANGING", "I CAN SEE THE GLORY", "MY LIFE IS CHANGING", "I CAN SEE THE GLORY"))!;
        Assert.Equal(43, song.Number);
        Assert.DoesNotContain("GLORY OF THE LORD", song.RawLyrics);
        Assert.Equal(2, song.RawLyrics.Split('\n').Count(l => l.StartsWith("MY LIFE")) + 1);   // one copy (+1 for symmetry)
    }

    [Fact]
    public void Sections_BecomeLabelledSlides_AtMostFourLinesEach()
    {
        var lines = new[]
        {
            "6.YAHWEH", "VERSE:", "YAHWEH 3X", "YOU ARE MY GOD,", "YOU ARE MY KING.",
            "CHORUS", "SO, I’LL LIFT MY HANDS IN WORSHIP,", "TO WORSHIP YOU MY LORD,", "YOU ARE MY GOD", "YOU ARE MY KING,", "THE KING OF GLORY,", "THE GREAT I AM.",
        };
        var song = HymnalParser.ParsePage(P(7, lines.Concat(lines.Skip(1)).ToArray()))!;
        var slides = SongService.ParseLyrics(song.RawLyrics);
        Assert.Equal("Verse", slides[0].Label);
        Assert.StartsWith("Chorus", slides[1].Label);
        Assert.All(slides, s => Assert.True(s.Text.Split('\n').Length <= 4));
        Assert.Equal(3, slides.Count);                 // verse (1) + chorus split 3 + 3
    }

    [Theory]
    [InlineData("VERSE 1:", "Verse 1")]
    [InlineData("VERSE:1", "Verse 1")]
    [InlineData("CHORUS:", "Chorus")]
    [InlineData("BRIDGE:", "Bridge")]
    public void HeaderVariants_AreRecognised(string header, string label)
    {
        var raw = HymnalParser.ToRawLyrics(new[] { header, "a", "b" });
        Assert.StartsWith($"[{label}]", raw);
    }

    [Fact]
    public void CoverAndBlankPages_AreSkipped()
    {
        Assert.Null(HymnalParser.ParsePage(P(1, "hymnal", "SONGS FOR THE AGES")));
        Assert.Null(HymnalParser.ParsePage(P(48)));
    }

    [Fact]
    public void MissingAndDuplicateNumbers_AreReported()
    {
        var r = HymnalParser.Parse(new[] { P(1, "1. A", "x", "y", "x", "y"), P(2, "3. C", "x", "y", "x", "y"), P(3, "3. D", "x", "y", "x", "y") });
        Assert.Contains(r.Warnings, w => w.Contains("number 2"));
        Assert.Contains(r.Warnings, w => w.Contains("Song number 3"));
    }

    [Theory]
    [InlineData("DON’T LEAVE US", "Don’t Leave Us")]
    [InlineData("EPHATHA (BE OPEN)", "Ephatha (Be Open)")]
    [InlineData("A SOUND FROM ISRAEL", "A Sound From Israel")]
    public void TitleCase_KeepsApostrophesAndBrackets(string input, string expected) =>
        Assert.Equal(expected, HymnalParser.TitleCase(input));

    [Fact]
    public void GenuineRepeatInsideTheSong_SurvivesWhenTheWholeThingIsDoubled()
    {
        var song = new[] { "L1", "L2", "L3", "(HE IS )", "L1", "L2", "L3", "(HE IS )", "END" };
        var collapsed = HymnalParser.CollapseAdjacentRepeats(song.Concat(song).ToList());
        Assert.Equal(song, collapsed);
    }

    // The real file (present on this machine only): every song must come out with lyrics and sensible slides.
    [Fact]
    public void RealHymnal_ParsesAllSongs()
    {
        var path = Path.Combine(AppPaths.ResolveDataDir(), "hymnal-pages.json");
        if (!File.Exists(path)) return;
        var report = HymnalParser.Parse(HymnalImporter.LoadPages(path));
        foreach (var w in report.Warnings) _out.WriteLine("WARN " + w);
        _out.WriteLine($"{report.Songs.Count} songs");
        foreach (var s in report.Songs.Where(s => s.Number is 1 or 2 or 12 or 36 or 38)) _out.WriteLine($"##### {s.Number} {s.Title}{Environment.NewLine}{s.RawLyrics}");
        Assert.InRange(report.Songs.Count, 40, 60);
        Assert.All(report.Songs, s => Assert.NotEmpty(SongService.ParseLyrics(s.RawLyrics)));
    }
}

public class HymnalImportTests
{
    [Fact]
    public void Import_AddsThenUpdates_AndFindsByNumber()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hsm-songs-{Guid.NewGuid():N}.json");
        try
        {
            var lib = new SongService(path);
            var songs = new[] { new HymnalSong(12, "Don’t Leave Us", "[Chorus]\nIt’s coming from our hearts", 13), new HymnalSong(14, "To Please You", "[Verse]\nTo please you", 15) };
            Assert.Equal(new ImportResult(2, 0), HymnalImporter.Import(songs, lib));
            Assert.Equal(new ImportResult(0, 2), HymnalImporter.Import(songs, lib));   // second run changes nothing but updates in place
            Assert.Equal(2, lib.Count);

            Assert.Equal("To Please You", Assert.Single(lib.Search("14")).Title);
            Assert.Equal("Don’t Leave Us", Assert.Single(lib.Search("#12")).Title);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ExistingSong_KeepsItsNumber_WhenEditedWithoutOne()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hsm-songs-{Guid.NewGuid():N}.json");
        try
        {
            var lib = new SongService(path);
            var s = lib.Save(null, "X", "", "", "[Verse]\na", number: 7);
            lib.Save(s.Id, "X renamed", null, null, "[Verse]\nb");
            Assert.Equal(7, lib.GetById(s.Id)!.Number);
        }
        finally { File.Delete(path); }
    }
}

public class SearchCleaningTests
{
    [Theory]
    [InlineData("HALLELUJAH (3X) OH GOD", "HALLELUJAH   OH GOD")]
    [InlineData("MORE OF YOU (8X).", "MORE OF YOU  .")]
    [InlineData("EH-EH (11X)", "EH-EH  ")]
    public void RepeatMarks_AreRemoved(string input, string expected) =>
        Assert.Equal(expected, HsmProjector.Core.Search.LyricSearchService.CleanForSearch(input));

    [Fact] public void NormalText_IsUntouched() =>
        Assert.Equal("YOU ARE MY GOD", HsmProjector.Core.Search.LyricSearchService.CleanForSearch("YOU ARE MY GOD"));
}
