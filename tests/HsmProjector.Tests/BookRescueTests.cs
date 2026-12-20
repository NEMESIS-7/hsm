using HsmProjector.Core.Bible;
using HsmProjector.Core.Voice;
using Xunit;

namespace HsmProjector.Tests;

public class BookRescueTests
{
    [Theory]
    [InlineData("philippines four thirteen", "philippians", 4, 13)]
    [InlineData("phillipians four thirteen", "philippians", 4, 13)]
    [InlineData("galations five twenty two", "galatians", 5, 22)]
    [InlineData("gala tions five twenty two", "galatians", 5, 22)]
    [InlineData("collisions three twenty three", "colossians", 3, 23)]
    [InlineData("habacuc two four", "habakkuk", 2, 4)]
    [InlineData("have a cook two four", "habakkuk", 2, 4)]
    [InlineData("zachariah four six", "zechariah", 4, 6)]
    [InlineData("malaki three ten", "malachi", 3, 10)]
    public void SoundAlikeBooks_AreRescued(string heard, string book, int ch, int v)
    {
        var text = BookRescue.Rewrite(VoiceTextNormalizer.Normalize(heard), out var rescued);
        Assert.Contains(book, rescued);
        var r = Assert.Single(ReferenceParser.ParseAll(text));
        Assert.Equal(book, r.Book);
        Assert.Equal(ch, r.Chapter);
        Assert.Equal(v, r.Verse);
    }

    [Fact]
    public void FirstThessalonians_KeepsTheNumeral()
    {
        var text = BookRescue.Rewrite(VoiceTextNormalizer.Normalize("first the salon ians four thirteen"), out _);
        var r = Assert.Single(ReferenceParser.ParseAll(text));
        Assert.Equal("1thessalonians", r.Book);
        Assert.Equal(4, r.Chapter);
        Assert.Equal(13, r.Verse);
    }

    [Theory]
    [InlineData("the philippines is a country")]          // no number follows
    [InlineData("john three sixteen")]                      // ordinary reference
    [InlineData("we collect four offerings")]               // near-miss word, ordinary speech
    [InlineData("the quick brown fox")]
    public void OrdinarySpeech_IsLeftAlone(string heard)
    {
        var norm = VoiceTextNormalizer.Normalize(heard);
        var text = BookRescue.Rewrite(norm, out var rescued);
        Assert.Empty(rescued);
        Assert.Equal(norm, text);
    }

    [Fact]
    public void Merge_PrefersFreeTextOnlyWhenARescuedBookParses()
    {
        Assert.Equal("philippians 4 13",
            BookRescue.Merge("revelation four thirteen", "philippines four thirteen"));
        // free text has nothing to rescue → keep the grammar text
        Assert.Equal("john three sixteen", BookRescue.Merge("john three sixteen", "john three sixteen"));
        Assert.Equal("john three sixteen", BookRescue.Merge("john three sixteen", ""));
    }
}
