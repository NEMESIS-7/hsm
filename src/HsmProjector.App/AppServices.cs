using HsmProjector.Core.Bible;
using HsmProjector.Core.Projection;
using HsmProjector.Core.Remote;
using HsmProjector.Core.Search;
using HsmProjector.Core.Services;
using HsmProjector.Core.Songs;
using HsmProjector.Core.Storage;
using HsmProjector.Core.Voice;
using HsmProjector.App.Audio;

namespace HsmProjector.App;

/// <summary>Composition root: every service the windows and panels share.</summary>
public sealed class AppServices
{
    public static AppServices Current { get; private set; } = null!;

    public SettingsService Settings { get; }
    public BibleService Bible { get; } = new();
    public SongService Songs { get; }
    /// <summary>The running order of the service: songs, readings, announcements.</summary>
    public ServicePlanService Plan { get; }
    public AnnouncService Announcements { get; }
    public HistoryService History { get; } = new();
    public LyricSearchService LyricSearch { get; } = new();
    public LocalPhraseIndex Phrases { get; } = new();
    public SemanticDetectionService Semantic { get; }
    public VoiceCoordinator Voice { get; }
    public SongIdentificationService SongId { get; } = new();
    public LrclibService Lyrics { get; } = new();
    /// <summary>Browser-source display + remote-control web server (off unless enabled in Settings).</summary>
    public RemoteHost Remote { get; }
    public ProjectionController Projection { get; }
    public MicrophoneService Mic { get; } = new();
    /// <summary>Background pictures and videos.</summary>
    public MediaLibrary Media { get; } = new();

    /// <summary>The projector's video player (set once the display window exists).</summary>
    public Views.SlideHost? Player { get; set; }

    /// <summary>Make a screen (projector or preview) show, set aside or release the full-screen picture or video.</summary>
    public void ShowClipOn(Views.SlideHost host)
    {
        if (Projection.Current is MediaSlide media && Media.Find(media.MediaId) is { } item) host.ShowClip(item);
        else if (Projection.Current is BlankSlide or LogoSlide) host.SetClipAside();
        else host.ReleaseClip();
    }

    /// <summary>The background that belongs behind what is on screen now (null = plain).</summary>
    public MediaItem? CurrentBackground() =>
        Media.Find(BackgroundRules.For(Projection.Current, Projection.ItemBackground, Settings.Current.Backgrounds));

    /// <summary>Non-fatal start-up problems to show in the status bar (e.g. missing KJV file).</summary>
    public List<string> StartupWarnings { get; } = new();

    public string DataDir { get; }

    public static AppServices Create()
    {
        Current = new AppServices();
        return Current;
    }

