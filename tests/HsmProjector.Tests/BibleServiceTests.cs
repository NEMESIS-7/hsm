using HsmProjector.Core.Bible;
using Xunit;

namespace HsmProjector.Tests;

public class BibleServiceTests
{
    private static Dictionary<string, Dictionary<string, Dictionary<string, string>>> MockKjv() => new()
    {
        ["john"] = new() { ["3"] = new() { ["16"] = "For God so loved the world...", ["17"] = "For God sent not his Son..." } },
        ["romans"] = new() { ["8"] = new() { ["28"] = "And we know...", ["29"] = "For whom he did foreknow...", ["30"] = "Moreover whom..." } },
        ["psalms"] = new() { ["23"] = new() { ["1"] = "The LORD is my shepherd; I shall not want.", ["6"] = "Surely goodness..." } },
        ["1corinthians"] = new() { ["13"] = new() { ["4"] = "Charity suffereth long, and is kind..." } },
    };

    private static Dictionary<string, Dictionary<string, Dictionary<string, string>>> MockAsv() => new()
    {
        ["john"] = new() { ["3"] = new() { ["16"] = "For God so loved the world, that he gave..." } },
    };

    private static BibleService Make()
    {
        var s = new BibleService();
        s.LoadTranslation("kjv", MockKjv());
        return s;
    }

    [Fact]
    public void LoadTranslation_MarksAvailable()
    {
        var s = Make();
        Assert.True(s.HasTranslation("kjv"));
        Assert.False(s.HasTranslation("esv"));
    }

    [Fact]
    public void ListTranslations_ReturnsLoadedKeys()
    {
        var s = Make();
        s.LoadTranslation("asv", MockAsv());
        Assert.Equal(2, s.ListTranslations().Count);
        Assert.Contains("asv", s.ListTranslations());
    }

    [Fact]
    public void LoadingSameKeyTwice_Overwrites()
    {
        var s = Make();
        s.LoadTranslation("kjv", MockAsv());
        Assert.StartsWith("For God so loved the world, that", s.GetVerse("john", 3, 16)!.Text);
    }

    [Fact]
    public void GetVerse_ReturnsTextReferenceTranslation()
    {
        var r = Make().GetVerse("john", 3, 16)!;
        Assert.Equal("For God so loved the world...", r.Text);
        Assert.Equal("John 3:16", r.Reference);
        Assert.Equal("kjv", r.Translation);
    }

    [Fact]
    public void GetVerse_NumberedBook()
    {
        var r = Make().GetVerse("1corinthians", 13, 4)!;
        Assert.Equal("1 Corinthians 13:4", r.Reference);
    }

    [Fact]
    public void GetVerse_ExplicitTranslation()
    {
        var s = Make();
        s.LoadTranslation("asv", MockAsv());
        Assert.Equal("asv", s.GetVerse("john", 3, 16, "asv")!.Translation);
    }

    [Theory]
    [InlineData("nosuchbook", 1, 1, null)]
    [InlineData("john", 999, 1, null)]
    [InlineData("john", 3, 999, null)]
    [InlineData("john", 3, 16, "esv")]
    [InlineData("john", 0, 1, null)]
    [InlineData("john", 3, 0, null)]
    [InlineData(null, 3, 16, null)]
    public void GetVerse_Invalid_ReturnsNull(string? book, int ch, int v, string? tr)
        => Assert.Null(Make().GetVerse(book, ch, v, tr));

    [Fact]
    public void GetVerseRange_JoinsVerses()
    {
        var r = Make().GetVerseRange("romans", 8, 28, 30)!;
        Assert.Equal("Romans 8:28-30", r.Reference);
        Assert.Equal(3, r.Verses.Count);
        Assert.Contains("And we know", r.Text);
    }

    [Fact]
    public void GetVerseRange_PartialRange_ClampsToFound()
    {
        var r = Make().GetVerseRange("john", 3, 16, 25)!;
        Assert.Equal("John 3:16-17", r.Reference);
    }

    [Fact]
    public void GetVerseRange_EndBeforeStart_ReturnsNull() =>
        Assert.Null(Make().GetVerseRange("john", 3, 17, 16));

    [Fact]
    public void GetChapter_ReturnsAllVerses()
    {
        var r = Make().GetChapter("psalms", 23)!;
        Assert.Equal("Psalm 23", r.Reference);
        Assert.Equal(2, r.Verses.Count);
    }

    [Fact]
    public void GetByRef_SingleAndRange()
    {
        var s = Make();
        Assert.Equal("John 3:16", s.GetByRef(new BibleRef("john", 3, 16))!.Reference);
        Assert.Equal("Romans 8:28-30", s.GetByRef(new BibleRef("romans", 8, 28, 30))!.Reference);
        Assert.Null(s.GetByRef(null));
    }

    [Fact]
    public void Lookup_ChapterOnly_DefaultsToVerseOne()
        => Assert.Equal("Psalm 23:1", Make().Lookup("Psalm 23")!.Reference);

    [Fact]
    public void Lookup_Spoken()
        => Assert.Equal("John 3:16", Make().Lookup("john chapter three verse sixteen")!.Reference);

    [Fact]
    public void FirstLoadedTranslation_IsDefault_AndSettable()
    {
        var s = Make();
        s.LoadTranslation("asv", MockAsv());
        Assert.Equal("kjv", s.GetVerse("john", 3, 16)!.Translation);
        s.SetDefaultTranslation("asv");
        Assert.Equal("asv", s.GetVerse("john", 3, 16)!.Translation);
    }
}
