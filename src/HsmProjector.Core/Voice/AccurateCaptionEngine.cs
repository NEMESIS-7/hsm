using System.Diagnostics;
using System.Threading.Channels;

namespace HsmProjector.Core.Voice;

/// <summary>Turns one phrase of audio into text (Whisper). Used by a single worker at a time.</summary>
public interface IPhraseTranscriber : IAsyncDisposable
{
    Task<string> TranscribeAsync(byte[] pcm16kMono, CancellationToken ct);
}

/// <summary>An engine that later delivers a more accurate transcript of each finished phrase.</summary>
public interface IAccurateTextSource
{
    event Action<string>? AccurateText;
}

/// <summary>
/// Two engines on one microphone. The fast one (Vosk) keeps doing what it is good at: words appearing as they are said,
/// and spoken references detected within a moment. Each finished phrase is also read by the accurate one (Whisper), whose
/// text replaces the caption and feeds verse and quote detection.
///
/// If the accurate engine cannot load, keeps failing, or cannot keep up with speech, this falls back to the fast engine
/// alone and says so once.
/// </summary>
public sealed class AccurateCaptionEngine : ISpeechEngine, IFreeTextSource, IAccurateTextSource
{
    private readonly ISpeechEngine _fast;
    private readonly Func<CancellationToken, Task<IPhraseTranscriber>> _load;
    private readonly TimeSpan _slowLimit;
    private readonly SpeechSegmenter _segmenter;
    private readonly object _segmentLock = new();
    private readonly CancellationTokenSource _cts = new();
    private Channel<SpeechSegment>? _queue;
    private Task? _worker;
    private IPhraseTranscriber? _transcriber;
    private volatile bool _accurate;                 // false until loaded, and again after falling back
    private readonly string _accurateName;

    public AccurateCaptionEngine(ISpeechEngine fast, Func<CancellationToken, Task<IPhraseTranscriber>> loadAccurate,
        SegmenterOptions? segmenting = null, TimeSpan? slowLimit = null, string accurateName = "Whisper")
    {
        _accurateName = accurateName;
        _fast = fast;
        _load = loadAccurate;
        _segmenter = new SpeechSegmenter(segmenting);
        _slowLimit = slowLimit ?? TimeSpan.FromSeconds(6);
    }

    public event Action<string, bool>? Transcript;
    public event Action<string>? Error;
    public event Action<string>? FreeText;
    public event Action<string, bool>? FreeCaption;
    public event Action<string>? AccurateText;

    public bool Accurate => _accurate;
    public string Name => _accurate ? $"{_fast.Name} + {_accurateName}" : _fast.Name;

    public async Task<bool> StartAsync(CancellationToken ct = default)
    {
        _fast.Transcript += OnFastTranscript;
        _fast.Error += OnFastError;
        if (_fast is IFreeTextSource free) { free.FreeText += OnFastFreeText; free.FreeCaption += OnFastCaption; }

        if (!await _fast.StartAsync(ct)) return false;

        try
        {
            _transcriber = await _load(ct);
            _queue = Channel.CreateBounded<SpeechSegment>(new BoundedChannelOptions(3) { FullMode = BoundedChannelFullMode.DropOldest });
            _accurate = true;
            _worker = Task.Run(WorkAsync);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Error?.Invoke($"Accurate captions unavailable ({ex.Message}). Using basic captions.");
        }
        return true;
    }

    public void PushAudio(byte[] pcm16kMono, int count)
    {
        _fast.PushAudio(pcm16kMono, count);
        if (!_accurate) return;
        lock (_segmentLock)
            foreach (var segment in _segmenter.Push(pcm16kMono, count)) _queue?.Writer.TryWrite(segment);
    }

    private void OnFastTranscript(string text, bool isFinal) => Transcript?.Invoke(text, isFinal);
    private void OnFastError(string message) => Error?.Invoke(message);

    // While the accurate engine is working, the fast engine's text is only a live preview…
    private void OnFastCaption(string text, bool isFinal) => FreeCaption?.Invoke(text, isFinal && !_accurate);

    // …and must not feed quote detection; after a fallback it does again.
    private void OnFastFreeText(string text)
    {
        if (!_accurate) FreeText?.Invoke(text);
    }

    private async Task WorkAsync()
    {
        var slow = 0;
        var failures = 0;
        try
        {
            await foreach (var segment in _queue!.Reader.ReadAllAsync(_cts.Token))
            {
                var watch = Stopwatch.StartNew();
                string text;
                try
                {
                    text = await _transcriber!.TranscribeAsync(segment.Pcm, _cts.Token);
                    failures = 0;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    if (++failures >= 3) { FallBack($"Whisper keeps failing ({ex.Message})."); break; }
                    continue;
                }

                if (_cts.IsCancellationRequested) break;
                var clean = WhisperText.Clean(text, segment.SpeechMs);
                if (clean.Length > 0)
                {
                    FreeCaption?.Invoke(clean, true);
                    AccurateText?.Invoke(clean);
                }

                var limit = Math.Max(_slowLimit.TotalSeconds, segment.Seconds * 1.5);
                slow = watch.Elapsed.TotalSeconds > limit ? slow + 1 : 0;
                if (slow >= 3) { FallBack("This computer is too slow for accurate captions."); break; }
            }
        }
        catch (OperationCanceledException) { /* stopping */ }
        finally
        {
            // Only this worker ever uses the transcriber, so only it frees it — never while a phrase is being processed.
            if (_transcriber is not null) await _transcriber.DisposeAsync();
        }
    }

    private void FallBack(string reason)
    {
        _accurate = false;
        _queue?.Writer.TryComplete();
        Error?.Invoke($"{reason} Switched to basic captions.");
    }

    public async Task StopAsync()
    {
        _accurate = false;
        _queue?.Writer.TryComplete();
        _cts.Cancel();
        if (_worker is not null) await Task.WhenAny(_worker, Task.Delay(15000));
        await _fast.StopAsync();
    }

    public void Dispose()
    {
        _accurate = false;
        _queue?.Writer.TryComplete();
        try { _cts.Cancel(); } catch (ObjectDisposedException) { }
        _fast.Transcript -= OnFastTranscript;
        _fast.Error -= OnFastError;
        if (_fast is IFreeTextSource free) { free.FreeText -= OnFastFreeText; free.FreeCaption -= OnFastCaption; }
        _fast.Dispose();
        if (_worker is null && _transcriber is not null) _ = _transcriber.DisposeAsync();
    }
}
