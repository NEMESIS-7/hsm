using HsmProjector.Core.Bible;
using HsmProjector.Core.Services;

namespace HsmProjector.Core.Voice;

/// <summary>A speech-to-text backend (Vosk, Azure, …). Fed 16 kHz mono 16-bit PCM.</summary>
public interface ISpeechEngine : IDisposable
{
    string Name { get; }
    event Action<string, bool>? Transcript;   // text, isFinal
    event Action<string>? Error;

    /// <summary>Start recognising. Returns false if the engine is unavailable (missing model/key).</summary>
    Task<bool> StartAsync(CancellationToken ct = default);
    void PushAudio(byte[] pcm16kMono, int count);
    Task StopAsync();
}

/// <summary>
/// An engine that also reads the same audio with an ordinary (unrestricted) vocabulary. Its transcript goes to
/// paraphrase detection: the Bible-grammar transcript turns everything that isn't a book name or a number into nothing,
/// so it cannot be used to recognise a quoted verse. Raised after the grammar transcript of the same utterance.
/// </summary>
public interface IFreeTextSource
{
    event Action<string>? FreeText;
    /// <summary>Live ordinary-speech text for the caption: partial updates while talking, then the final text of each phrase.</summary>
    event Action<string, bool>? FreeCaption;
}

public sealed record DetectedVerse(string Reference, string RawText, double Confidence, string Method, BibleRef? Ref, bool Repaired = false);

/// <summary>
/// The dual detection pipeline from the spec.
/// Pipeline 1: ReferenceParser on every final transcript (sync, offline). If it finds a
///             reference, semantic detection is suppressed for that utterance.
/// Pipeline 2: SemanticBuffer → SemanticDetectionService (only when Pipeline 1 finds nothing).
/// Port of the transcript handling in voiceService.js.
/// </summary>
public sealed class VoiceCoordinator : IDisposable
{
    private readonly SettingsService _settings;
    private readonly SemanticDetectionService _semantic;
    private readonly BibleService? _bible;
    private SemanticBuffer? _buffer;
    private string? _lastRefKey;
    private const int SecondReadingWindowMs = 20000;
    private readonly Dictionary<string, long> _recent = new();      // verse → when it was last announced
    /// <summary>How long a reference must stay unchanged in the live text before it is shown early (ms).
    /// Measured with VoiceBench --latency: 500 ms gave 0 wrong first guesses, ~180 ms faster than waiting.</summary>
    public const int EarlyStableMs = 500;
    private readonly PartialReferenceDetector _early = new(EarlyStableMs);
    private bool _hasFreeSource;          // the engine supplies a separate ordinary-speech transcript (see IFreeTextSource)
    private volatile bool _utteranceHadRef;
    private Timer? _repeatTimer;
    private ISpeechEngine? _engine;

    public bool Active { get; private set; }
    public string? EngineName => _engine?.Name;

    public event Action<string, bool>? TranscriptReceived;
    /// <summary>What was actually said, for the live caption: ordinary-speech text when the engine provides it, otherwise the transcript.</summary>
    public event Action<string, bool>? CaptionReceived;
    public event Action<DetectedVerse>? VerseDetected;
    public event Action<string>? ErrorOccurred;
    public event Action<bool>? ActiveChanged;

    /// <param name="bible">Optional. When given, mis-heard verse numbers that don't exist are repaired (see <see cref="RefRepair"/>).</param>
    public VoiceCoordinator(SettingsService settings, SemanticDetectionService semantic, BibleService? bible = null)
    {
        _settings = settings;
        _semantic = semantic;
        _bible = bible;
    }

    /// <summary>Start with the first engine that can start. Returns the engine used, or null.</summary>
    public async Task<string?> StartAsync(IEnumerable<ISpeechEngine> enginesInPriorityOrder, CancellationToken ct = default)
    {
        if (Active) return EngineName;

        var sem = _settings.Current.SemanticDetection;
        _buffer = new SemanticBuffer(OnSemanticFlush, sem.DebounceMs, sem.MinWordsBeforeCheck);
        _lastRefKey = null;
        _early.Reset();
        _autoGain.Reset();

        foreach (var engine in enginesInPriorityOrder)
        {
            if (await engine.StartAsync(ct))
            {
                _engine = engine;
                engine.Transcript += OnTranscript;
                engine.Error += OnEngineError;
                _hasFreeSource = engine is IFreeTextSource;
                _utteranceHadRef = false;
                if (engine is IFreeTextSource fs) { fs.FreeText += OnFreeText; fs.FreeCaption += OnFreeCaption; }
                if (engine is IAccurateTextSource accurate) accurate.AccurateText += OnAccurateText;
                _recent.Clear();
                Active = true;
                ActiveChanged?.Invoke(true);
                return engine.Name;
            }
            engine.Dispose();
        }

        _buffer.Dispose();
        _buffer = null;
        ErrorOccurred?.Invoke("No speech engine available. Add a Vosk model to data/vosk-model or an Azure key in Settings.");
        return null;
    }

    private readonly AutoGain _autoGain = new();

    /// <summary>Show the operator a message about the engine that is listening (e.g. the cloud became unreachable).</summary>
    public void Report(string message) => ErrorOccurred?.Invoke(message);

    public void PushAudio(byte[] pcm, int count)
    {
        if (!Active) return;
        // A quiet microphone otherwise reads as silence. The engines get the levelled audio; recordings keep the original.
        if (_settings.Current.VoiceMode.AutoGain) pcm = _autoGain.Process(pcm, count);
        _engine?.PushAudio(pcm, count);
    }

