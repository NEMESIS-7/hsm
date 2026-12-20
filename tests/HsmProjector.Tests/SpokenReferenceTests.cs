using HsmProjector.Core.Bible;
using HsmProjector.Core.Voice;
using Xunit;

namespace HsmProjector.Tests;

/// <summary>Regression tests for gaps found by tools/VoiceBench (spoken ranges, hundreds).</summary>
public class SpokenReferenceTests
{
    [Theory]
    [InlineData("one hundred and nineteen", "119")]
    [InlineData("one hundred nineteen", "119")]
    [InlineData("one hundred and thirty nine", "139")]
    [InlineData("one hundred and fifty", "150")]
    [InlineData("one hundred", "100")]
    [InlineData("one hundred and five", "105")]
    [InlineData("psalm one hundred and nineteen verse one hundred and five", "psalm 119 verse 105")]
    [InlineData("romans eight twenty eight", "romans 8 28")]
    public void Normalize_Hundreds(string spoken, string expected) =>
        Assert.Equal(expected, VoiceTextNormalizer.Normalize(spoken));

    [Theory]
    [InlineData("psalm one hundred and nineteen verse one hundred and five", "psalms", 119, 105, null)]
    [InlineData("psalm chapter one hundred and thirty nine verse fourteen", "psalms", 139, 14, null)]
    [InlineData("romans eight verses twenty eight through thirty", "romans", 8, 28, 30)]
    [InlineData("romans chapter eight verse twenty eight to thirty", "romans", 8, 28, 30)]
    [InlineData("ephesians two verses eight through nine", "ephesians", 2, 8, 9)]
    [InlineData("lamentations chapter three verse twenty two to twenty three", "lamentations", 3, 22, 23)]
    [InlineData("first corinthians thirteen verses four through seven", "1corinthians", 13, 4, 7)]
    public void ParseSpoken_RangesAndHundreds(string spoken, string book, int ch, int v, int? end) =>
        Assert.Equal(new BibleRef(book, ch, v, end), VoiceTextNormalizer.ParseSpoken(spoken).First());

    [Theory]
    [InlineData("Romans 8:28 to 30", "romans", 8, 28, 30)]
    [InlineData("Romans 8:28 through 30", "romans", 8, 28, 30)]
    [InlineData("Romans 8 verses 28-30", "romans", 8, 28, 30)]
    [InlineData("John chapter 3 verse 16 to 18", "john", 3, 16, 18)]
    public void Parse_TypedRanges(string text, string book, int ch, int v, int? end) =>
        Assert.Equal(new BibleRef(book, ch, v, end), ReferenceParser.Parse(text));

    [Fact]
    public void BackwardsRange_IsIgnored()
    {
        // "john 3 16 to 3" is a single verse followed by noise, not a range
        Assert.Equal(new BibleRef("john", 3, 16), ReferenceParser.Parse("john 3:16 to 3"));
    }

    [Fact]
    public void ToIsNotARangeWithoutANumber() =>
        Assert.Equal(new BibleRef("john", 3, 16), ReferenceParser.Parse("John 3:16 to the church"));

    [Fact]
    public void TwoReferencesStillSplit()
    {
        var all = VoiceTextNormalizer.ParseSpoken("compare john three sixteen with romans eight twenty eight");
        Assert.Equal(new[] { new BibleRef("john", 3, 16), new BibleRef("romans", 8, 28) }, all);
    }
}
