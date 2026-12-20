using HsmProjector.Core.Bible;
using HsmProjector.Core.Storage;
using Xunit;

namespace HsmProjector.Tests;

public class RefRepairTests
{
    private static readonly BibleService Kjv = Load();

    private static BibleService Load()
    {
        var b = new BibleService();
        b.LoadTranslationFromFile("kjv", Path.Combine(AppPaths.ResolveDataDir(), "kjv.json"));
        return b;
    }

    private static BibleRef Fix(BibleRef r, out bool repaired) => RefRepair.Repair(r, Kjv, null, out repaired);

    [Theory]
    [InlineData("exodus", 14, 40, 14, 14)]        // fourteen heard as forty (Exodus 14 has 31 verses)
    [InlineData("2timothy", 3, 60, 3, 16)]        // sixteen heard as sixty
    [InlineData("mark", 16, 50, 16, 15)]          // fifteen heard as fifty (Mark 16 has 20 verses)
    [InlineData("2chronicles", 7, 40, 7, 14)]
    public void TeenHeardAsTy_IsRepaired(string book, int ch, int heard, int wantCh, int wantV)
    {
        var fixedRef = Fix(new BibleRef(book, ch, heard), out var repaired);
        Assert.True(repaired);
        Assert.Equal(new BibleRef(book, wantCh, wantV), fixedRef);
    }

    [Fact]
    public void EightyNine_BecomesRangeEightToNine()
    {
        var r = Fix(new BibleRef("ephesians", 2, 89), out var repaired); // Ephesians 2 has 22 verses
        Assert.True(repaired);
        Assert.Equal(new BibleRef("ephesians", 2, 8, 9), r);
    }

    [Theory]
    [InlineData("john", 3, 16)]       // valid: must never be touched
    [InlineData("john", 3, 30)]       // valid ("thirty") even though it could have been "thirteen"
    [InlineData("psalms", 119, 105)]
    [InlineData("romans", 8, 28)]
    public void ValidReferences_AreNeverChanged(string book, int ch, int v)
    {
        var original = new BibleRef(book, ch, v);
        Assert.Equal(original, Fix(original, out var repaired));
        Assert.False(repaired);
    }

    [Fact]
    public void InvalidRangeEnd_IsRepairedOrDropped()
    {
        // Romans 8:28-300 → end can't exist → keep the single verse
        var r = Fix(new BibleRef("romans", 8, 28, 300), out var repaired);
        Assert.True(repaired);
        Assert.Equal(28, r.Verse);
        Assert.Null(r.EndVerse);
    }

    [Fact]
    public void Unrepairable_IsReturnedUnchanged()
    {
        var original = new BibleRef("john", 3, 77);
        Assert.Equal(original, Fix(original, out var repaired));
        Assert.False(repaired);
    }
}