    private AppServices()
    {
        DataDir = AppPaths.ResolveDataDir();
        Settings = new SettingsService();
        Songs = new SongService();
        Plan = new ServicePlanService(Songs, Bible, media: Media);
        Announcements = new AnnouncService();
        Projection = new ProjectionController(History);
        Semantic = new SemanticDetectionService(Phrases);
        Voice = new VoiceCoordinator(Settings, Semantic, Bible);

        LoadBible();
        Remote = new RemoteHost(Projection, Bible, Songs, Settings, Plan);
        if (Remote.Apply() is { } netError) StartupWarnings.Add(netError);
        try { Phrases.LoadFromFile(Path.Combine(DataDir, "verse-phrases.json")); }
        catch (Exception ex) { StartupWarnings.Add($"Verse phrases not loaded: {ex.Message}"); }

        // Full-Bible quote index for offline paraphrase/quote detection (~1 s; built off the UI thread).
        Task.Run(() =>
        {
            try
            {
                var index = new BibleTextIndex();
                index.Build(Bible);
                Semantic.TextIndex = index;
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[Semantic] text index failed: {ex.Message}"); }
        });

        LyricSearch.RebuildIndex(Songs.List());
        Songs.LibraryChanged += () => LyricSearch.RebuildIndex(Songs.List());
    }

    private void LoadBible()
    {
        try
        {
            Bible.LoadTranslationFromFile("kjv", Path.Combine(DataDir, "kjv.json"));
            // Additional translations dropped into data/ as <key>.json (asv.json, web.json, ...)
            foreach (var key in new[] { "asv", "web" })
            {
                var path = Path.Combine(DataDir, key + ".json");
                if (File.Exists(path)) Bible.LoadTranslationFromFile(key, path);
            }
            var def = Settings.Current.Translations.Default;
            if (Bible.HasTranslation(def)) Bible.SetDefaultTranslation(def);
        }
        catch (Exception ex)
        {
            StartupWarnings.Add($"Bible data failed to load ({ex.Message}). Scripture search is unavailable.");
        }
    }

    /// <summary>Speech engines in the priority order from the spec: Vosk (offline, plus Whisper if available) → Azure.</summary>
    public IEnumerable<ISpeechEngine> CreateSpeechEngines()
    {
        var voskPath = ResolveVoskModel();
        if (voskPath is not null)
        {
            var whisper = Settings.Current.Whisper;
            var whisperModel = whisper.Enabled ? ResolveWhisperModel() : null;
            var cloud = Settings.Current.CloudSpeech;
            if (cloud.Enabled && !string.IsNullOrWhiteSpace(cloud.ApiKey))
                // Longer phrases than for local Whisper: hosted services limit requests per minute and bill 10 s at least.
                yield return new AccurateCaptionEngine(new VoskEngine(voskPath), _ => Task.FromResult(CloudWithBackup(cloud, whisper, whisperModel)),
                    new SegmenterOptions(SilenceMs: 800, MaxMs: 15000), accurateName: "cloud Whisper");
            else if (whisperModel is not null)
                yield return new AccurateCaptionEngine(new VoskEngine(voskPath), ct => WhisperTranscriber.LoadAsync(whisperModel, whisper.Device, ct));
            else
                yield return new VoskEngine(voskPath);
        }

        var az = Settings.Current.Azure;
        if (!string.IsNullOrWhiteSpace(az.SpeechKey) && !string.IsNullOrWhiteSpace(az.SpeechRegion))
            yield return new AzureSpeechEngine(az.SpeechKey, az.SpeechRegion);
    }

    /// <summary>The cloud transcriber, with this computer's Whisper loading in the background as its backup.</summary>
    private IPhraseTranscriber CloudWithBackup(CloudSpeechSettings cloud, WhisperSettings whisper, string? whisperModel)
    {
        var remote = new RemoteTranscriber(cloud.Address, cloud.ApiKey, cloud.Model);   // throws on an unusable address
        var local = Task.Run(async () =>
        {
            if (whisperModel is null) return null;
            try { return (IPhraseTranscriber?)await WhisperTranscriber.LoadAsync(whisperModel, whisper.Device, CancellationToken.None); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[Whisper] backup not available: {ex.Message}"); return null; }
        });
        return new FallbackTranscriber(remote, local, Voice.Report);
    }

    /// <summary>The Whisper model file: the one set in Settings, else data/whisper/*.bin next to the app or in a folder above it.</summary>
    public string? ResolveWhisperModel()
    {
        var configured = Settings.Current.Whisper.ModelPath;
        if (!string.IsNullOrWhiteSpace(configured)) return File.Exists(configured) ? configured : null;

        var folders = new List<string> { Path.Combine(DataDir, "whisper") };
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            folders.Add(Path.Combine(dir.FullName, "data", "whisper"));

        return folders.Where(Directory.Exists)
            .SelectMany(f => Directory.GetFiles(f, "*.bin").OrderByDescending(p => p.Contains("large-v3-turbo")))
            .FirstOrDefault();
    }

    public string? ResolveVoskModel()
    {
        var configured = Settings.Current.VoskModelPath;
        var bases = new List<string>();
        if (!string.IsNullOrWhiteSpace(configured)) bases.Add(configured);
        bases.Add(Path.Combine(DataDir, "vosk-model-lgraph"));   // preferred: hears all 66 books
        bases.Add(Path.Combine(DataDir, "vosk-model"));          // small fallback

        foreach (var b in bases.Where(Directory.Exists))
        {
            if (Directory.Exists(Path.Combine(b, "am"))) return b;
            var sub = Directory.GetDirectories(b).FirstOrDefault(d => Directory.Exists(Path.Combine(d, "am")));
            if (sub is not null) return sub;
        }
        return null;
    }
}
