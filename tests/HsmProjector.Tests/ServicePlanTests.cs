using System.Text.Json;
using HsmProjector.Core.Bible;
using HsmProjector.Core.Projection;
using HsmProjector.Core.Remote;
using HsmProjector.Core.Services;
using HsmProjector.Core.Storage;
using Xunit;

namespace HsmProjector.Tests;

public class ServicePlanTests
{
    private static readonly BibleService Kjv = Load();

    private static BibleService Load()
    {
        var b = new BibleService();
        b.LoadTranslationFromFile("kjv", Path.Combine(AppPaths.ResolveDataDir(), "kjv.json"));
        return b;
    }

    private sealed class Fx
    {
        public string Dir = Path.Combine(Path.GetTempPath(), $"hsm-plan-{Guid.NewGuid():N}");
        public SongService Songs;
        public Song Grace, Assurance;
        public ServicePlanService Plan;

        public Fx()
        {
            Directory.CreateDirectory(Dir);
            Songs = new SongService(Path.Combine(Dir, "songs.json"));
            Grace = Songs.Save(null, "Amazing Grace", "", "", "[Verse 1]\nline one\n\n[Chorus]\nsing it");
            Assurance = Songs.Save(null, "Blessed Assurance", "", "", "only slide");
            Plan = new ServicePlanService(Songs, Kjv, Dir);
        }

        public ServicePlanService Reload() => new(Songs, Kjv, Dir);
        public string[] Titles => Plan.Items.Select(i => i.Title).ToArray();
    }

    [Fact]
    public void HoldsSongsReadingsAnnouncementsAndHeadings_InOrder_AndSurvivesRestart()
    {
        var f = new Fx();
        f.Plan.AddHeading("Worship");
        f.Plan.AddSong(f.Grace.Id);
        f.Plan.AddScripture("john 3:16");
        f.Plan.AddAnnouncement("Youth", "Friday at six");
        Assert.Equal(new[] { "Worship", "Amazing Grace", "John 3:16", "Youth" }, f.Titles);
        Assert.Equal(f.Titles, f.Reload().Items.Select(i => i.Title));
        Assert.Equal(ServicePlanService.DefaultName, f.Reload().Name);
    }

    [Fact]
    public void RefusesThingsThatDoNotExist()
    {
        var f = new Fx();
        Assert.Null(f.Plan.AddSong("nope"));
        Assert.Null(f.Plan.AddScripture("John 99:99"));
        Assert.Null(f.Plan.AddAnnouncement("", "  "));
        Assert.Null(f.Plan.AddHeading(" "));
        Assert.Empty(f.Plan.Items);
    }

    [Fact]
    public void InsertAfterTheSelectedItem_MoveAndRemove()
    {
        var f = new Fx();
        var a = f.Plan.AddHeading("A")!;
        var c = f.Plan.AddHeading("C")!;
        f.Plan.AddHeading("B", afterId: a.Id);
        Assert.Equal(new[] { "A", "B", "C" }, f.Titles);
        Assert.True(f.Plan.Move(c.Id, -1));
        Assert.Equal(new[] { "A", "C", "B" }, f.Titles);
        Assert.False(f.Plan.Move(a.Id, -1));
        Assert.True(f.Plan.Remove(c.Id));
        Assert.False(f.Plan.Remove(c.Id));
        Assert.Equal(new[] { "A", "B" }, f.Titles);
    }

    [Theory]
    [InlineData("John 3:16", PlanItemKind.Scripture, "John 3:16")]
    [InlineData("psalm 23:1-3", PlanItemKind.Scripture, "Psalm 23:1-3")]
    [InlineData("amazing", PlanItemKind.Song, "Amazing Grace")]
    [InlineData("Blessed Assurance", PlanItemKind.Song, "Blessed Assurance")]
    public void TypedText_BecomesTheRightKindOfItem(string typed, PlanItemKind kind, string title)
    {
        var item = new Fx().Plan.AddFromText(typed)!;
        Assert.Equal(kind, item.Kind);
        Assert.Equal(title, item.Title);
    }

    [Fact]
    public void TypedNonsense_AddsNothing()
    {
        var f = new Fx();
        Assert.Null(f.Plan.AddFromText("zzzz qqqq"));
        Assert.Null(f.Plan.AddFromText("   "));
        Assert.Empty(f.Plan.Items);
    }

    [Fact]
    public void Slides_ForEachKind()
    {
        var f = new Fx();
        Assert.Equal(new[] { "Verse 1", "Chorus" }, f.Plan.Slides(f.Plan.AddSong(f.Grace.Id)!).Select(s => s.Label));
        var verse = f.Plan.Slides(f.Plan.AddScripture("John 3:16")!);
        Assert.Contains("For God so loved", Assert.Single(verse).Text);
        Assert.Equal("Friday", Assert.Single(f.Plan.Slides(f.Plan.AddAnnouncement("Youth", "Friday")!)).Text);
        Assert.Empty(f.Plan.Slides(f.Plan.AddHeading("Worship")!));
    }

