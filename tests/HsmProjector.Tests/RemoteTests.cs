using System.Text.Json;
using HsmProjector.Core.Bible;
using HsmProjector.Core.Projection;
using HsmProjector.Core.Remote;
using HsmProjector.Core.Services;
using HsmProjector.Core.Storage;
using Xunit;

namespace HsmProjector.Tests;

public class RemoteApiTests
{
    private sealed class Fixture
    {
        public ProjectionController Projection = new(new HistoryService());
        public BibleService Bible = new();
        public SongService Songs = new(Path.Combine(Path.GetTempPath(), $"hsm-songs-{Guid.NewGuid():N}.json"));
        public SettingsService Settings = new(Path.Combine(Path.GetTempPath(), $"hsm-set-{Guid.NewGuid():N}.json"));
        public RemoteApi Api;
        public Song Song;

        public Fixture()
        {
            Bible.LoadTranslationFromFile("kjv", Path.Combine(AppPaths.ResolveDataDir(), "kjv.json"));
            Song = Songs.Save(null, "Amazing Grace", "", "Chris Tomlin", "[Verse 1]\nline a\nline b\n\n[Chorus]\nsing it\n\n[Verse 2]\nlast one");
            Api = new RemoteApi(Projection, Bible, Songs, Settings);
        }

        public HttpResponse Get(string pathAndQuery)
        {
            var q = pathAndQuery.IndexOf('?');
            var path = q < 0 ? pathAndQuery : pathAndQuery[..q];
            var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (q >= 0)
                foreach (var kv in pathAndQuery[(q + 1)..].Split('&'))
                {
                    var p = kv.Split('=', 2);
                    query[Uri.UnescapeDataString(p[0])] = p.Length > 1 ? Uri.UnescapeDataString(p[1]) : "";
                }
            return Api.Handle(new HttpRequest("GET", path, query, new Dictionary<string, string>()));
        }

        public JsonElement Json(HttpResponse r) => JsonDocument.Parse(r.Body).RootElement;
    }

    [Fact]
    public void State_Standby_ThenScripture()
    {
        var f = new Fixture();
        Assert.Equal("standby", f.Json(f.Get("/api/state")).GetProperty("type").GetString());

        f.Get("/api/project?ref=John%203:16");
        var s = f.Json(f.Get("/api/state"));
        Assert.Equal("scripture", s.GetProperty("type").GetString());
        Assert.Equal("John 3:16", s.GetProperty("reference").GetString());
        Assert.Contains("For God so loved the world", s.GetProperty("text").GetString());
        Assert.Equal("hsm-dark", s.GetProperty("theme").GetProperty("name").GetString());
    }

    [Fact]
    public void Display_ServesThePage()
    {
        var r = new Fixture().Get("/display");
        Assert.Equal(200, r.Status);
        Assert.Contains("EventSource('/events')", System.Text.Encoding.UTF8.GetString(r.Body));
    }

    [Fact]
    public void BlankLogoClear_Work()
    {
        var f = new Fixture();
        f.Get("/api/blank");
        Assert.Equal("blank", f.Json(f.Get("/api/state")).GetProperty("type").GetString());
        f.Get("/api/logo");
        Assert.Equal("logo", f.Json(f.Get("/api/state")).GetProperty("type").GetString());
        f.Get("/api/clear");
        Assert.Equal("standby", f.Json(f.Get("/api/state")).GetProperty("type").GetString());
    }

    [Fact]
    public void Song_SlideAndNextPrev_StepThroughTheSong()
    {
        var f = new Fixture();
        var r = f.Get($"/api/song/{f.Song.Id}/slide/1");
        Assert.Equal(200, r.Status);
        Assert.Equal("Verse 1", f.Json(f.Get("/api/state")).GetProperty("section").GetString());

        f.Get("/api/next");
        Assert.Equal("Chorus", f.Json(f.Get("/api/state")).GetProperty("section").GetString());
        f.Get("/api/next"); f.Get("/api/next"); f.Get("/api/next");           // clamps at the last slide
        Assert.Equal("Verse 2", f.Json(f.Get("/api/state")).GetProperty("section").GetString());
        f.Get("/api/prev");
        Assert.Equal("Chorus", f.Json(f.Get("/api/state")).GetProperty("section").GetString());
    }

    [Fact]
    public void NextOnLongVerse_PagesThroughIt()
    {
        var f = new Fixture();
        f.Get("/api/project?ref=Psalm%20119:1-8");                            // long enough to be split into pages
        var before = f.Json(f.Get("/api/state"));
        if (before.GetProperty("pageCount").GetInt32() > 1)
        {
            f.Get("/api/next");
            Assert.Equal(1, f.Json(f.Get("/api/state")).GetProperty("page").GetInt32());
        }
    }

