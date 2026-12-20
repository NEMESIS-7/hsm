using HsmProjector.Core.Bible;

namespace HsmProjector.Core.Voice;

/// <summary>
/// Speed-up for explicit references. A speech engine only finalises an utterance after a pause (about
/// 0.5–1 s of silence), but the live partial text already contains "romans 8 28" well before that.
/// This watches the partial text and reports a reference once it has stayed the same for
/// <c>stableMs</c> — long enough that the speaker is not mid-number ("3 1" … "3 16").
/// Time is passed in by the caller so it works on the wall clock in the app and on the audio clock in tests.
/// </summary>
public sealed class PartialReferenceDetector
{
    private readonly int _stableMs;
    private string? _candidateKey;
    private BibleRef? _candidate;
    private long _candidateSince;
    private string? _firedKey;

    public PartialReferenceDetector(int stableMs = 500) => _stableMs = stableMs;

    public static string Key(BibleRef r) => $"{r.Book}{r.Chapter}:{r.Verse}{(r.EndVerse is { } e ? "-" + e : "")}";

    /// <summary>Feed the current partial transcript. Returns a reference the first time it has been stable long enough.</summary>
    public BibleRef? Update(string partialText, long nowMs)
    {
        var refs = ReferenceParser.ParseAll(VoiceTextNormalizer.Normalize(partialText));
        if (refs.Count == 0) { _candidateKey = null; _candidate = null; return null; }

        var latest = refs[^1];                       // the one being spoken right now
        var key = Key(latest);
        if (key != _candidateKey)
        {
            _candidateKey = key;
            _candidate = latest;
            _candidateSince = nowMs;
            return null;
        }
        if (key != _firedKey && nowMs - _candidateSince >= _stableMs)
        {
            _firedKey = key;
            return _candidate;
        }
        return null;
    }

    /// <summary>Call after a final transcript: the next utterance starts fresh.</summary>
    public void Reset()
    {
        _candidateKey = null;
        _candidate = null;
        _firedKey = null;
    }
}
