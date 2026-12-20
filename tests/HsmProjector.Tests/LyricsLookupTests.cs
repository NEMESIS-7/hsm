using HsmProjector.Core.Services;
using HsmProjector.Core.Songs;
using Xunit;

namespace HsmProjector.Tests;

public class LyricsToSlidesTests
{
    private const string Amazing =
        "Amazing grace how sweet the sound\nThat saved a wretch like me\nI once was lost, but now I'm found\nWas blind, but now I see\n\n" +
        "My chains are gone, I've been set free\nMy God, my Savior has ransomed me\nAnd like a flood His mercy reigns\nUnending love\nAmazing grace\n\n" +
        "The Lord has promised good to me\nHis word my hope secures\nHe will my shield and portion be\nAs long as life endures\n\n" +
        "My chains are gone, I've been set free\nMy God, my Savior has ransomed me\nAnd like a flood His mercy reigns\nUnending love\nAmazing grace";

    [Fact]
    public void RepeatedStanza_IsLabelledChorus_OthersAreNumberedVerses()
    {
        var slides = SongService.ParseLyrics(LyricsToSlides.Build(Amazing));
        // Collapse "Chorus (1)", "Chorus (2)" parts back to the section name, then consecutive repeats.
        var sections = new List<string>();
        foreach (var name in slides.Select(s => s.Label.Split(" (")[0]))
            if (sections.Count == 0 || sections[^1] != name) sections.Add(name);
        Assert.Equal(new[] { "Verse 1", "Chorus", "Verse 2", "Chorus" }, sections);
    }

    [Fact]
    public void LongStanza_IsSplitIntoSlidesOfAtMostFourLines()
    {
        var slides = SongService.ParseLyrics(LyricsToSlides.Build(Amazing));
        Assert.All(slides, s => Assert.True(s.Text.Split('\n').Length <= 4, s.Label + ": " + s.Text));
        // the 5-line chorus becomes two slides (3 + 2), twice
        Assert.Equal(2, slides.Count(s => s.Label.StartsWith("Chorus")) / 2);
    }

    [Fact]
    public void ShortStanza_StaysOneSlide() =>
        Assert.Single(SongService.ParseLyrics(LyricsToSlides.Build("one\ntwo\nthree\nfour")));

    [Fact]
    public void ExistingSectionTags_AreStripped_NotDuplicated()
    {
        var text = LyricsToSlides.Build("[Verse 1]\nline a\nline b\n\n[Chorus]\nline c\nline d");
        Assert.Equal(2, SongService.ParseLyrics(text).Count);
        Assert.DoesNotContain("[Verse 1]\n[Verse", text);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \n\n  ")]
    public void Empty_GivesEmpty(string? input) => Assert.Equal("", LyricsToSlides.Build(input));

    [Fact]
    public void NoRepeats_AllVerses()
    {
        var slides = SongService.ParseLyrics(LyricsToSlides.Build("a1\na2\n\nb1\nb2\n\nc1\nc2"));
        Assert.Equal(new[] { "Verse 1", "Verse 2", "Verse 3" }, slides.Select(s => s.Label));
    }
}

public class LrclibParsingTests
{
    private const string Json = """
        [
          {"id":1,"trackName":"Amazing Grace","artistName":"Chris Tomlin","albumName":"Night of Joy","duration":265.0,"instrumental":false,"plainLyrics":"Amazing grace\nhow sweet","syncedLyrics":"[00:01.00] x"},
          {"id":2,"trackName":"Amazing Grace","artistName":"Chris Tomlin","albumName":"Other Album","duration":267,"instrumental":false,"plainLyrics":"Amazing grace\nhow sweet"},
          {"id":3,"trackName":"Amazing Grace (Instrumental)","artistName":"X","albumName":"","duration":100,"instrumental":true,"plainLyrics":null},
          {"id":4,"trackName":"Empty","artistName":"Y","albumName":"","duration":10,"instrumental":false,"plainLyrics":""}
        ]
        """;

    [Fact]
    public void Parse_KeepsRealLyrics_DropsInstrumentalEmptyAndDuplicates()
    {
        var r = LrclibService.ParseSearch(Json);
        var c = Assert.Single(r);
        Assert.Equal("Amazing Grace", c.Title);
        Assert.Equal("Chris Tomlin", c.Artist);
        Assert.Equal("4:25", c.Duration);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{}")]
    public void Parse_BadInput_ReturnsEmpty(string json) => Assert.Empty(LrclibService.ParseSearch(json));

    [Fact]
    public void SearchUrl_EscapesAndUsesTitleAndArtist() =>
        Assert.Equal("https://lrclib.net/api/search?track_name=Great%20Is%20Thy%20Faithfulness&artist_name=Chisholm%20%26%20Sons",
            LrclibService.BuildSearchUrl("Great Is Thy Faithfulness", "Chisholm & Sons"));

    [Fact]
    public async Task OfflineServer_ThrowsSoTheUiCanShowAMessage()
    {
        var svc = new LrclibService(new HttpClient(new FailingHandler()));
        await Assert.ThrowsAsync<HttpRequestException>(() => svc.SearchAsync("x", "y"));
    }

    private sealed class FailingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            throw new HttpRequestException("offline");
    }
}

public class LyricLookupSettingsTests
{
    [Fact] public void DefaultsBlockLookupUntilLicenceConfirmed()
    {
        var s = new LyricLookupSettings();
        Assert.True(s.OnlineLookupEnabled);
        Assert.False(s.ChurchHoldsLicence);
        Assert.False(s.CanLookUp);
        s.ChurchHoldsLicence = true;
        Assert.True(s.CanLookUp);
        s.OnlineLookupEnabled = false;
        Assert.False(s.CanLookUp);
    }
}

public class LrclibLiveTests
{
    // Network test: runs only when HSM_LIVE=1 so the normal suite stays offline.
    [Fact]
    public async Task Live_AmazingGrace_ReturnsSlides()
    {
        if (Environment.GetEnvironmentVariable("HSM_LIVE") != "1") return;
        var found = await new LrclibService().SearchAsync("Amazing Grace", "Chris Tomlin");
        Assert.NotEmpty(found);
        var slides = HsmProjector.Core.Services.SongService.ParseLyrics(LyricsToSlides.Build(found[0].PlainLyrics));
        Assert.True(slides.Count >= 4);
        Assert.All(slides, s => Assert.True(s.Text.Split('\n').Length <= 4));
        Console.WriteLine(string.Join("\n", slides.Select(s => $"{s.Label}: {s.Text.Replace('\n', '/')}")));
    }
}

public class SongIdDiagnosticsTests
{
    private sealed class StatusHandler : HttpMessageHandler
    {
        private readonly System.Net.HttpStatusCode _code;
        public StatusHandler(System.Net.HttpStatusCode code) => _code = code;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(_code) { Content = new StringContent("{}") });
    }

