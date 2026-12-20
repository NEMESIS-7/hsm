using HsmProjector.Core.Bible;
using HsmProjector.Core.Storage;
using HsmProjector.Core.Voice;
using Xunit;

namespace HsmProjector.Tests;

public class AccuracyTestTests
{
    private static readonly BibleService Kjv = Load();

    private static BibleService Load()
    {
        var b = new BibleService();
        b.LoadTranslationFromFile("kjv", Path.Combine(AppPaths.ResolveDataDir(), "kjv.json"));
        return b;
    }

    [Fact]
    public void Prompts_AreReproducible_AndIncludeEveryHardBook()
    {
        var a = AccuracyTest.BuildPrompts(Kjv, 50, seed: 7);
        var b = AccuracyTest.BuildPrompts(Kjv, 50, seed: 7);
        Assert.Equal(a.Select(p => p.Display), b.Select(p => p.Display));
        Assert.Equal(50, a.Count);
        foreach (var book in new[] { "philippians", "galatians", "colossians", "1thessalonians", "2thessalonians", "habakkuk", "haggai", "zechariah", "malachi" })
            Assert.Contains(a, p => p.Expected.Book == book);
    }

    [Fact]
    public void Prompts_AreAllRealVerses()
    {
        foreach (var p in AccuracyTest.BuildPrompts(Kjv, 100, seed: 3))
        {
            Assert.NotNull(Kjv.GetVerse(p.Expected.Book, p.Expected.Chapter, p.Expected.Verse));
            if (p.Expected.EndVerse is { } e) Assert.NotNull(Kjv.GetVerse(p.Expected.Book, p.Expected.Chapter, e));
        }
    }

    [Fact]
    public void DifferentSeeds_GiveDifferentOrder() =>
        Assert.NotEqual(AccuracyTest.BuildPrompts(Kjv, 40, 1).Select(p => p.Display), AccuracyTest.BuildPrompts(Kjv, 40, 2).Select(p => p.Display));

    private static AccuracyResult S(string heard, BibleRef expected) => AccuracyTest.Score(expected, heard, Kjv);

    [Fact]
    public void ExactReading_IsCorrect()
    {
        var r = S("romans chapter eight verse twenty eight", new BibleRef("romans", 8, 28));
        Assert.Equal(AccuracyOutcome.Correct, r.Outcome);
        Assert.True(r.IsHit);
    }

    [Fact]
    public void TeenHeardAsTy_IsRepairedAndStillAHit()
    {
        var r = S("exodus fourteen forty", new BibleRef("exodus", 14, 14));     // "fourteen" heard as "forty"
        Assert.Equal(AccuracyOutcome.Repaired, r.Outcome);
        Assert.True(r.IsHit);
    }

    [Fact]
    public void WrongVerse_WrongBook_Nothing()
    {
        Assert.Equal(AccuracyOutcome.WrongVerse, S("john three seventeen", new BibleRef("john", 3, 16)).Outcome);
        Assert.Equal(AccuracyOutcome.WrongBook, S("luke three sixteen", new BibleRef("john", 3, 16)).Outcome);
        var none = S("good morning church", new BibleRef("john", 3, 16));
        Assert.Equal(AccuracyOutcome.NothingUnderstood, none.Outcome);
        Assert.Null(none.Got);
        Assert.False(none.IsHit);
    }

    [Fact]
    public void MissingRangeEnd_IsReportedSeparately()
    {
        var r = S("proverbs three five", new BibleRef("proverbs", 3, 5, 6));
        Assert.Equal(AccuracyOutcome.PartialRange, r.Outcome);
        Assert.False(r.IsHit);
        Assert.Equal(AccuracyOutcome.Correct, S("proverbs three five to six", new BibleRef("proverbs", 3, 5, 6)).Outcome);
    }

    [Fact]
    public void SentenceWithTheReferenceInside_Counts() =>
        Assert.True(S("turn with me to hebrews chapter eleven verse one", new BibleRef("hebrews", 11, 1)).IsHit);

