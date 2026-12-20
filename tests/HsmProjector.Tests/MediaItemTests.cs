using System.Text.Json;
using HsmProjector.Core.Bible;
using HsmProjector.Core.Projection;
using HsmProjector.Core.Remote;
using HsmProjector.Core.Services;
using Xunit;

namespace HsmProjector.Tests;

public class MediaItemTests
{
    private sealed class Fx
    {
        public string Dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"hsm-mi-{Guid.NewGuid():N}")).FullName;
        public MediaLibrary Media;
        public SongService Songs;
        public ServicePlanService Plan;
        public MediaItem Video, Picture;

        public Fx()
        {
            Media = new MediaLibrary(Path.Combine(Dir, "media"));
            foreach (var name in new[] { "welcome.mp4", "flyer.png" }) File.WriteAllBytes(Path.Combine(Dir, name), new byte[] { 1 });
            Video = Media.Add(Path.Combine(Dir, "welcome.mp4"))!;
            Picture = Media.Add(Path.Combine(Dir, "flyer.png"))!;
            Songs = new SongService(Path.Combine(Dir, "songs.json"));
            Plan = new ServicePlanService(Songs, new BibleService(), Dir, Media);
        }
    }

    [Fact]
    public void PicturesAndVideosCanBeItems_GradientsCannot()
    {
        var f = new Fx();
        Assert.Equal("welcome", f.Plan.AddMedia(f.Video.Id)!.Title);
        Assert.NotNull(f.Plan.AddMedia(f.Picture.Id));
        Assert.Null(f.Plan.AddMedia("builtin:dusk"));
        Assert.Null(f.Plan.AddMedia("nope.mp4"));
        Assert.Equal(new[] { "Video · plays with sound", "Picture" }, f.Plan.Items.Select(i => f.Plan.Describe(i).Detail));
        var reloaded = new ServicePlanService(f.Songs, new BibleService(), f.Dir, f.Media);
        Assert.Equal(new[] { PlanItemKind.Media, PlanItemKind.Media }, reloaded.Items.Select(i => i.Kind));
    }

    [Fact]
    public void Presenting_PutsTheMediaOnScreen_AndBlankBringsItBack()
    {
        var f = new Fx();
        var item = f.Plan.AddMedia(f.Video.Id)!;
        var projection = new ProjectionController(new HistoryService());
        Assert.True(f.Plan.Present(item, 0, projection));
        var slide = Assert.IsType<MediaSlide>(projection.Current);
        Assert.Equal((f.Video.Id, "welcome", true), (slide.MediaId, slide.Name, slide.IsVideo));
        projection.ToggleBlank();
        projection.ToggleBlank();
        Assert.Equal(slide, projection.Current);
        Assert.Equal("", BackgroundRules.For(slide, "builtin:dusk", new BackgroundSettings()));   // no background behind it

        var api = new RemoteApi(projection, new BibleService(), f.Songs, new SettingsService(Path.Combine(f.Dir, "s.json")), f.Plan);
        Assert.Equal("media", JsonDocument.Parse(api.StateJson()).RootElement.GetProperty("type").GetString());
    }

    [Fact]
    public void ADeletedFile_IsFlagged_AndShowsNothing()
    {
        var f = new Fx();
        var item = f.Plan.AddMedia(f.Picture.Id)!;
        var changes = 0; f.Plan.Changed += () => changes++;
        Assert.True(f.Media.Delete(f.Picture.Id));
        Assert.True(changes > 0);
        Assert.True(f.Plan.Describe(item).Missing);
        Assert.Empty(f.Plan.Slides(item));
        Assert.False(f.Plan.Present(item, 0, new ProjectionController(new HistoryService())));
    }
}