    private static byte[] Wav(int seconds) => WavUtil.FromPcm16(new byte[44100 * 2 * seconds], 44100);

    [Fact]
    public async Task NoKeysSaved_SaysSo()
    {
        var r = await new SongIdentificationService(new HttpClient(new StatusHandler(System.Net.HttpStatusCode.OK)))
            .IdentifyAsync(Wav(2), new AppSettings(), Array.Empty<Song>());
        Assert.False(r.Found);
        Assert.Contains("Save settings", r.Notes);
    }

    [Theory]
    [InlineData(System.Net.HttpStatusCode.Forbidden, "rejected")]
    [InlineData(System.Net.HttpStatusCode.Unauthorized, "rejected")]
    [InlineData(System.Net.HttpStatusCode.TooManyRequests, "limit")]
    public async Task ShazamHttpErrors_AreExplained(System.Net.HttpStatusCode code, string expected)
    {
        var settings = new AppSettings(); settings.Rapidapi.Key = "k";
        var r = await new SongIdentificationService(new HttpClient(new StatusHandler(code)))
            .IdentifyAsync(Wav(2), settings, Array.Empty<Song>());
        Assert.False(r.Found);
        Assert.Contains("Shazam", r.Notes);
        Assert.Contains(expected, r.Notes);
    }

    [Fact]
    public async Task ShazamNoMatch_SaysNoMatchNotAnError()
    {
        var settings = new AppSettings(); settings.Rapidapi.Key = "k";
        var r = await new SongIdentificationService(new HttpClient(new StatusHandler(System.Net.HttpStatusCode.OK)))
            .IdentifyAsync(Wav(2), settings, Array.Empty<Song>());
        Assert.Contains("no match", r.Notes);
    }

    [Fact]
    public void AcrCloud_BadKeyStatus_IsAnErrorButNoResultIsNot()
    {
        var bad = System.Text.Json.Nodes.JsonNode.Parse("""{"status":{"code":3001,"msg":"Invalid AccessKey"}}""");
        Assert.Throws<AcrCloudException>(() => SongIdentificationService.ParseAcrCloud(bad));
        var none = System.Text.Json.Nodes.JsonNode.Parse("""{"status":{"code":1001,"msg":"No result"}}""");
        Assert.Null(SongIdentificationService.ParseAcrCloud(none));
    }

    [Fact]
    public async Task ShazamSample_IsTrimmedToFiveSeconds()
    {
        int bodyChars = 0;
        var settings = new AppSettings(); settings.Rapidapi.Key = "k";
        var handler = new CaptureHandler(b => bodyChars = b.Length);
        await new SongIdentificationService(new HttpClient(handler)).IdentifyAsync(Wav(10), settings, Array.Empty<Song>());
        Assert.InRange(bodyChars, 1, (int)(44100 * 2 * 5 * 4 / 3.0) + 8);   // base64 of ≤ 5 s
    }

    private sealed class CaptureHandler : HttpMessageHandler
    {
        private readonly Action<string> _on;
        public CaptureHandler(Action<string> on) => _on = on;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            _on(await r.Content!.ReadAsStringAsync(ct));
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("{}") };
        }
    }
}

public class LyricPickBestTests
{
    private static LyricCandidate C(string title, string artist, string album = "") => new(title, artist, album, 200, "x");

    [Fact]
    public void ExactTitleAndArtist_BeatsRemixAndOtherArtists()
    {
        var found = new[]
        {
            C("Before You Go (Remix)", "Lewis Capaldi", "Before You Go (Edessa Remix)"),
            C("Before You Go", "Some Cover Band"),
            C("Before You Go", "Lewis Capaldi", "Divinely Uninspired"),
        };
        Assert.Equal(2, LrclibService.PickBest(found, "Before You Go", "Lewis Capaldi"));
    }

    [Fact]
    public void FallsBackToFirst_WhenNothingMatchesWell() =>
        Assert.Equal(0, LrclibService.PickBest(new[] { C("Aaa", "X"), C("Bbb", "Y") }, "Zzz", ""));

    [Fact]
    public void Empty_ReturnsMinusOne() => Assert.Equal(-1, LrclibService.PickBest(Array.Empty<LyricCandidate>(), "a", "b"));

    [Fact]
    public void PunctuationAndCase_AreIgnored() =>
        Assert.Equal(1, LrclibService.PickBest(new[] { C("Other Song", "Q"), C("Great Is Thy Faithfulness!", "Chisholm") }, "great is thy faithfulness", ""));
}
