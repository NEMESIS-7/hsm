using System.Text.Json.Nodes;
using System.Threading.Channels;
using HsmProjector.Core.Voice;
using Microsoft.CognitiveServices.Speech;
using Microsoft.CognitiveServices.Speech.Audio;
using VoskModel = Vosk.Model;
using VoskRecognizer = Vosk.VoskRecognizer;

namespace HsmProjector.App.Audio;

/// <summary>
/// Local, offline recognition with Vosk (no Python — the native libvosk ships in the NuGet package).
/// Uses the same Bible grammar as vosk_recognizer.py so the small model recognises book names/numbers.
/// </summary>
public sealed class VoskEngine : ISpeechEngine, IFreeTextSource
{
    public event Action<string>? FreeText;
    public event Action<string, bool>? FreeCaption;
    // Loading a model takes seconds and 200+ MB: keep each one for the process lifetime. They are never disposed while
    // the app runs — a recogniser still working on a model that gets freed is a native crash, so switching models
    // (Settings, accuracy test, lyric listening) just loads another one alongside.
    private static readonly Dictionary<string, VoskModel> Models = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object ModelLock = new();

    private static VoskModel GetModel(string dir)
    {
        lock (ModelLock)
        {
            if (!Models.TryGetValue(dir, out var m))
            {
                Vosk.Vosk.SetLogLevel(-1);
                Models[dir] = m = new VoskModel(dir);
            }
            return m;
        }
    }

    private readonly string _modelDir;
    private readonly bool _bibleGrammar;
    private Channel<byte[]>? _chan;
    private Task? _worker;
    private VoskRecognizer? _rec;
    private VoskRecognizer? _free;
    private readonly System.Text.StringBuilder _freePending = new();
    private volatile bool _stopping;
    private readonly object _nativeLock = new();
    private bool _nativeFreed;

    /// <param name="bibleGrammar">true = restrict to Bible vocabulary (scripture detection); false = free vocabulary (song lyrics).</param>
    public VoskEngine(string modelDir, bool bibleGrammar = true)
    {
        _modelDir = modelDir;
        _bibleGrammar = bibleGrammar;
    }

    /// <summary>
    /// Read a finished recording (16 kHz mono 16-bit PCM) the same way live listening does: Bible-grammar recogniser plus
    /// the free-vocabulary pass merged through <see cref="BookRescue"/>. Used by the accuracy test.
    /// </summary>
    public static string RecognizeOffline(string modelDir, byte[] pcm)
    {
        var model = GetModel(modelDir);
        var padded = pcm.Concat(new byte[16000 * 2]).ToArray();           // 1 s of silence so the last word is finalised
        string Run(VoskRecognizer rec)
        {
            var sb = new System.Text.StringBuilder();
            for (var off = 0; off < padded.Length; off += 3200)
            {
                var len = Math.Min(3200, padded.Length - off);
                if (rec.AcceptWaveform(padded[off..(off + len)], len)) sb.Append(' ').Append(TextOf(rec.Result(), "text"));
            }
            sb.Append(' ').Append(TextOf(rec.FinalResult(), "text"));
            return sb.ToString().Replace("[unk]", "").Trim();
        }
        // The two recognisers are independent, so read the recording with both at once.
        var grammarJson = System.Text.Json.JsonSerializer.Serialize(BibleGrammar.Words);
        var grammarTask = Task.Run(() => { using var g = new VoskRecognizer(model, 16000f, grammarJson); return Run(g); });
        var freeTask = Task.Run(() => { using var f = new VoskRecognizer(model, 16000f); return Run(f); });
        return BookRescue.Merge(grammarTask.Result, freeTask.Result);
    }

    public string Name => "Vosk (offline)";
    public event Action<string, bool>? Transcript;
    public event Action<string>? Error;

