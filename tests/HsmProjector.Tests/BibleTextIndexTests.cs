using HsmProjector.Core.Bible;
using HsmProjector.Core.Storage;
using HsmProjector.Core.Voice;
using Xunit;
using Xunit.Abstractions;

namespace HsmProjector.Tests;

public class BibleTextIndexTests
{
    private static readonly BibleTextIndex Index = Build();
    private readonly ITestOutputHelper _out;
    public BibleTextIndexTests(ITestOutputHelper output) => _out = output;

    private static BibleTextIndex Build()
    {
        var b = new BibleService();
        b.LoadTranslationFromFile("kjv", Path.Combine(AppPaths.ResolveDataDir(), "kjv.json"));
        var idx = new BibleTextIndex();
        idx.Build(b);
        return idx;
    }

    [Fact] public void IndexCoversTheWholeBible() => Assert.True(Index.Count > 30000);

    // Spoken the way a preacher would quote (KJV wording, sometimes only part of the verse, ASR-style no punctuation).
    [Theory]
    [InlineData("we know that all things work together for good to them that love god", "Romans 8:28")]
    [InlineData("i can do all things through christ which strengtheneth me", "Philippians 4:13")]
    [InlineData("i know the thoughts that i think toward you thoughts of peace and not of evil", "Jeremiah 29:11")]
    [InlineData("they that wait upon the lord shall renew their strength they shall mount up with wings as eagles", "Isaiah 40:31")]
    [InlineData("trust in the lord with all thine heart and lean not unto thine own understanding", "Proverbs 3:5")]
    [InlineData("be still and know that i am god", "Psalm 46:10")]
    [InlineData("seek ye first the kingdom of god and his righteousness and all these things shall be added unto you", "Matthew 6:33")]
    [InlineData("be strong and of a good courage be not afraid neither be thou dismayed", "Joshua 1:9")]
    [InlineData("now faith is the substance of things hoped for the evidence of things not seen", "Hebrews 11:1")]
    [InlineData("for by grace are ye saved through faith and that not of yourselves it is the gift of god", "Ephesians 2:8")]
    [InlineData("the lord is my light and my salvation whom shall i fear", "Psalm 27:1")]
    [InlineData("in the beginning was the word and the word was with god and the word was god", "John 1:1")]
    public void QuotedVerse_IsFound(string spoken, string expected)
    {
        var top = Index.Match(spoken).FirstOrDefault();
        _out.WriteLine($"{expected} → {top?.Reference} {top?.Confidence}");
        Assert.Equal(expected, top?.Reference);
        Assert.True(top!.Confidence >= 0.75, $"confidence {top.Confidence} below act threshold");
    }

    [Fact]
    public void QuoteInsideASermonSentence_IsFound()
    {
        var top = Index.Match("and brothers and sisters the bible says i can do all things through christ which strengtheneth me so do not give up").FirstOrDefault();
        Assert.Equal("Philippians 4:13", top?.Reference);
    }

    [Theory]
    [InlineData("please remember to park in the lower lot after service so the buses can get through")]
    [InlineData("the offering will be collected after the second hymn this morning and then we will have the announcements")]
    [InlineData("i want to thank everyone who came out for the youth retreat last weekend it was a great time")]
    [InlineData("let us all stand and sing together as we worship the lord with all our hearts this morning")]
    [InlineData("good morning church it is a beautiful day and i am glad to see all of you here today")]
    public void OrdinarySermonTalk_IsNotMistakenForAVerse(string spoken)
    {
        var top = Index.Match(spoken, minConfidence: 0.0).FirstOrDefault();
        _out.WriteLine($"{top?.Reference} {top?.Confidence}");
        Assert.True(top is null || top.Confidence < 0.75, $"false positive {top?.Reference} at {top?.Confidence}");
    }

    // Informational: modern-English paraphrases are what the Claude path is for. Just report what offline does.
    [Theory]
    [InlineData("god works everything together for the good of those who love him", "Romans 8:28")]
    [InlineData("i can do everything through christ who gives me strength", "Philippians 4:13")]
    [InlineData("do not be afraid for i am with you do not be discouraged for i am your god", "Isaiah 41:10")]
    public void ModernParaphrase_ReportsWhatOfflineSees(string spoken, string expected)
    {
        var top = Index.Match(spoken, minConfidence: 0.0).FirstOrDefault();
        _out.WriteLine($"want {expected}; offline saw {top?.Reference} @ {top?.Confidence}");
    }
}
