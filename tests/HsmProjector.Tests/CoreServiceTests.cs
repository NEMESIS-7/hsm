using HsmProjector.Core.Bible;
using HsmProjector.Core.Projection;
using HsmProjector.Core.Search;
using HsmProjector.Core.Services;
using HsmProjector.Core.Songs;
using HsmProjector.Core.Storage;
using HsmProjector.Core.Voice;
using Xunit;

namespace HsmProjector.Tests;

public class VoiceTextNormalizerTests
{
    [Theory]
    [InlineData("john three sixteen", "john 3 16")]
    [InlineData("romans eight twenty eight", "romans 8 28")]
    [InlineData("first corinthians thirteen four", "first corinthians 13 4")]
    [InlineData("Psalm Twenty Three verse one", "psalm 23 verse 1")]
    public void Normalize_ConvertsWordNumbers(string input, string expected)
        => Assert.Equal(expected, VoiceTextNormalizer.Normalize(input));

    [Theory]
    [InlineData("john three sixteen", "john", 3, 16)]
    [InlineData("turn to romans eight twenty eight", "romans", 8, 28)]
    [InlineData("first corinthians thirteen four", "1corinthians", 13, 4)]
    public void ParseSpoken_FindsReference(string input, string book, int ch, int v)
        => Assert.Equal(new BibleRef(book, ch, v), VoiceTextNormalizer.ParseSpoken(input).Single());
}

public class VerseSplitterTests
{
    [Fact]
    public void ShortVerse_IsSinglePage() =>
        Assert.Single(VerseSplitter.Split("For God so loved the world."));

    [Fact]
    public void LongVerse_SplitsIntoPagesOfAtMost55Words()
    {
        var sentence = string.Join(" ", Enumerable.Range(1, 20).Select(i => $"word{i}")) + ".";
        var text = string.Join(" ", Enumerable.Repeat(sentence, 8)); // 160 words
        var pages = VerseSplitter.Split(text);
        Assert.True(pages.Count > 1);
        Assert.All(pages, p => Assert.True(p.Split(' ').Length <= 55));
        Assert.Equal(160, pages.Sum(p => p.Split(' ').Length)); // nothing lost
    }

    [Fact]
    public void EmptyText_ReturnsSingleEmptyPage() => Assert.Equal(new[] { "" }, VerseSplitter.Split(""));
}

public class FuzzyMatcherTests
{
    [Fact] public void Exact_ScoresZero() => Assert.Equal(0, FuzzyMatcher.Score("great is", "oh great is thy faithfulness"));
    [Fact] public void OneTypo_IsClose() => Assert.True(FuzzyMatcher.Score("faithfulnes", "great is thy faithfulness") < 0.15);
    [Fact] public void Unrelated_IsFar() => Assert.True(FuzzyMatcher.Score("xyzzyplugh", "great is thy faithfulness") > 0.6);
    [Fact] public void Normalize_StripsPunctuation() => Assert.Equal("for god so loved", FuzzyMatcher.Normalize("For God, so loved!"));
}

public class LocalPhraseIndexTests
{
    private static LocalPhraseIndex Real()
    {
        var idx = new LocalPhraseIndex();
        idx.LoadFromFile(Path.Combine(AppPaths.ResolveDataDir(), "verse-phrases.json"));
        return idx;
    }

    [Fact]
    public void RealPhraseFile_Loads() => Assert.True(Real().Count > 100);

    [Fact]
    public void ExactQuote_MatchesJohn316()
    {
        var m = Real().Match("and the pastor said for god so loved the world that he gave");
        Assert.NotNull(m);
        Assert.Equal("John 3:16", m!.Reference);
        Assert.Equal(Methods.SemanticLocal, m.Method);
    }

    [Fact]
    public void SlightlyMisheard_StillMatches()
    {
        var m = Real().Match("for god so love the world");
        Assert.Equal("John 3:16", m?.Reference);
    }

    [Fact] public void Unrelated_ReturnsNull() => Assert.Null(Real().Match("please remember to park in the lower lot after service"));
}

