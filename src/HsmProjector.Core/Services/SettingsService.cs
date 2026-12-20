using HsmProjector.Core.Storage;

namespace HsmProjector.Core.Services;

// Schema mirrors CLAUDE.md settings.json. schemaVersion must always be 1 at the root.

public sealed class VoiceModeSettings
{
    public bool AutoProject { get; set; }
    public bool ConfirmBeforeProject { get; set; } = true;
    public string ConfidenceThreshold { get; set; } = "medium";
    /// <summary>Save the microphone audio and a time-stamped transcript of each listening session (for checking accuracy). Off by default: it stores what is said in the room.</summary>
    public bool RecordSessions { get; set; } = false;
    /// <summary>Boost a quiet microphone before recognition. On by default: without it quiet speech is treated as silence.</summary>
    public bool AutoGain { get; set; } = true;
}

/// <summary>The accurate second transcript (Whisper, on the graphics card) on top of the fast Vosk one.</summary>
public sealed class WhisperSettings
{
    /// <summary>On by default; has an effect only when a model file is present. Falls back by itself on slow computers.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>Blank = look for data/whisper/*.bin.</summary>
    public string ModelPath { get; set; } = "";
    /// <summary>Vulkan graphics device number; -1 = pick the dedicated card automatically.</summary>
    public int Device { get; set; } = -1;
}

/// <summary>Default background (a <see cref="MediaItem"/> id, empty = none) for each kind of slide.</summary>
public sealed class BackgroundSettings
{
    public string Songs { get; set; } = "";
    public string Scripture { get; set; } = "";
    public string Announcements { get; set; } = "";
    /// <summary>How much a picture or video is darkened so the words stay readable, 0–80 %.</summary>
    public int Dim { get; set; } = 40;
}

/// <summary>Cloud transcription of each spoken phrase. Off until the operator turns it on: the speech leaves the computer.</summary>
public sealed class CloudSpeechSettings
{
    public bool Enabled { get; set; } = false;
    public string ApiKey { get; set; } = "";
    /// <summary>Blank = Groq. Any server with the OpenAI "audio/transcriptions" format works.</summary>
    public string Address { get; set; } = "";
    public string Model { get; set; } = "whisper-large-v3";
}

public sealed class SemanticSettings
{
    public bool Enabled { get; set; } = true;
    public double ConfidenceThreshold { get; set; } = 0.75;
    public int DebounceMs { get; set; } = 2500;
    public int MinWordsBeforeCheck { get; set; } = 8;
}

public sealed class TranslationSettings
{
    public List<string> Available { get; set; } = new() { "kjv" };
    public string Default { get; set; } = "kjv";
}

public sealed class AzureSettings
{
    public string SpeechKey { get; set; } = "";
    public string SpeechRegion { get; set; } = "eastus";
}

public sealed class AcrCloudSettings
{
    public string Host { get; set; } = "";
    public string AccessKey { get; set; } = "";
    public string AccessSecret { get; set; } = "";
}

public sealed class RapidApiSettings { public string Key { get; set; } = ""; }
public sealed class AnthropicSettings { public string ApiKey { get; set; } = ""; }

/// <summary>Online lyric lookup (LRCLIB). Lyrics are copyrighted: lookup stays blocked until the church confirms a licence.</summary>
public sealed class LyricLookupSettings
{
    public bool OnlineLookupEnabled { get; set; } = true;
    public bool ChurchHoldsLicence { get; set; } = false;
    [System.Text.Json.Serialization.JsonIgnore]
    public bool CanLookUp => OnlineLookupEnabled && ChurchHoldsLicence;
}

/// <summary>
/// Browser-source display + remote-control server. Off by default. Without "AllowLan" it only answers on this PC
/// (http://localhost:Port). With AllowLan, remote control additionally requires the access token.
/// </summary>
public sealed class NetworkSettings
{
    public bool Enabled { get; set; } = false;
    public int Port { get; set; } = 8765;
    public bool AllowLan { get; set; } = false;
    public string AccessToken { get; set; } = "";
}

public sealed class ApiBibleSettings
{
    public string Key { get; set; } = "";
    public bool Enabled { get; set; }
}

public sealed class ChurchSettings
{
    public string Name { get; set; } = "Holy Spirit Ministries";
    public string Logo { get; set; } = "";
    public string PrimaryColor { get; set; } = "#BA9F68";
}

public sealed class AppSettings
{
    public int SchemaVersion { get; set; } = 1;
    public int DisplayMonitor { get; set; } = 1;
    public string Theme { get; set; } = "hsm-dark";
    public int FontSize { get; set; } = 72;
    public string Transition { get; set; } = "fade";
    public VoiceModeSettings VoiceMode { get; set; } = new();
    public SemanticSettings SemanticDetection { get; set; } = new();
    public TranslationSettings Translations { get; set; } = new();
    public AzureSettings Azure { get; set; } = new();
    public AcrCloudSettings Acrcloud { get; set; } = new();
    public RapidApiSettings Rapidapi { get; set; } = new();
    public AnthropicSettings Anthropic { get; set; } = new();
    public ApiBibleSettings ApiBible { get; set; } = new();
    public ChurchSettings Church { get; set; } = new();
    public LyricLookupSettings LyricLookup { get; set; } = new();
    public NetworkSettings Network { get; set; } = new();
    /// <summary>Optional override for the Vosk model folder (default: data/vosk-model).</summary>
    public string VoskModelPath { get; set; } = "";
    public WhisperSettings Whisper { get; set; } = new();
    public CloudSpeechSettings CloudSpeech { get; set; } = new();
    public BackgroundSettings Backgrounds { get; set; } = new();
    /// <summary>Preferred microphone device name; empty = system default.</summary>
    public string MicrophoneDevice { get; set; } = "";
}

/// <summary>Typed settings with JSON persistence. Replaces the electron-store wrapper.</summary>
public sealed class SettingsService
{
    private readonly JsonStore<AppSettings> _store;

    public AppSettings Current { get; private set; }

    /// <summary>Raised after Save(). The display window subscribes to re-theme live.</summary>
    public event Action<AppSettings>? Changed;

    public SettingsService(string? path = null)
    {
        _store = new JsonStore<AppSettings>(path ?? Path.Combine(AppPaths.UserDataDir, "settings.json"));
        Current = _store.Load();
        Current.SchemaVersion = 1;
    }

    public void Save()
    {
        Current.SchemaVersion = 1;
        _store.Save(Current);
        Changed?.Invoke(Current);
    }

    public void Reset()
    {
        Current = new AppSettings();
        Save();
    }
}