    [Theory]
    [InlineData("/api/project")]                    // missing ref
    [InlineData("/api/project?ref=Nonsense%2099:99")]
    [InlineData("/api/song/nope/slide/1")]
    [InlineData("/api/bogus")]
    public void BadRequests_AreRefusedCleanly(string path)
    {
        var r = new Fixture().Get(path);
        Assert.InRange(r.Status, 400, 404);
        Assert.False(JsonDocument.Parse(r.Body).RootElement.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public void NextWithNothingShowing_IsAnErrorNotACrash() => Assert.Equal(400, new Fixture().Get("/api/next").Status);

    [Fact]
    public void SongSearch_ReturnsMatches()
    {
        var f = new Fixture();
        var list = f.Json(f.Get("/api/songs?q=grace"));
        Assert.Equal("Amazing Grace", list[0].GetProperty("title").GetString());
        Assert.Equal(3, list[0].GetProperty("slides").GetInt32());
    }

    [Fact]
    public void OnLan_ControlNeedsTheToken_ButStateAndDisplayStayReadable()
    {
        var f = new Fixture();
        f.Api.Lan = true;
        f.Settings.Current.Network.AccessToken = "s3cret";

        Assert.Equal(200, f.Get("/api/state").Status);
        Assert.Equal(200, f.Get("/display").Status);
        Assert.Equal(401, f.Get("/api/blank").Status);
        Assert.Equal(401, f.Get("/api/blank?token=wrong").Status);
        Assert.Equal(200, f.Get("/api/blank?token=s3cret").Status);
    }

    [Fact]
    public void OnLan_WithNoTokenConfigured_ControlIsRefused()
    {
        var f = new Fixture();
        f.Api.Lan = true;
        Assert.Equal(401, f.Get("/api/blank").Status);
    }

    [Fact]
    public void LocalOnly_NeedsNoToken() => Assert.Equal(200, new Fixture().Get("/api/blank").Status);

    [Fact]
    public void WpfColours_BecomeCss()
    {
        Assert.Equal("#0A0A0A", RemoteApi.Css("#0A0A0A"));
        Assert.Equal("rgba(240,237,232,0.549)", RemoteApi.Css("#8CF0EDE8"));
    }

    [Fact]
    public void NetworkOutput_IsOffByDefault()
    {
        var n = new NetworkSettings();
        Assert.False(n.Enabled);
        Assert.False(n.AllowLan);
        Assert.Equal("", n.AccessToken);
    }
}

public class MiniHttpServerTests
{
    [Fact]
    public async Task ServesRequests_AndPushesLiveEvents()
    {
        var projection = new ProjectionController(new HistoryService());
        var bible = new BibleService();
        bible.LoadTranslationFromFile("kjv", Path.Combine(AppPaths.ResolveDataDir(), "kjv.json"));
        var settings = new SettingsService(Path.Combine(Path.GetTempPath(), $"hsm-set-{Guid.NewGuid():N}.json"));
        settings.Current.Network.Enabled = true;
        settings.Current.Network.Port = 0;                                 // any free port

        using var host = new RemoteHost(projection, bible,
            new SongService(Path.Combine(Path.GetTempPath(), $"hsm-songs-{Guid.NewGuid():N}.json")), settings);
        Assert.Null(host.Apply());
        Assert.True(host.Running);

        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{host.Port}") };
        var state = await http.GetStringAsync("/api/state");
        Assert.Contains("\"type\":\"standby\"", state);

        // open the live stream like OBS's browser source does
        using var stream = await http.GetStreamAsync("/events");
        using var reader = new StreamReader(stream);
        var first = await ReadDataLine(reader);
        Assert.Contains("standby", first);

        await http.GetStringAsync("/api/project?ref=Romans%208:28");
        var pushed = await ReadDataLine(reader);
        Assert.Contains("Romans 8:28", pushed);

        Assert.Contains("HSM Projector", await http.GetStringAsync("/"));
        var bad = await http.GetAsync("/nope");
        Assert.Equal(System.Net.HttpStatusCode.NotFound, bad.StatusCode);
    }

    private static async Task<string> ReadDataLine(StreamReader reader)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (true)
        {
            var line = await reader.ReadLineAsync(cts.Token) ?? throw new IOException("stream closed");
            if (line.StartsWith("data: ")) return line[6..];
        }
    }

    [Fact]
    public void BindsToLoopbackOnlyByDefault()
    {
        using var server = new MiniHttpServer();
        server.Start(0, lan: false);
        Assert.False(server.Lan);
        Assert.True(server.Running);
        server.Stop();
        Assert.False(server.Running);
    }
}
