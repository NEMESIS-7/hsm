using HsmProjector.Core.Bible;
using HsmProjector.Core.Projection;
using HsmProjector.Core.Services;
using HsmProjector.Core.Storage;
using Xunit;

namespace HsmProjector.Tests;

public class MediaLibraryTests
{
    private static string Temp() => Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"hsm-media-{Guid.NewGuid():N}")).FullName;

    private static string File_(string dir, string name) { var p = Path.Combine(dir, name); File.WriteAllBytes(p, new byte[] { 1, 2, 3 }); return p; }

    [Theory]
    [InlineData("a.JPG", MediaKind.Image)]
    [InlineData("clip.mp4", MediaKind.Video)]
    [InlineData("builtin:dusk", MediaKind.BuiltIn)]
    [InlineData("notes.txt", MediaKind.None)]
    [InlineData("", MediaKind.None)]
    public void KindIsDecidedByTheName(string name, MediaKind kind) => Assert.Equal(kind, MediaLibrary.KindOf(name));

    [Fact]
    public void Add_CopiesTheFile_SoTheOriginalCanGo()
    {
        var src = Temp();
        var lib = new MediaLibrary(Path.Combine(Temp(), "media"));
        var original = File_(src, "sunrise.jpg");
        var item = lib.Add(original)!;
        File.Delete(original);
        Assert.Equal(("sunrise.jpg", "sunrise", MediaKind.Image), (item.Id, item.Name, item.Kind));
        Assert.True(File.Exists(item.Path));
        Assert.Equal(item, lib.Find("sunrise.jpg"));
    }

    [Fact]
    public void TheSameNameTwice_KeepsBoth_AndUnsupportedFilesAreRefused()
    {
        var src = Temp();
        var lib = new MediaLibrary(Path.Combine(Temp(), "media"));
        var f = File_(src, "bg.png");
        Assert.Equal("bg.png", lib.Add(f)!.Id);
        Assert.Equal("bg (2).png", lib.Add(f)!.Id);
        Assert.Null(lib.Add(File_(src, "readme.txt")));
        Assert.Null(lib.Add(Path.Combine(src, "missing.jpg")));
    }

    [Fact]
    public void BuiltInsAreAlwaysThere_AndCannotBeDeleted()
    {
        var lib = new MediaLibrary(Path.Combine(Temp(), "media"));
        Assert.Equal(MediaLibrary.BuiltIns.Count, lib.Items().Count);
        Assert.False(lib.Delete("builtin:dusk"));
        var added = lib.Add(File_(Temp(), "x.jpg"))!;
        Assert.True(lib.Delete(added.Id));
        Assert.Null(lib.Find(added.Id));
    }
}

public class BackgroundRulesTests
{
    private static readonly BackgroundSettings Defaults = new() { Songs = "builtin:royal", Scripture = "builtin:dusk", Announcements = "" };
    private static readonly ProjectionSlide Lyric = new LyricSlide("t", "a", "s", "x", 0, 1);

    [Fact]
    public void EachKindOfSlideHasItsOwnDefault()
    {
        Assert.Equal("builtin:royal", BackgroundRules.For(Lyric, "", Defaults));
        Assert.Equal("builtin:dusk", BackgroundRules.For(new ScriptureSlide("r", "t", "kjv", "manual"), "", Defaults));
        Assert.Equal("", BackgroundRules.For(new AnnouncementSlide("t", "b"), "", Defaults));
    }

    [Fact]
    public void AnItemsOwnChoiceWins_AndNoneMeansNone()
    {
        Assert.Equal("sunrise.jpg", BackgroundRules.For(Lyric, "sunrise.jpg", Defaults));
        Assert.Equal("", BackgroundRules.For(Lyric, BackgroundRules.NoBackground, Defaults));
    }

    [Fact]
    public void LogoStandbyAndBlackScreens_NeverTakeABackground()
    {
        foreach (var slide in new ProjectionSlide[] { new LogoSlide(), new StandbySlide(), new BlankSlide() })
            Assert.Equal("", BackgroundRules.For(slide, "sunrise.jpg", Defaults));
    }

    [Fact]
    public void APlannedItemCarriesItsBackgroundToTheScreen_AndBlankRestoresIt()
    {
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"hsm-bg-{Guid.NewGuid():N}")).FullName;
        var bible = new BibleService();
        bible.LoadTranslationFromFile("kjv", Path.Combine(AppPaths.ResolveDataDir(), "kjv.json"));
        var plan = new ServicePlanService(new SongService(Path.Combine(dir, "songs.json")), bible, dir);
        var item = plan.AddScripture("John 3:16")!;
        Assert.True(plan.SetBackground(item.Id, "builtin:ember"));
        Assert.False(plan.SetBackground("nope", "x"));

        var projection = new ProjectionController(new HistoryService());
        plan.Present(plan.Items[0], 0, projection);
        Assert.Equal("builtin:ember", projection.ItemBackground);
        projection.ToggleBlank();
        projection.ToggleBlank();
        Assert.Equal("builtin:ember", projection.ItemBackground);
        projection.ShowScripture("John 3:17", "text");                 // projected from elsewhere: the default again
        Assert.Equal("", projection.ItemBackground);
        Assert.Equal("builtin:ember", new ServicePlanService(new SongService(Path.Combine(dir, "songs.json")), bible, dir).Items[0].Background);
    }
}