    [Fact]
    public void ALongReading_IsSplitIntoSlides_AndEachCanBeShownDirectly()
    {
        var f = new Fx();
        var item = f.Plan.AddScripture("Psalm 119:1-8")!;
        var slides = f.Plan.Slides(item);
        Assert.True(slides.Count > 1);
        var history = new HistoryService();
        var projection = new ProjectionController(history);
        var changes = 0; projection.SlideChanged += _ => changes++;
        Assert.True(f.Plan.Present(item, 1, projection));
        Assert.Equal(1, projection.Page);
        Assert.Equal(slides[1].Text, projection.CurrentPageText);
        Assert.Equal(1, changes);                              // one change on screen, not a flick through page 1
        Assert.False(f.Plan.Present(item, slides.Count, projection));
    }

    [Fact]
    public void Present_PutsTheRightThingOnScreen()
    {
        var f = new Fx();
        var projection = new ProjectionController(new HistoryService());
        var song = f.Plan.AddSong(f.Grace.Id)!;
        Assert.True(f.Plan.Present(song, 1, projection));
        var lyric = Assert.IsType<LyricSlide>(projection.Current);
        Assert.Equal(("Amazing Grace", "Chorus", 1, 2), (lyric.Title, lyric.Section, lyric.Index, lyric.Total));
        Assert.True(f.Plan.Present(f.Plan.AddAnnouncement("Youth", "Friday")!, 0, projection));
        Assert.IsType<AnnouncementSlide>(projection.Current);
        Assert.False(f.Plan.Present(f.Plan.AddHeading("Worship")!, 0, projection));
        Assert.IsType<AnnouncementSlide>(projection.Current);   // a heading never changes the screen
    }

    [Fact]
    public void ADeletedSong_StaysInThePlan_FlaggedAsMissing()
    {
        var f = new Fx();
        var item = f.Plan.AddSong(f.Grace.Id)!;
        f.Songs.Delete(f.Grace.Id);
        var (title, detail, missing) = f.Plan.Describe(Assert.Single(f.Plan.Items));
        Assert.True(missing);
        Assert.Equal("Amazing Grace", title);                  // the operator can see what was planned
        Assert.Contains("no longer", detail);
        Assert.Empty(f.Plan.Slides(item));
    }

    [Fact]
    public void SaveAs_New_Open()
    {
        var f = new Fx();
        f.Plan.AddSong(f.Grace.Id);
        Assert.True(f.Plan.SaveAs("Easter: morning / 9am"));    // characters that cannot be in a file name
        f.Plan.New("Next week");
        Assert.Empty(f.Plan.Items);
        Assert.Equal("Next week", f.Plan.Name);
        var saved = Assert.Single(f.Plan.Saved());
        Assert.True(f.Plan.Open(saved));
        Assert.Equal("Easter: morning / 9am", f.Plan.Name);
        Assert.Equal(new[] { "Amazing Grace" }, f.Titles);
        Assert.False(f.Plan.Open("never saved"));
        Assert.False(f.Plan.SaveAs("   "));
    }

    [Fact]
    public void TheOldSetList_IsCarriedOver_Once()
    {
        var f = new Fx();
        var dir = Path.Combine(Path.GetTempPath(), $"hsm-plan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "setlist.json"), $"{{\"songIds\":[\"{f.Assurance.Id}\",\"gone\",\"{f.Grace.Id}\"]}}");
        var plan = new ServicePlanService(f.Songs, Kjv, dir);
        Assert.Equal(new[] { "Blessed Assurance", "Amazing Grace" }, plan.Items.Select(i => i.Title));
        plan.New();
        Assert.Empty(new ServicePlanService(f.Songs, Kjv, dir).Items);     // not imported again
    }

    [Fact]
    public void Remote_ListsAndPlaysTheService()
    {
        var f = new Fx();
        f.Plan.AddHeading("Worship");
        f.Plan.AddScripture("John 3:16");
        f.Plan.AddSong(f.Grace.Id);
        var api = new RemoteApi(new ProjectionController(new HistoryService()), Kjv, f.Songs,
            new SettingsService(Path.Combine(f.Dir, "settings.json")), f.Plan);
        HttpResponse Get(string path) => api.Handle(new HttpRequest("GET", path, new Dictionary<string, string>(), new Dictionary<string, string>()));
        string State(string p) => JsonDocument.Parse(api.StateJson()).RootElement.GetProperty(p).GetString()!;

        var all = JsonDocument.Parse(Get("/api/service").Body).RootElement;
        Assert.Equal("Sunday service", all.GetProperty("name").GetString());
        Assert.Equal(3, all.GetProperty("items").GetArrayLength());

        Assert.Equal(200, Get("/api/service/play/2").Status);
        Assert.Equal("scripture", State("type"));
        Assert.Equal(200, Get("/api/service/play/3").Status);
        Assert.Equal("Amazing Grace", State("title"));
        Assert.Equal(404, Get("/api/service/play/1").Status);       // a heading has nothing to show
        Assert.Equal(404, Get("/api/service/play/9").Status);

        var songs = JsonDocument.Parse(Get("/api/setlist").Body).RootElement;     // songs only, as before
        Assert.Equal(1, songs.GetArrayLength());
        Assert.Equal(200, Get("/api/setlist/play/1").Status);
        Assert.Equal(404, Get("/api/setlist/play/2").Status);
    }
}