    [Fact]
    public void Session_RoundTripsAndSummarises()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"hsm-acc-{Guid.NewGuid():N}");
        try
        {
            var s = new AccuracySession { Device = "Test mic", Engine = "Vosk", Model = "small" };
            s.Items.Add(new AccuracyItem { Index = 1, Expected = "John 3:16", Book = "john", Chapter = 3, Verse = 16, Heard = "john three sixteen", Got = "John 3:16", Outcome = AccuracyOutcome.Correct, RecognizeMs = 120 });
            s.Items.Add(new AccuracyItem { Index = 2, Expected = "Haggai 2:9", Book = "haggai", Chapter = 2, Verse = 9, Heard = "hedgie a two nine", Got = "", Outcome = AccuracyOutcome.NothingUnderstood, RecognizeMs = 140 });
            s.Items.Add(new AccuracyItem { Index = 3, Expected = "Psalm 23:1", Skipped = true });
            s.Save(folder);

            var back = AccuracySession.Load(folder);
            Assert.Equal(3, back.Items.Count);
            Assert.Equal(AccuracyOutcome.NothingUnderstood, back.Items[1].Outcome);
            Assert.Equal(new BibleRef("haggai", 2, 9), back.Items[1].ExpectedRef);

            var text = back.Summarize();
            Assert.Contains("1 of 2", text);                 // skipped items are not counted
            Assert.Contains("Haggai 2:9", text);
            Assert.Contains("hedgie a two nine", text);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Fact]
    public void Summary_WithNothing_SaysSo() => Assert.Equal("Nothing was recorded.", new AccuracySession().Summarize());
}

public class AndVerseTests
{
    [Theory]
    [InlineData("romans chapter eight and verse twenty eight", "romans", 8, 28, null)]
    [InlineData("john chapter 3 and verse 16", "john", 3, 16, null)]
    [InlineData("psalm chapter one hundred and nineteen and verse one hundred and five", "psalms", 119, 105, null)]
    [InlineData("first corinthians chapter thirteen and verse four to seven", "1corinthians", 13, 4, 7)]
    [InlineData("turn with me to hebrews chapter eleven and verses one", "hebrews", 11, 1, null)]
    public void ChapterAndVerse_IsUnderstood(string spoken, string book, int ch, int v, int? end)
    {
        var r = Assert.Single(HsmProjector.Core.Voice.VoiceTextNormalizer.ParseSpoken(spoken));
        Assert.Equal(new HsmProjector.Core.Bible.BibleRef(book, ch, v, end), r);
    }

    [Fact]
    public void FourAndThirteen_StillMeansChapterFourVerseThirteen() =>
        Assert.Equal(new HsmProjector.Core.Bible.BibleRef("philippians", 4, 13),
            Assert.Single(HsmProjector.Core.Voice.VoiceTextNormalizer.ParseSpoken("philippians 4 and 13")));
}

public class MishearingFixTests
{
    private static HsmProjector.Core.Bible.BibleRef One(string spoken) =>
        Assert.Single(HsmProjector.Core.Voice.VoiceTextNormalizer.ParseSpoken(spoken));

    [Theory]
    [InlineData("psalm chapter ninety one and verse one two two", "psalms", 91, 1, 2)]          // "one to two"
    [InlineData("first corinthians chapter thirteen verse four two seven", "1corinthians", 13, 4, 7)]
    [InlineData("ephesians two eight two nine", "ephesians", 2, 8, 9)]                            // 2:8 "to" 9
    [InlineData("proverbs three five two six", "proverbs", 3, 5, 6)]
    public void StrayTwo_BetweenVerseAndEnd_IsATo(string spoken, string book, int ch, int v, int end) =>
        Assert.Equal(new HsmProjector.Core.Bible.BibleRef(book, ch, v, end), One(spoken));

    [Theory]
    [InlineData("romans chapter eight verse twenty eight", "romans", 8, 28)]
    [InlineData("john three sixteen", "john", 3, 16)]
    [InlineData("genesis chapter one verse two", "genesis", 1, 2)]                                // a real verse 2 is not a range
    [InlineData("psalm twenty three verse two", "psalms", 23, 2)]
    [InlineData("john chapter two verse twenty two", "john", 2, 22)]                             // "twenty two" is a number
    public void RealTwos_AreNotTouched(string spoken, string book, int ch, int v) =>
        Assert.Equal(new HsmProjector.Core.Bible.BibleRef(book, ch, v), One(spoken));

    [Fact]
    public void WhenTheEndIsNotLarger_ItIsNotARange() =>
        Assert.DoesNotContain("to", HsmProjector.Core.Voice.VoiceTextNormalizer.Normalize("verse five two three"));

    [Theory]
    [InlineData("song solomon chapter two and verse four")]
    [InlineData("song of solomon chapter two verse four")]
    [InlineData("songs of solomon two four")]
    public void SongOfSolomon_AllSpokenForms(string spoken) =>
        Assert.Equal(new HsmProjector.Core.Bible.BibleRef("songofsolomon", 2, 4), One(spoken));
}
