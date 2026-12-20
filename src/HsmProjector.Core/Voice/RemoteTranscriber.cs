using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using HsmProjector.Core.Songs;

namespace HsmProjector.Core.Voice;

/// <summary>The cloud service refused or could not be reached. The message is written for the operator.</summary>
public sealed class CloudTranscriptionException : Exception
{
    public CloudTranscriptionException(string message, TimeSpan retryAfter, bool permanent = false) : base(message)
    {
        RetryAfter = retryAfter;
        Permanent = permanent;
    }

    /// <summary>How long to leave the service alone before trying again.</summary>
    public TimeSpan RetryAfter { get; }
    /// <summary>Trying again won't help until the operator changes something (wrong key or address).</summary>
    public bool Permanent { get; }
}

/// <summary>
/// Sends one phrase to a speech-to-text server that speaks the OpenAI "audio/transcriptions" format: Groq by default, or a
/// server you run yourself (e.g. a Whisper server on a rented GPU) by changing the address. Only speech is sent, one phrase
/// at a time.
/// </summary>
public sealed class RemoteTranscriber : IPhraseTranscriber
{
    public const string GroqAddress = "https://api.groq.com/openai/v1";
    public const string DefaultModel = "whisper-large-v3";

    private readonly HttpClient _http;
    private readonly Uri _endpoint;
    private readonly string _key;
    private readonly string _model;

    public RemoteTranscriber(string address, string key, string model, HttpClient? http = null)
    {
        var root = (string.IsNullOrWhiteSpace(address) ? GroqAddress : address.Trim()).TrimEnd('/');
        _endpoint = new Uri(root + "/audio/transcriptions");
        // The key and the audio must not cross the internet unencrypted.
        if (_endpoint.Scheme != Uri.UriSchemeHttps && !_endpoint.IsLoopback)
            throw new ArgumentException("The server address must start with https://");
        _key = key.Trim();
        _model = string.IsNullOrWhiteSpace(model) ? DefaultModel : model.Trim();
        // Shorter than the caption engine's "too slow" limit (6 s), so a slow link hands over to the local engine instead.
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
    }

    public async Task<string> TranscribeAsync(byte[] pcm16kMono, CancellationToken ct)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(WavUtil.FromPcm16(pcm16kMono, 16000));
        file.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(file, "file", "phrase.wav");
        form.Add(new StringContent(_model), "model");
        form.Add(new StringContent("en"), "language");
        form.Add(new StringContent("json"), "response_format");
        form.Add(new StringContent("0"), "temperature");

        using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint) { Content = form };
        if (_key.Length > 0) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _key);

        HttpResponseMessage response;
        try { response = await _http.SendAsync(request, ct); }
        catch (HttpRequestException)
        {
            throw new CloudTranscriptionException("Can't reach the cloud service (check the internet).", TimeSpan.FromSeconds(30));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new CloudTranscriptionException("The cloud service took too long to answer.", TimeSpan.FromSeconds(20));
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode) throw Refusal(response);
            var body = await response.Content.ReadAsStringAsync(ct);
            try { return JsonNode.Parse(body)?["text"]?.GetValue<string>()?.Trim() ?? ""; }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException)
            {
                throw new CloudTranscriptionException("The cloud service sent an answer the app couldn't read.", TimeSpan.FromSeconds(30));
            }
        }
    }

    private static CloudTranscriptionException Refusal(HttpResponseMessage r) => r.StatusCode switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
            new("The cloud service rejected the key.", TimeSpan.Zero, permanent: true),
        HttpStatusCode.NotFound =>
            new("The cloud address or model name is wrong.", TimeSpan.Zero, permanent: true),
        HttpStatusCode.TooManyRequests =>
            new("The cloud service's usage limit was reached.", r.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(60)),
        _ => new($"The cloud service answered {(int)r.StatusCode}.", TimeSpan.FromSeconds(30)),
    };

    public ValueTask DisposeAsync()
    {
        _http.Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// Cloud first, the computer's own engine whenever the cloud can't be used: no internet, a limit reached, a bad key. After a
/// failure the cloud is left alone for a while, then tried again. Without a local engine the failed phrase is skipped (the
/// caption keeps the fast engine's words).
/// </summary>
public sealed class FallbackTranscriber : IPhraseTranscriber
{
    private readonly IPhraseTranscriber _cloud;
    private readonly Task<IPhraseTranscriber?> _local;
    private readonly Action<string> _notify;
    private readonly Func<DateTime> _now;
    private DateTime _retryAt = DateTime.MinValue;
    private bool _cloudDown;

    public FallbackTranscriber(IPhraseTranscriber cloud, Task<IPhraseTranscriber?> local, Action<string> notify, Func<DateTime>? clock = null)
    {
        _cloud = cloud;
        _local = local;                       // loading in the background from the start, so it is ready when needed
        _notify = notify;
        _now = clock ?? (() => DateTime.UtcNow);
    }

    public async Task<string> TranscribeAsync(byte[] pcm16kMono, CancellationToken ct)
    {
        if (_now() >= _retryAt)
        {
            try
            {
                var text = await _cloud.TranscribeAsync(pcm16kMono, ct);
                if (_cloudDown) { _cloudDown = false; _notify("Cloud captions are working again."); }
                return text;
            }
            catch (CloudTranscriptionException ex)
            {
                _retryAt = ex.Permanent ? DateTime.MaxValue : _now() + ex.RetryAfter;
                if (!_cloudDown)                                   // say it once, not on every phrase
                {
                    _cloudDown = true;
                    var backup = _local.IsCompletedSuccessfully && _local.Result is null ? "basic captions" : "this computer's Whisper";
                    _notify($"{ex.Message} Using {backup} for now.");
                }
            }
        }
        var local = await _local;
        return local is null ? "" : await local.TranscribeAsync(pcm16kMono, ct);
    }

    public async ValueTask DisposeAsync()
    {
        await _cloud.DisposeAsync();
        // The local engine may still be loading: free it when it arrives rather than making the operator wait on Stop.
        _ = _local.ContinueWith(async t => { if (t.IsCompletedSuccessfully && t.Result is { } l) await l.DisposeAsync(); },
            TaskScheduler.Default);
    }
}
