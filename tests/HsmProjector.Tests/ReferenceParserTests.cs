using HsmProjector.Core.Bible;
using Xunit;

namespace HsmProjector.Tests;

public class ReferenceParserTests
{
    private static BibleRef R(string book, int ch, int v, int? end = null) => new(book, ch, v, end);

    [Theory]
    // Standard colon format
    [InlineData("John 3:16", "john", 3, 16, null)]
    [InlineData("john 3:16", "john", 3, 16, null)]
    [InlineData("JOHN 3:16", "john", 3, 16, null)]
    [InlineData("Romans 8:28", "romans", 8, 28, null)]
    [InlineData("Genesis 1:1", "genesis", 1, 1, null)]
    [InlineData("Revelation 22:21", "revelation", 22, 21, null)]
    [InlineData("Psalm 23:1", "psalms", 23, 1, null)]
    [InlineData("Psalms 119:105", "psalms", 119, 105, null)]
    // Chapter/verse keywords
    [InlineData("John chapter 3 verse 16", "john", 3, 16, null)]
    [InlineData("Romans chapter 8 verse 28", "romans", 8, 28, null)]
    [InlineData("turn to John chapter 3 verse 16", "john", 3, 16, null)]
    [InlineData("let's look at Philippians chapter 4 verse 13", "philippians", 4, 13, null)]
    [InlineData("open your Bibles to Genesis chapter 1 verse 1", "genesis", 1, 1, null)]
    // Word numbers
    [InlineData("John chapter three verse sixteen", "john", 3, 16, null)]
    [InlineData("Romans chapter eight verse twenty-eight", "romans", 8, 28, null)]
    [InlineData("Genesis chapter one verse one", "genesis", 1, 1, null)]
    [InlineData("Psalm chapter twenty-three verse one", "psalms", 23, 1, null)]
    [InlineData("Revelation chapter twenty-two verse twenty-one", "revelation", 22, 21, null)]
    // "N and N"
    [InlineData("Philippians 4 and 13", "philippians", 4, 13, null)]
    [InlineData("John 3 and 16", "john", 3, 16, null)]
    [InlineData("Romans 8 and 28", "romans", 8, 28, null)]
    // Ranges
    [InlineData("Romans 8:28-30", "romans", 8, 28, 30)]
    [InlineData("John 3:16-18", "john", 3, 16, 18)]
    [InlineData("Genesis 1:1-3", "genesis", 1, 1, 3)]
    [InlineData("Psalm 23:1-6", "psalms", 23, 1, 6)]
    // Abbreviations
    [InlineData("Jn 3:16", "john", 3, 16, null)]
    [InlineData("Joh 3:16", "john", 3, 16, null)]
    [InlineData("Rom 8:28", "romans", 8, 28, null)]
    [InlineData("Gen 1:1", "genesis", 1, 1, null)]
    [InlineData("Rev 22:21", "revelation", 22, 21, null)]
    [InlineData("Ps 23:1", "psalms", 23, 1, null)]
    [InlineData("Prov 3:5", "proverbs", 3, 5, null)]
    [InlineData("Isa 40:31", "isaiah", 40, 31, null)]
    [InlineData("Matt 5:3", "matthew", 5, 3, null)]
    [InlineData("Mt 5:3", "matthew", 5, 3, null)]
    [InlineData("Mk 16:15", "mark", 16, 15, null)]
    [InlineData("Lk 1:37", "luke", 1, 37, null)]
    [InlineData("Acts 1:8", "acts", 1, 8, null)]
    [InlineData("Eph 2:8", "ephesians", 2, 8, null)]
    [InlineData("Phil 4:13", "philippians", 4, 13, null)]
    [InlineData("Col 3:23", "colossians", 3, 23, null)]
    [InlineData("Heb 11:1", "hebrews", 11, 1, null)]
    [InlineData("Jas 1:5", "james", 1, 5, null)]
    // Numbered books
    [InlineData("1 Corinthians 13:4", "1corinthians", 13, 4, null)]
    [InlineData("2 Timothy 3:16", "2timothy", 3, 16, null)]
    [InlineData("1 Peter 5:7", "1peter", 5, 7, null)]
    [InlineData("3 John 1:4", "3john", 1, 4, null)]
    [InlineData("1 Cor 13:4", "1corinthians", 13, 4, null)]
    [InlineData("2 Tim 3:16", "2timothy", 3, 16, null)]
    [InlineData("1 Pet 5:7", "1peter", 5, 7, null)]
    [InlineData("2 Kgs 2:11", "2kings", 2, 11, null)]
    [InlineData("1 Sam 17:4", "1samuel", 17, 4, null)]
    [InlineData("2 Chr 7:14", "2chronicles", 7, 14, null)]
    // Ordinals
    [InlineData("First Corinthians 13:4", "1corinthians", 13, 4, null)]
    [InlineData("Second Timothy 3:16", "2timothy", 3, 16, null)]
    [InlineData("Third John 1:4", "3john", 1, 4, null)]
    [InlineData("First Peter chapter 5 verse 7", "1peter", 5, 7, null)]
    [InlineData("Second Kings 2:11", "2kings", 2, 11, null)]
    // Embedded in sentences
    [InlineData("the Bible says in John 3:16 that God so loved the world", "john", 3, 16, null)]
    [InlineData("our text today is Romans 8 verse 28", "romans", 8, 28, null)]
    [InlineData("I can do all things, Philippians 4:13", "philippians", 4, 13, null)]
    // Whitespace
    [InlineData("  John   3:16  ", "john", 3, 16, null)]
    // Song of Solomon
    [InlineData("Song of Solomon 2:4", "songofsolomon", 2, 4, null)]
    [InlineData("Song 2:4", "songofsolomon", 2, 4, null)]
    [InlineData("SOS 2:4", "songofsolomon", 2, 4, null)]
    public void Parse_ReturnsExpectedReference(string input, string book, int ch, int v, int? end)
        => Assert.Equal(R(book, ch, v, end), ReferenceParser.Parse(input));

    [Fact]
    public void ParseAll_TwoReferences()
    {
        var results = ReferenceParser.ParseAll("compare John 3:16 with Romans 8:28");
        Assert.Equal(new[] { R("john", 3, 16), R("romans", 8, 28) }, results);
    }

    [Fact]
    public void ParseAll_SingleReference() =>
        Assert.Equal(new[] { R("john", 3, 16) }, ReferenceParser.ParseAll("John 3:16"));

    [Fact]
    public void ParseAll_NoReferences() => Assert.Empty(ReferenceParser.ParseAll("no scripture here"));

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("hello world")]
    [InlineData("3:16")]
    [InlineData("John")]
    [InlineData("John 0:16")]
    [InlineData("John 3:0")]
    [InlineData("!!!###")]
    public void Parse_InvalidInput_ReturnsNull(string? input) => Assert.Null(ReferenceParser.Parse(input));
}
