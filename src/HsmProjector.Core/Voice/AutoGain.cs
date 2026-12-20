namespace HsmProjector.Core.Voice;

/// <summary>
/// Automatic volume control for the microphone stream (16-bit mono), applied before recognition. A distant or low-gain
/// microphone leaves speech so quiet that it is mistaken for silence and never reaches the recogniser; this brings it up
/// to a normal level. Loud audio is left alone. The gain drops at once when the sound gets louder (so nothing clips),
/// rises gradually when it gets quieter, and is held during silence so that background hiss is not blown up.
/// </summary>
public sealed class AutoGain
{
    public const double MaxGain = 30;
    private const double TargetPeak = 0.35 * 32767;      // loud syllables end up around -9 dB
    private const double SilencePeak = 40;                // below this (about -58 dB) a chunk is silence: don't chase it
    private const double Decay = 0.97;                    // how fast the remembered loudness fades, per 100 ms

    private double _loud;                                  // recent loud level, in sample units
    private double _gain = 1;

    public double Gain => _gain;

    /// <summary>Returns a louder copy of the chunk (or an unchanged copy when no boost is needed).</summary>
    public byte[] Process(byte[] pcm, int count)
    {
        var result = new byte[count];
        var peak = 0;
        for (var i = 0; i + 1 < count; i += 2)
        {
            var a = Math.Abs((int)(short)(pcm[i] | (pcm[i + 1] << 8)));
            if (a > peak) peak = a;
        }

        var previous = _gain;
        var chunks = Math.Max(count / 3200.0, 0.01);       // this chunk's length in 100 ms units
        if (peak > SilencePeak)
        {
            // Start from the first real sound at its own level instead of creeping up over many seconds.
            var first = _loud <= 0;
            _loud = Math.Max(peak, _loud * Math.Pow(Decay, chunks));
            var wanted = Math.Clamp(TargetPeak / _loud, 1, MaxGain);
            if (first || wanted < _gain) _gain = wanted;
            else _gain += (wanted - _gain) * Math.Min(1, 0.15 * chunks);
        }

        // Never let this chunk clip, whatever the history says.
        if (peak > 0) _gain = Math.Min(_gain, Math.Max(1, 32000.0 / peak));

        var samples = count / 2;
        var start = Math.Min(previous, peak > 0 ? Math.Max(1, 32000.0 / peak) : previous);
        for (var n = 0; n < samples; n++)
        {
            // glide from the previous gain over the first part of the chunk to avoid clicks
            var g = n < 160 ? start + (_gain - start) * n / 160.0 : _gain;
            var s = (short)(pcm[2 * n] | (pcm[2 * n + 1] << 8));
            var v = (int)Math.Clamp(s * g, short.MinValue, short.MaxValue);
            result[2 * n] = (byte)v;
            result[2 * n + 1] = (byte)(v >> 8);
        }
        return result;
    }

    public void Reset()
    {
        _loud = 0;
        _gain = 1;
    }
}