public class SemanticDetectionTests
{
    [Fact]
    public void ParseClaudeReply_Detected()
    {
        var r = SemanticDetectionService.ParseClaudeReply("{\"detected\":true,\"reference\":\"John 3:16\",\"confidence\":0.9}", 0.75);
        Assert.Equal("John 3:16", r?.Reference);
        Assert.Equal(Methods.SemanticAi, r?.Method);
    }

    [Fact]
    public void ParseClaudeReply_StripsMarkdownFences()
    {
        var raw = "```json\n{\"detected\":true,\"reference\":\"Psalm 23:1\",\"confidence\":0.8}\n```";
        Assert.Equal("Psalm 23:1", SemanticDetectionService.ParseClaudeReply(raw, 0.75)?.Reference);
    }

    [Theory]
    [InlineData("{\"detected\":false}")]
    [InlineData("not json at all")]
    [InlineData("{\"detected\":true,\"reference\":\"John 3:16\",\"confidence\":0.5}")]
    [InlineData("")]
    public void ParseClaudeReply_NoResult(string raw) => Assert.Null(SemanticDetectionService.ParseClaudeReply(raw, 0.75));

    [Fact]
    public async Task Detect_TooFewWords_ReturnsNull()
    {
        var svc = new SemanticDetectionService(new LocalPhraseIndex());
        Assert.Null(await svc.DetectAsync("for god so loved", new AppSettings()));
    }

    [Fact]
    public async Task Detect_OfflineFallback_UsesLocalIndex()
    {
        var idx = new LocalPhraseIndex();
        idx.Load(new[] { new PhraseEntry("for god so loved the world", "John 3:16") });
        var svc = new SemanticDetectionService(idx);
        var r = await svc.DetectAsync("and then he said for god so loved the world indeed amen", new AppSettings());
        Assert.Equal("John 3:16", r?.Reference);
    }
}

public class SemanticBufferTests
{
    [Fact]
    public async Task FlushesAfterDebounce_WhenEnoughWords()
    {
        var tcs = new TaskCompletionSource<string>();
        using var buf = new SemanticBuffer(t => tcs.TrySetResult(t), debounceMs: 80, minWords: 4);
        buf.Append("one two", true);
        buf.Append("three four five", true);
        var flushed = await Task.WhenAny(tcs.Task, Task.Delay(2000));
        Assert.Same(tcs.Task, flushed);
        Assert.Equal("one two three four five", await tcs.Task);
        Assert.Equal(0, buf.WordCount); // cleared after flush
    }

    [Fact]
    public async Task DoesNotFlush_WhenTooFewWords()
    {
        var flushed = false;
        using var buf = new SemanticBuffer(_ => flushed = true, debounceMs: 50, minWords: 8);
        buf.Append("only three words", true);
        await Task.Delay(300);
        Assert.False(flushed);
    }
}

public class SongServiceTests
{
    private static SongService Make() =>
        new(Path.Combine(Path.GetTempPath(), $"hsm-test-{Guid.NewGuid():N}.json"));

    [Fact]
    public void ParseLyrics_SectionsBecomeLabelledSlides()
    {
        var slides = SongService.ParseLyrics("[Verse 1]\nLine one\nLine two\n\n[Chorus]\nHallelujah");
        Assert.Equal(new[] { "Verse 1", "Chorus" }, slides.Select(s => s.Label));
        Assert.Equal("Line one\nLine two", slides[0].Text);
    }

    [Fact]
    public void ParseLyrics_BlankLinesSplitSectionIntoNumberedSlides()
    {
        var slides = SongService.ParseLyrics("[Verse]\nA\nB\n\nC\nD");
        Assert.Equal(new[] { "Verse (1)", "Verse (2)" }, slides.Select(s => s.Label));
    }

    [Fact]
    public void ParseLyrics_NoHeaders_DefaultsToVerse() =>
        Assert.Equal("Verse", SongService.ParseLyrics("just some words").Single().Label);

    [Fact] public void ParseLyrics_Empty() => Assert.Empty(SongService.ParseLyrics("  "));

