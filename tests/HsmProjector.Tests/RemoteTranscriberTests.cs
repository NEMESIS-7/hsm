using System.Net;
using HsmProjector.Core.Services;
using HsmProjector.Core.Voice;
using Xunit;

namespace HsmProjector.Tests;

public class RemoteTranscriberTests
{
    private sealed class Server : HttpMessageHandler
    {
        public HttpStatusCode Status = HttpStatusCode.OK;
        public string Body = "{\"text\":\" Turn to Romans 8:28. \"}";
        public bool Offline;
        public string? Url, Auth, Sent;
        public TimeSpan? RetryAfter;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            if (Offline) throw new HttpRequestException("no network");
            Url = r.RequestUri!.ToString();
            Auth = r.Headers.Authorization?.ToString();
            Sent = await r.Content!.ReadAsStringAsync(ct);
            var res = new HttpResponseMessage(Status) { Content = new StringContent(Body) };
            if (RetryAfter is { } wait) res.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(wait);
            return res;
        }
    }

    private static RemoteTranscriber Make(Server s, string address = "", string model = "") => new(address, " key123 ", model, new HttpClient(s));

    [Fact]
    public async Task SendsAWavToGroqByDefault_AndReturnsTheText()
    {
        var s = new Server();
        Assert.Equal("Turn to Romans 8:28.", await Make(s).TranscribeAsync(new byte[3200], default));
        Assert.Equal("https://api.groq.com/openai/v1/audio/transcriptions", s.Url);
        Assert.Equal("Bearer key123", s.Auth);
        Assert.Contains("whisper-large-v3", s.Sent);
        Assert.Contains("RIFF", s.Sent);
        Assert.Contains("phrase.wav", s.Sent);
    }

    [Fact]
    public async Task YourOwnServer_JustNeedsItsAddress()
    {
        var s = new Server();
        await Make(s, "https://my-pod.example/v1/", "my-model").TranscribeAsync(new byte[320], default);
        Assert.Equal("https://my-pod.example/v1/audio/transcriptions", s.Url);
        Assert.Contains("my-model", s.Sent);
    }

    [Fact]
    public void AnUnencryptedInternetAddress_IsRefused()
    {
        Assert.Throws<ArgumentException>(() => new RemoteTranscriber("http://example.com/v1", "k", ""));
        _ = new RemoteTranscriber("http://localhost:8000/v1", "k", "");      // a server on this computer is fine
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, true, "key")]
    [InlineData(HttpStatusCode.NotFound, true, "address or model")]
    [InlineData(HttpStatusCode.TooManyRequests, false, "limit")]
    [InlineData(HttpStatusCode.InternalServerError, false, "500")]
    public async Task Refusals_AreExplained(HttpStatusCode code, bool permanent, string says)
    {
        var ex = await Assert.ThrowsAsync<CloudTranscriptionException>(() => Make(new Server { Status = code }).TranscribeAsync(new byte[320], default));
        Assert.Equal(permanent, ex.Permanent);
        Assert.Contains(says, ex.Message);
    }

    [Fact]
    public async Task RetryAfter_IsHonoured_AndNoInternetIsExplained()
    {
        var limited = await Assert.ThrowsAsync<CloudTranscriptionException>(() =>
            Make(new Server { Status = HttpStatusCode.TooManyRequests, RetryAfter = TimeSpan.FromSeconds(7) }).TranscribeAsync(new byte[320], default));
        Assert.Equal(TimeSpan.FromSeconds(7), limited.RetryAfter);
        var offline = await Assert.ThrowsAsync<CloudTranscriptionException>(() => Make(new Server { Offline = true }).TranscribeAsync(new byte[320], default));
        Assert.Contains("internet", offline.Message);
        var junk = await Assert.ThrowsAsync<CloudTranscriptionException>(() => Make(new Server { Body = "<html>" }).TranscribeAsync(new byte[320], default));
        Assert.Contains("couldn't read", junk.Message);
    }

    private sealed class Local : IPhraseTranscriber
    {
        public int Calls;
        public Task<string> TranscribeAsync(byte[] pcm, CancellationToken ct) { Calls++; return Task.FromResult("local words"); }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task FallsBackToThisComputer_LeavesTheCloudAlone_ThenReturnsToIt()
    {
        var server = new Server { Status = HttpStatusCode.TooManyRequests, RetryAfter = TimeSpan.FromSeconds(60) };
        var local = new Local();
        var now = new DateTime(2026, 1, 1);
        var notes = new List<string>();
        var f = new FallbackTranscriber(Make(server), Task.FromResult<IPhraseTranscriber?>(local), notes.Add, () => now);

        Assert.Equal("local words", await f.TranscribeAsync(new byte[320], default));
        server.Url = null;
        Assert.Equal("local words", await f.TranscribeAsync(new byte[320], default));
        Assert.Null(server.Url);                                   // not asked again during the wait
        Assert.Single(notes);                                      // said once

        server.Status = HttpStatusCode.OK;
        now += TimeSpan.FromSeconds(61);
        Assert.Equal("Turn to Romans 8:28.", await f.TranscribeAsync(new byte[320], default));
        Assert.Equal(2, notes.Count);
        Assert.Contains("working again", notes[1]);
        Assert.Equal(2, local.Calls);
    }

    [Fact]
    public async Task ABadKey_IsNotRetried_AndWithNoLocalEngineThePhraseIsSkipped()
    {
        var server = new Server { Status = HttpStatusCode.Unauthorized };
        var notes = new List<string>();
        var now = new DateTime(2026, 1, 1);
        var f = new FallbackTranscriber(Make(server), Task.FromResult<IPhraseTranscriber?>(null), notes.Add, () => now);
        Assert.Equal("", await f.TranscribeAsync(new byte[320], default));
        server.Url = null;
        now += TimeSpan.FromDays(1);
        Assert.Equal("", await f.TranscribeAsync(new byte[320], default));
        Assert.Null(server.Url);
        Assert.Contains("basic captions", Assert.Single(notes));
    }

    [Fact]
    public void CloudIsOffByDefault()
    {
        var c = new CloudSpeechSettings();
        Assert.False(c.Enabled);
        Assert.Equal("", c.ApiKey);
        Assert.Equal(RemoteTranscriber.DefaultModel, c.Model);
    }
}
