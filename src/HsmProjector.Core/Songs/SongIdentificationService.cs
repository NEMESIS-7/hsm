using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using HsmProjector.Core.Services;

namespace HsmProjector.Core.Songs;

/// <summary>ACRCloud answered, but with an error status (bad key, quota, bad host…).</summary>
public sealed class AcrCloudException : Exception
{
    public AcrCloudException(string message) : base(message) { }
}

public enum IdState { Recording, Processing, Escalating, Done, Error }

public sealed record IdStatus(IdState State, int Tier);

/// <param name="Notes">When nothing was found: why (no keys saved, key rejected, quota used up, no match…), for the operator.</param>
public sealed record IdResult(bool Found, int Tier, string Title = "", string Artist = "", string Album = "", bool InLibrary = false, string Notes = "");

/// <summary>
/// Tier 1 (ACRCloud) → Tier 2 (Shazam via RapidAPI) song identification.
/// Tier 3 (STT + lyric search) and Tier 4 (manual) are driven by the UI.
/// Never auto-projects: the operator always confirms. Port of ShazamService.js.
/// </summary>
public sealed class SongIdentificationService
{
    private readonly HttpClient _http;

    public event Action<IdStatus>? StatusChanged;

    public SongIdentificationService(HttpClient? http = null) =>
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(12) };

    /// <param name="wav">A complete WAV file (PCM) of the captured sample.</param>
    public async Task<IdResult> IdentifyAsync(byte[] wav, AppSettings settings, IEnumerable<Song> library, CancellationToken ct = default)
    {
        var lib = library.ToList();
        var notes = new List<string>();

        // Tier 1: ACRCloud
        var acr = settings.Acrcloud;
        if (wav.Length > 0 && !string.IsNullOrWhiteSpace(acr.Host) &&
            !string.IsNullOrWhiteSpace(acr.AccessKey) && !string.IsNullOrWhiteSpace(acr.AccessSecret))
        {
            StatusChanged?.Invoke(new IdStatus(IdState.Processing, 1));
            try
            {
                var r = await QueryAcrCloudAsync(wav, acr, ct);
                if (r is not null) return r with { Tier = 1, InLibrary = IsInLibrary(r.Title, r.Artist, lib) };
                notes.Add("ACRCloud: no match for this sample.");
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or AcrCloudException)
            {
                System.Diagnostics.Debug.WriteLine($"[SongId] ACRCloud tier 1 failed: {ex.Message}");
                notes.Add("ACRCloud: " + Describe(ex));
            }
        }

        // Tier 2: Shazam via RapidAPI
        if (wav.Length > 0 && !string.IsNullOrWhiteSpace(settings.Rapidapi.Key))
        {
            StatusChanged?.Invoke(new IdStatus(IdState.Escalating, 2));
            try
            {
                var r = await QueryRapidShazamAsync(wav, settings.Rapidapi.Key, ct);
                if (r is not null) return r with { Tier = 2, InLibrary = IsInLibrary(r.Title, r.Artist, lib) };
                notes.Add("Shazam: no match for this sample.");
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                System.Diagnostics.Debug.WriteLine($"[SongId] RapidAPI tier 2 failed: {ex.Message}");
                notes.Add("Shazam: " + Describe(ex));
            }
        }

        if (notes.Count == 0)
            notes.Add("No song-ID keys are saved. Add a RapidAPI (Shazam) or ACRCloud key in Settings and press “Save settings”.");

        // Escalate: UI performs Tier 3 (STT + lyric search) / Tier 4 (manual)
        StatusChanged?.Invoke(new IdStatus(IdState.Escalating, 3));
        return new IdResult(false, 3, Notes: string.Join(" ", notes));
    }

    /// <summary>Plain-language reason for a failed request.</summary>
    public static string Describe(Exception ex) => ex switch
    {
        AcrCloudException a => a.Message,
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden } =>
            "the key was rejected (wrong key, or not subscribed to this API on RapidAPI).",
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.TooManyRequests } => "request limit reached for this plan.",
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.RequestEntityTooLarge } => "the audio sample was too large.",
        HttpRequestException { StatusCode: { } code } => $"the service answered {(int)code} {code}.",
        HttpRequestException => "couldn't reach the service — check the internet connection.",
        TaskCanceledException => "the service didn't answer in time.",
        _ => ex.Message,
    };

    /// <summary>ACRCloud HMAC-SHA1 signed identify request.</summary>
    public static string SignAcrCloud(string accessKey, string accessSecret, string timestamp)
    {
        var stringToSign = string.Join("\n", "POST", "/v1/identify", accessKey, "audio", "1", timestamp);
        using var hmac = new HMACSHA1(Encoding.UTF8.GetBytes(accessSecret));
        return Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(stringToSign)));
    }

    private async Task<IdResult?> QueryAcrCloudAsync(byte[] audio, AcrCloudSettings acr, CancellationToken ct)
    {
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var signature = SignAcrCloud(acr.AccessKey, acr.AccessSecret, timestamp);

        using var form = new MultipartFormDataContent();
        var sample = new ByteArrayContent(audio);
        sample.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(sample, "sample", "sample.wav");
        form.Add(new StringContent(acr.AccessKey), "access_key");
        form.Add(new StringContent("audio"), "data_type");
        form.Add(new StringContent("1"), "signature_version");
        form.Add(new StringContent(signature), "signature");
        form.Add(new StringContent(audio.Length.ToString()), "sample_bytes");
        form.Add(new StringContent(timestamp), "timestamp");

        using var resp = await _http.PostAsync($"https://{acr.Host}/v1/identify", form, ct);
        resp.EnsureSuccessStatusCode();
        var json = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct));
        return ParseAcrCloud(json);
    }

    public static IdResult? ParseAcrCloud(JsonNode? json)
    {
        var code = json?["status"]?["code"]?.GetValue<int>();
        if (code is not (null or 0 or 1001))   // 1001 = "no result"; anything else is a real problem (bad key, quota…)
            throw new AcrCloudException($"{json?["status"]?["msg"]?.GetValue<string>() ?? "request failed"} (code {code}).");
        if (code != 0) return null; // no match
        var music = json["metadata"]?["music"]?[0];
        if (music is null) return null;
        return new IdResult(true, 1,
            music["title"]?.GetValue<string>() ?? "",
            music["artists"]?[0]?["name"]?.GetValue<string>() ?? "",
            music["album"]?["name"]?.GetValue<string>() ?? "");
    }

    private async Task<IdResult?> QueryRapidShazamAsync(byte[] wav, string key, CancellationToken ct)
    {
        // Shazam's detect endpoint takes base64 of raw 16-bit mono PCM as text/plain.
        var pcm = WavUtil.StripHeader(wav);
        // The service wants a short clip (a few seconds, well under ~500 KB); a 10 s / 880 KB sample can be refused.
        const int maxBytes = 44100 * 2 * 5;
        if (pcm.Length > maxBytes) pcm = pcm[(pcm.Length / 2 - maxBytes / 2)..(pcm.Length / 2 + maxBytes / 2)]; // middle 5 s
        using var req = new HttpRequestMessage(HttpMethod.Post,
            "https://shazam.p.rapidapi.com/songs/v2/detect?timezone=Africa%2FAccra&locale=en-US")
        {
            Content = new StringContent(Convert.ToBase64String(pcm), Encoding.UTF8, "text/plain"),
        };
        req.Headers.Add("X-RapidAPI-Key", key);
        req.Headers.Add("X-RapidAPI-Host", "shazam.p.rapidapi.com");

        using var resp = await _http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        var track = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct))?["track"];
        if (track is null) return null;

        string album = "";
        if (track["sections"]?[0]?["metadata"] is JsonArray meta)
            album = meta.FirstOrDefault(m => m?["title"]?.GetValue<string>() == "Album")?["text"]?.GetValue<string>() ?? "";

        return new IdResult(true, 2, track["title"]?.GetValue<string>() ?? "",
            track["subtitle"]?.GetValue<string>() ?? "", album);
    }

    /// <summary>Exact title match; if both artists are known they must agree (substring either way).</summary>
    public static bool IsInLibrary(string? title, string? artist, IEnumerable<Song> library)
    {
        if (string.IsNullOrWhiteSpace(title)) return false;
        var t = title.Trim().ToLowerInvariant();
        var a = (artist ?? "").Trim().ToLowerInvariant();
        return library.Any(song =>
        {
            if (song.Title.Trim().ToLowerInvariant() != t) return false;
            var sa = song.Artist.Trim().ToLowerInvariant();
            if (a.Length > 0 && sa.Length > 0) return sa == a || sa.Contains(a) || a.Contains(sa);
            return true;
        });
    }
}

public static class WavUtil
{
    /// <summary>Wraps raw 16-bit PCM in a RIFF/WAV header.</summary>
    public static byte[] FromPcm16(byte[] pcm, int sampleRate, int channels = 1)
    {
        using var ms = new MemoryStream(44 + pcm.Length);
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8); w.Write(36 + pcm.Length); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)channels);
        w.Write(sampleRate); w.Write(sampleRate * channels * 2); w.Write((short)(channels * 2)); w.Write((short)16);
        w.Write("data"u8); w.Write(pcm.Length); w.Write(pcm);
        return ms.ToArray();
    }

    /// <summary>Returns the PCM payload of a 44-byte-header WAV (or the input if it has no RIFF header).</summary>
    public static byte[] StripHeader(byte[] wav) =>
        wav.Length > 44 && wav[0] == 'R' && wav[1] == 'I' && wav[2] == 'F' && wav[3] == 'F' ? wav[44..] : wav;
}