    [Fact]
    public void CrudRoundTrip_PersistsAcrossInstances()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hsm-test-{Guid.NewGuid():N}.json");
        var a = new SongService(path);
        var saved = a.Save(null, "Great Is Thy Faithfulness", "Chisholm", "", "[Verse 1]\nGreat is Thy faithfulness");
        var b = new SongService(path);
        Assert.Equal(1, b.Count);
        Assert.Equal("Great Is Thy Faithfulness", b.GetById(saved.Id)!.Title);

        b.Save(saved.Id, "Renamed", null, null, "[Chorus]\nNew");
        Assert.Equal("Renamed", b.GetById(saved.Id)!.Title);
        Assert.Equal("Chorus", b.GetById(saved.Id)!.Slides.Single().Label);
        Assert.Equal("Chisholm", b.GetById(saved.Id)!.Author); // untouched field preserved

        Assert.True(b.Delete(saved.Id));
        Assert.False(b.Delete(saved.Id));
        File.Delete(path);
    }

    [Fact]
    public void Search_MatchesTitleAuthorArtist_CaseInsensitive()
    {
        var s = Make();
        s.Save(null, "Amazing Grace", "Newton", "Chris Tomlin", "x");
        s.Save(null, "Holy Holy", "Heber", "", "y");
        Assert.Single(s.Search("amazing"));
        Assert.Single(s.Search("TOMLIN"));
        Assert.Equal(2, s.Search("").Count);
    }
}

public class LyricSearchTests
{
    private static LyricSearchService Build()
    {
        var songs = new[]
        {
            new Song { Title = "Great Is Thy Faithfulness", Slides = { new Slide { Label = "Verse 1", Text = "Great is Thy faithfulness, O God my Father" } } },
            new Song { Title = "Amazing Grace", Slides = { new Slide { Label = "Verse 1", Text = "Amazing grace how sweet the sound that saved a wretch like me" } } },
        };
        var svc = new LyricSearchService();
        svc.RebuildIndex(songs);
        return svc;
    }

    [Fact] public void SearchSongs_FindsByTitleWithTypo() =>
        Assert.Equal("Amazing Grace", Build().SearchSongs("amazin grace").First().Song.Title);

    [Fact] public void MatchSlides_FindsSongByLyricFragment() =>
        Assert.Equal("Amazing Grace", Build().MatchSlides("how sweet the sound that saved a wretch").First().SongTitle);

    [Fact] public void MatchSlides_NoIndex_ReturnsEmpty() => Assert.Empty(new LyricSearchService().MatchSlides("anything"));
}

public class HistoryAndProjectionTests
{
    [Fact]
    public void History_SkipsConsecutiveDuplicates_AndCapsAt100()
    {
        var h = new HistoryService();
        h.Add(HistoryType.Scripture, "John 3:16", "a");
        h.Add(HistoryType.Scripture, "John 3:16", "a");
        Assert.Equal(1, h.Count);
        for (var i = 0; i < 150; i++) h.Add(HistoryType.Scripture, $"Ref {i}", "x");
        Assert.Equal(100, h.Count);
        Assert.Equal("Ref 149", h.List()[0].Reference); // newest first
    }

    [Fact]
    public void Projection_ScriptureRecordsHistory_AndPagesLongVerses()
    {
        var h = new HistoryService();
        var p = new ProjectionController(h);
        var long_ = string.Join(" ", Enumerable.Repeat("word", 120));
        p.ShowScripture("Psalm 119:1", long_);
        Assert.IsType<ScriptureSlide>(p.Current);
        Assert.True(p.PageCount > 1);
        Assert.True(p.NextPage());
        Assert.Equal(1, p.Page);
        Assert.True(p.PrevPage());
        Assert.False(p.PrevPage());
        Assert.Equal(1, h.Count);
    }

    [Fact]
    public void Projection_BlankAndClear()
    {
        var p = new ProjectionController(new HistoryService());
        p.Blank();
        Assert.True(p.IsBlank);
        p.Blank(showLogo: true);
        Assert.IsType<LogoSlide>(p.Current);
        p.Clear();
        Assert.IsType<StandbySlide>(p.Current);
    }
}