    public async Task StopAsync()
    {
        if (!Active && _engine is null) return;
        Active = false;
        _repeatTimer?.Dispose();
        _buffer?.Dispose();
        _buffer = null;

        var engine = _engine;
        _engine = null;
        if (engine is not null)
        {
            engine.Transcript -= OnTranscript;
            engine.Error -= OnEngineError;
            if (engine is IFreeTextSource fs) { fs.FreeText -= OnFreeText; fs.FreeCaption -= OnFreeCaption; }
            if (engine is IAccurateTextSource accurate) accurate.AccurateText -= OnAccurateText;
            try { await engine.StopAsync(); } catch { /* shutting down */ }
            engine.Dispose();
        }
        ActiveChanged?.Invoke(false);
    }

    private void OnEngineError(string message)
    {
        ErrorOccurred?.Invoke(message);
    }

    private void OnTranscript(string rawText, bool isFinal)
    {
        if (!Active) return;
        var text = rawText.Replace("[unk]", "").Trim();
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ");
        if (text.Length == 0) return;

        TranscriptReceived?.Invoke(text, isFinal);
        if (!_hasFreeSource) CaptionReceived?.Invoke(text, isFinal);

        if (!isFinal)
        {
            // Early detection: a complete reference that has stayed the same for EarlyStableMs is shown now,
            // without waiting for the engine's end-of-speech pause. The final result then confirms or corrects it.
            if (_early.Update(text, Environment.TickCount64) is { } early) EmitRef(early, text);
            return;
        }
        _early.Reset();

        var found = CheckRefs(text);
        _utteranceHadRef = found;
        if (found)
        {
            // Allow the same verse again after 3 s (a preacher may repeat it)
            _repeatTimer?.Dispose();
            _repeatTimer = new Timer(_ => _lastRefKey = null, null, 3000, Timeout.Infinite);
        }
        else if (!_hasFreeSource) _buffer?.Append(text, true);    // engines without a free-text pass (e.g. Azure) already give normal speech
    }

    private void OnFreeCaption(string text, bool isFinal)
    {
        if (!Active) return;
        var clean = System.Text.RegularExpressions.Regex.Replace(text.Replace("[unk]", ""), @"\s+", " ").Trim();
        if (clean.Length > 0) CaptionReceived?.Invoke(clean, isFinal);
    }

    /// <summary>The ordinary-speech transcript of the utterance whose grammar transcript was just handled.</summary>
    private void OnFreeText(string freeText)
    {
        var hadRef = _utteranceHadRef;
        _utteranceHadRef = false;
        if (!Active || hadRef) return;                                   // an explicit reference already handled this utterance
        var text = System.Text.RegularExpressions.Regex.Replace(freeText.Replace("[unk]", ""), @"\s+", " ").Trim();
        if (text.Length > 0) _buffer?.Append(text, true);
    }

    /// <summary>Pipeline 1. Returns true if the speech contained a reference (new or a repeat), so semantic detection is skipped.</summary>
    private bool CheckRefs(string rawText)
    {
        var normalized = VoiceTextNormalizer.Normalize(rawText);
        var refs = ReferenceParser.ParseAll(normalized);
        foreach (var parsed in refs) EmitRef(parsed, rawText);
        return refs.Count > 0;
    }

    /// <summary>Repair, de-duplicate and announce one reference. A repeat of the last one (e.g. the final result
    /// after an early detection) is ignored; a different one replaces the card.</summary>
    private void EmitRef(BibleRef parsed, string rawText, bool secondReading = false)
    {
        var r = parsed;
        var repaired = false;
        if (_bible is not null) r = RefRepair.Repair(parsed, _bible, null, out repaired);
        var key = $"{r.Book}{r.Chapter}:{r.Verse}{(r.EndVerse is { } e ? "-" + e : "")}";
        lock (_recent)
        {
            var now = Environment.TickCount64;
            // The accurate transcript arrives a couple of seconds after the fast one: a verse already shown for this
            // phrase must not pop up again.
            if (secondReading && _recent.TryGetValue(key, out var at) && now - at < SecondReadingWindowMs) return;
            if (key == _lastRefKey) return;
            _lastRefKey = key;
            _recent[key] = now;
        }
        VerseDetected?.Invoke(new DetectedVerse(FormatRef(r), VoiceTextNormalizer.Normalize(rawText), 1.0, Methods.Explicit, r, repaired));
    }

    /// <summary>The accurate engine's text for a finished phrase: references first, otherwise quoted wording.</summary>
    private void OnAccurateText(string text)
    {
        if (!Active) return;
        var refs = ReferenceParser.ParseAll(VoiceTextNormalizer.Normalize(text));
        if (refs.Count == 0) { _buffer?.Append(text, true); return; }
        foreach (var r in refs) EmitRef(r, text, secondReading: true);
    }

    private static string FormatRef(BibleRef r) =>
        $"{r.Book} {r.Chapter}:{r.Verse}{(r.EndVerse is { } e ? "-" + e : "")}";

    /// <summary>Pipeline 2 flush handler.</summary>
    private async void OnSemanticFlush(string text)
    {
        var settings = _settings.Current;
        if (!settings.SemanticDetection.Enabled || !Active) return;
        try
        {
            var result = await _semantic.DetectAsync(text, settings);
            if (result is not null && Active)
                VerseDetected?.Invoke(new DetectedVerse(result.Reference, text, result.Confidence, result.Method, null));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Voice] semantic detect failed: {ex.Message}");
        }
    }

    public void Dispose() => StopAsync().GetAwaiter().GetResult();
}