    public async Task<bool> StartAsync(CancellationToken ct = default)
    {
        try
        {
            await Task.Run(() =>
            {
                var model = GetModel(_modelDir);
                _rec = _bibleGrammar
                    ? new VoskRecognizer(model, 16000f, System.Text.Json.JsonSerializer.Serialize(BibleGrammar.Words))
                    : new VoskRecognizer(model, 16000f);
                // Second, free-vocabulary pass on the same audio: catches books the grammar can't hear
                // (see BookRescue). Only needed in scripture mode.
                _free = _bibleGrammar ? new VoskRecognizer(model, 16000f) : null;
            }, ct);
        }
        catch (Exception ex)
        {
            Error?.Invoke($"Vosk could not start: {ex.Message}");
            return false;
        }

        _chan = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(200) { FullMode = BoundedChannelFullMode.DropOldest });
        _worker = Task.Run(RunAsync);
        return true;
    }

    public void PushAudio(byte[] pcm, int count) => _chan?.Writer.TryWrite(count == pcm.Length ? pcm : pcm[..count]);

    /// <summary>
    /// The only code that touches the native recognisers while audio flows. It also frees them, once, when it ends —
    /// so Stop/Dispose can never free memory a Vosk call is still using.
    /// </summary>
    private async Task RunAsync()
    {
        try
        {
            await foreach (var chunk in _chan!.Reader.ReadAllAsync())
            {
                if (_stopping) break;                       // stop requested: drop the queued backlog, just flush the last words
                var rec = _rec;
                if (rec is null) break;
                var free = _free;
                if (free is not null)
                {
                    if (free.AcceptWaveform(chunk, chunk.Length))
                    {
                        var done = TextOf(free.Result(), "text");
                        _freePending.Append(' ').Append(done);
                        if (done.Length > 0) FreeCaption?.Invoke(done, true);
                    }
                    else
                    {
                        var live = TextOf(free.PartialResult(), "partial");
                        if (live.Length > 0) FreeCaption?.Invoke(live, false);
                    }
                }

                if (rec.AcceptWaveform(chunk, chunk.Length))
                    EmitFinal(rec.Result());
                else
                    Emit(rec.PartialResult(), "partial", isFinal: false);
            }
            if (_rec is not null) EmitFinal(_rec.FinalResult());
        }
        catch (Exception ex)
        {
            Error?.Invoke($"Vosk: {ex.Message}");
        }
        finally
        {
            FreeNative();
        }
    }

    private void FreeNative()
    {
        lock (_nativeLock)
        {
            if (_nativeFreed) return;
            _nativeFreed = true;
            try { _rec?.Dispose(); } catch { /* shutting down */ }
            try { _free?.Dispose(); } catch { /* shutting down */ }
            _rec = null;
            _free = null;
        }
    }

    private static string TextOf(string json, string field)
    {
        try { return JsonNode.Parse(json)?[field]?.GetValue<string>()?.Trim() ?? ""; }
        catch (System.Text.Json.JsonException) { return ""; }
    }

    /// <summary>Grammar transcript, replaced by the free-vocabulary one when it contains a rescued book.</summary>
    private void EmitFinal(string grammarJson)
    {
        var text = TextOf(grammarJson, "text");
        string? free = null;
        if (_free is not null)
        {
            var tail = TextOf(_free.FinalResult(), "text");
            if (tail.Length > 0) FreeCaption?.Invoke(tail, true);
            free = (_freePending + " " + tail).Trim();
            _freePending.Clear();
            text = BookRescue.Merge(text, free);
        }
        if (text.Length > 0) Transcript?.Invoke(text, true);
        // After the grammar transcript, so the listener already knows whether this utterance held a reference.
        if (!string.IsNullOrWhiteSpace(free)) FreeText?.Invoke(free);
    }

    private void Emit(string json, string field, bool isFinal)
    {
        try
        {
            var text = JsonNode.Parse(json)?[field]?.GetValue<string>()?.Trim();
            if (!string.IsNullOrEmpty(text)) Transcript?.Invoke(text, isFinal);
        }
        catch (System.Text.Json.JsonException) { /* ignore malformed partial */ }
    }

    public async Task StopAsync()
    {
        _stopping = true;
        _chan?.Writer.TryComplete();
        // Wait for the worker to finish what it is doing (one chunk plus the final flush). Never free memory out from under it:
        // if it is somehow stuck past the timeout we simply stop waiting; it frees the recognisers itself when it ends.
        if (_worker is not null) await Task.WhenAny(_worker, Task.Delay(15000));
    }

    public void Dispose()
    {
        _stopping = true;
        _chan?.Writer.TryComplete();
        // Started: the worker frees the recognisers when it finishes. Never started: nothing is using them, free now.
        if (_worker is null) FreeNative();
    }
}

/// <summary>Streaming recognition via Azure Cognitive Services Speech (needs internet + key).</summary>
public sealed class AzureSpeechEngine : ISpeechEngine
{
    private readonly string _key;
    private readonly string _region;
    private PushAudioInputStream? _push;
    private SpeechRecognizer? _recognizer;

    public AzureSpeechEngine(string key, string region)
    {
        _key = key;
        _region = region.Trim();
    }

    public string Name => "Azure Speech";
    public event Action<string, bool>? Transcript;
    public event Action<string>? Error;

    public async Task<bool> StartAsync(CancellationToken ct = default)
    {
        try
        {
            var config = SpeechConfig.FromSubscription(_key, _region);
            config.SpeechRecognitionLanguage = "en-US";
            _push = AudioInputStream.CreatePushStream(AudioStreamFormat.GetWaveFormatPCM(16000, 16, 1));
            _recognizer = new SpeechRecognizer(config, AudioConfig.FromStreamInput(_push));

            _recognizer.Recognizing += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Result.Text)) Transcript?.Invoke(e.Result.Text.Trim(), false);
            };
            _recognizer.Recognized += (_, e) =>
            {
                if (e.Result.Reason == ResultReason.RecognizedSpeech && !string.IsNullOrWhiteSpace(e.Result.Text))
                    Transcript?.Invoke(e.Result.Text.Trim(), true);
            };
            _recognizer.Canceled += (_, e) =>
            {
                if (e.Reason == CancellationReason.Error) Error?.Invoke($"Azure STT: {e.ErrorDetails}");
            };

            await _recognizer.StartContinuousRecognitionAsync();
            return true;
        }
        catch (Exception ex)
        {
            Error?.Invoke($"Azure Speech could not start: {ex.Message}");
            return false;
        }
    }

    public void PushAudio(byte[] pcm, int count) => _push?.Write(pcm, count);

    public async Task StopAsync()
    {
        if (_recognizer is not null)
        {
            try { await _recognizer.StopContinuousRecognitionAsync(); } catch { /* closing */ }
        }
        _push?.Close();
    }

    public void Dispose()
    {
        _recognizer?.Dispose();
        _push?.Dispose();
        _recognizer = null;
        _push = null;
    }
}