public class SongIdTests
{
    [Fact]
    public void IsInLibrary_RequiresTitle_AndAgreeingArtist()
    {
        var lib = new[] { new Song { Title = "Oceans", Artist = "Hillsong United" } };
        Assert.True(SongIdentificationService.IsInLibrary("oceans", "Hillsong", lib));
        Assert.True(SongIdentificationService.IsInLibrary("Oceans", "", lib));
        Assert.False(SongIdentificationService.IsInLibrary("Oceans", "Someone Else", lib));
        Assert.False(SongIdentificationService.IsInLibrary("Other Song", "Hillsong United", lib));
    }

    [Fact]
    public void AcrCloudSignature_IsDeterministicBase64()
    {
        var a = SongIdentificationService.SignAcrCloud("key", "secret", "1700000000");
        Assert.Equal(a, SongIdentificationService.SignAcrCloud("key", "secret", "1700000000"));
        Assert.NotEqual(a, SongIdentificationService.SignAcrCloud("key", "secret", "1700000001"));
        Assert.Equal(28, a.Length); // base64 of a 20-byte SHA1
    }

    [Fact]
    public void WavUtil_RoundTrip()
    {
        var pcm = new byte[] { 1, 2, 3, 4 };
        var wav = WavUtil.FromPcm16(pcm, 16000);
        Assert.Equal(44 + 4, wav.Length);
        Assert.Equal(pcm, WavUtil.StripHeader(wav));
    }
}

public class SettingsTests
{
    [Fact]
    public void Settings_AlwaysWriteSchemaVersion1_AndPersist()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hsm-settings-{Guid.NewGuid():N}.json");
        var s = new SettingsService(path);
        s.Current.Church.Name = "Test Church";
        s.Current.SchemaVersion = 99;
        s.Save();
        Assert.Contains("\"schemaVersion\": 1", File.ReadAllText(path));
        Assert.Equal("Test Church", new SettingsService(path).Current.Church.Name);
        File.Delete(path);
    }

    [Fact]
    public void Settings_DefaultsMatchSpec()
    {
        var d = new AppSettings();
        Assert.Equal(0.75, d.SemanticDetection.ConfidenceThreshold);
        Assert.Equal(2500, d.SemanticDetection.DebounceMs);
        Assert.Equal(8, d.SemanticDetection.MinWordsBeforeCheck);
        Assert.Equal("#BA9F68", d.Church.PrimaryColor);
    }
}

public class RealKjvTests
{
    [Fact]
    public void BundledKjv_ResolvesCommonVerses()
    {
        var bible = new BibleService();
        bible.LoadTranslationFromFile("kjv", Path.Combine(AppPaths.ResolveDataDir(), "kjv.json"));
        Assert.StartsWith("For God so loved the world", bible.Lookup("John 3:16")!.Text);
        Assert.StartsWith("The LORD is my shepherd", bible.Lookup("Psalm 23:1")!.Text);
        Assert.NotNull(bible.Lookup("1 John 1:9"));
        Assert.Equal("Romans 8:28-30", bible.Lookup("Romans 8:28-30")!.Reference);
    }
}

public class BlankToggleTests
{
    [Fact]
    public void ToggleBlank_RestoresPreviousSlideAndPage()
    {
        var long_ = string.Join(" ", Enumerable.Repeat("word", 120));
        var p = new ProjectionController(new HistoryService());
        p.ShowScripture("Psalm 119:1", long_);
        p.NextPage();
        p.ToggleBlank();
        Assert.True(p.IsBlank);
        p.ToggleBlank();
        Assert.IsType<ScriptureSlide>(p.Current);
        Assert.Equal(1, p.Page);
    }

    [Fact]
    public void ToggleLogoWhileBlank_SwitchesToLogo_ThenRestores()
    {
        var p = new ProjectionController(new HistoryService());
        p.ShowAnnouncement("Hello", "World");
        p.ToggleBlank();
        p.ToggleLogo();
        Assert.True(p.IsLogo);
        p.ToggleLogo();
        Assert.IsType<AnnouncementSlide>(p.Current);
    }

    [Fact]
    public void ToggleBlank_WithNothingLive_ReturnsToStandby()
    {
        var p = new ProjectionController(new HistoryService());
        p.ToggleBlank();
        p.ToggleBlank();
        Assert.IsType<StandbySlide>(p.Current);
    }
}
