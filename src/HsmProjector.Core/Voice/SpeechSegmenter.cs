namespace HsmProjector.Core.Voice;

/// <summary>A stretch of audio containing speech (16 kHz mono 16-bit) and how much of it was actually voice.</summary>
public sealed record SpeechSegment(byte[] Pcm, int SpeechMs)
{
    public double Seconds => Pcm.Length / 32000.0;
}

public sealed record SegmenterOptions(
    int SilenceMs = 600,       // a pause this long ends a phrase
    int MaxMs = 12000,         // continuous speech (or music) is cut at this length so text keeps appearing
    int MinSpeechMs = 350,     // shorter blips (a cough, a click) are thrown away
    int PreRollMs = 300);      // audio kept from just before speech starts, so first syllables aren't clipped

/// <summary>
/// Cuts a live microphone stream into phrases for an engine that works on whole phrases (Whisper). Voice is detected by
/// loudness relative to a noise floor that follows the room. Silence is never sent on: given silence, Whisper invents words.
/// </summary>
public sealed class SpeechSegmenter
{
    private const int FrameMs = 30;
    private const int FrameBytes = 16000 * 2 * FrameMs / 1000;
    private const double MinThreshold = 120;       // below this RMS (int16 units) nothing counts as speech, however quiet the room
    private const double OverFloor = 2.5;          // speech must be this many times louder than the noise floor

    private readonly SegmenterOptions _o;
    private readonly byte[] _frame = new byte[FrameBytes];
    private int _frameFill;
    private readonly Queue<byte[]> _preRoll = new();
    private readonly MemoryStream _segment = new();
    private double _floor = 60;
    private bool _inSpeech;
    private int _speechMs, _silenceMs;

    public SpeechSegmenter(SegmenterOptions? options = null) => _o = options ?? new SegmenterOptions();

    /// <summary>Feed audio; returns any phrases that just ended.</summary>
    public IReadOnlyList<SpeechSegment> Push(byte[] pcm, int count)
    {
        List<SpeechSegment>? done = null;
        var offset = 0;
        while (offset < count)
        {
            var n = Math.Min(FrameBytes - _frameFill, count - offset);
            Buffer.BlockCopy(pcm, offset, _frame, _frameFill, n);
            _frameFill += n;
            offset += n;
            if (_frameFill < FrameBytes) break;
            _frameFill = 0;
            if (ProcessFrame((byte[])_frame.Clone()) is { } segment) (done ??= new()).Add(segment);
        }
        return (IReadOnlyList<SpeechSegment>?)done ?? Array.Empty<SpeechSegment>();
    }

    /// <summary>End of the stream: whatever phrase is in progress.</summary>
    public SpeechSegment? Flush() => _inSpeech ? Close() : null;

    private static double Rms(byte[] frame)
    {
        double sum = 0;
        for (var i = 0; i + 1 < frame.Length; i += 2)
        {
            double s = (short)(frame[i] | (frame[i + 1] << 8));
            sum += s * s;
        }
        return Math.Sqrt(sum / (frame.Length / 2));
    }

    private SpeechSegment? ProcessFrame(byte[] frame)
    {
        var level = Rms(frame);
        var voiced = level > Math.Max(MinThreshold, _floor * OverFloor);

        // The floor drops at once when the room gets quieter and creeps up slowly (about 15 s) when it gets louder,
        // so steady noise (fans, hum) stops counting as speech without a long sentence being mistaken for noise.
        if (level < _floor) _floor = level;
        else _floor += (level - _floor) * (voiced ? 0.002 : 0.02);

        if (!_inSpeech)
        {
            _preRoll.Enqueue(frame);
            while (_preRoll.Count * FrameMs > _o.PreRollMs) _preRoll.Dequeue();
            if (!voiced) return null;
            _inSpeech = true;
            _speechMs = FrameMs;
            _silenceMs = 0;
            _segment.SetLength(0);
            foreach (var f in _preRoll) _segment.Write(f);
            _preRoll.Clear();
            return null;
        }

        _segment.Write(frame);
        if (voiced) { _speechMs += FrameMs; _silenceMs = 0; }
        else _silenceMs += FrameMs;

        var lengthMs = _segment.Length / 32;
        return _silenceMs >= _o.SilenceMs || lengthMs >= _o.MaxMs ? Close() : null;
    }

    private SpeechSegment? Close()
    {
        _inSpeech = false;
        var result = _speechMs >= _o.MinSpeechMs ? new SpeechSegment(_segment.ToArray(), _speechMs) : null;
        _segment.SetLength(0);
        _speechMs = _silenceMs = 0;
        return result;
    }
}
