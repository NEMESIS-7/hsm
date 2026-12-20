using NAudio.Wave;
using HsmProjector.Core.Songs;

namespace HsmProjector.App.Audio;

/// <summary>Microphone access via NAudio. Replaces MediaRecorder / AudioContext in the Electron app.</summary>
public sealed class MicrophoneService
{
    public IReadOnlyList<string> ListDevices()
    {
        var names = new List<string>();
        for (var i = 0; i < WaveInEvent.DeviceCount; i++) names.Add(WaveInEvent.GetCapabilities(i).ProductName);
        return names;
    }

    // "Stereo Mix" and friends record what the SPEAKERS play, not a microphone. Windows sometimes makes
    // one of them the default recording device, which silently gives an app nothing but silence.
    private static readonly string[] LoopbackNames = { "stereo mix", "what u hear", "what you hear", "loopback", "wave out", "mixage" };

    public static bool IsLoopback(string deviceName) =>
        LoopbackNames.Any(n => deviceName.Contains(n, StringComparison.OrdinalIgnoreCase));

    /// <summary>WaveIn names are cut to 31 characters, Windows' friendly names are not — compare by prefix.</summary>
    private static bool SameDevice(string waveInName, string friendlyName) =>
        friendlyName.StartsWith(waveInName, StringComparison.OrdinalIgnoreCase) ||
        waveInName.StartsWith(friendlyName[..Math.Min(31, friendlyName.Length)], StringComparison.OrdinalIgnoreCase);

    private static int WaveInIndexOf(string friendlyName)
    {
        for (var i = 0; i < WaveInEvent.DeviceCount; i++)
            if (SameDevice(WaveInEvent.GetCapabilities(i).ProductName, friendlyName)) return i;
        return -1;
    }

    /// <summary>
    /// Pick the real microphone when the operator has not chosen one: Windows' default recording device,
    /// then its default communications device, skipping loopback devices; else the first non-loopback input.
    /// </summary>
    private static int DefaultCaptureIndex()
    {
        try
        {
            using var enumerator = new NAudio.CoreAudioApi.MMDeviceEnumerator();
            foreach (var role in new[] { NAudio.CoreAudioApi.Role.Console, NAudio.CoreAudioApi.Role.Communications })
            {
                try
                {
                    using var dev = enumerator.GetDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Capture, role);
                    if (IsLoopback(dev.FriendlyName)) continue;
                    var idx = WaveInIndexOf(dev.FriendlyName);
                    if (idx >= 0) return idx;
                }
                catch { /* no default device for this role */ }
            }
        }
        catch { /* Core Audio unavailable — fall through */ }

        for (var i = 0; i < WaveInEvent.DeviceCount; i++)
            if (!IsLoopback(WaveInEvent.GetCapabilities(i).ProductName)) return i;
        return -1; // WAVE_MAPPER
    }

    private static int DeviceIndex(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return DefaultCaptureIndex();
        for (var i = 0; i < WaveInEvent.DeviceCount; i++)
            if (WaveInEvent.GetCapabilities(i).ProductName.StartsWith(name, StringComparison.OrdinalIgnoreCase)) return i;
        return DefaultCaptureIndex();
    }

    /// <summary>The device that will actually be recorded from (for showing to the operator).</summary>
    public string ResolveDeviceName(string? name)
    {
        var i = DeviceIndex(name);
        return i >= 0 && i < WaveInEvent.DeviceCount ? WaveInEvent.GetCapabilities(i).ProductName : "Windows default";
    }

    /// <summary>Peak amplitude of a 16-bit mono PCM block, 0.0 (silence) to 1.0 (full scale).</summary>
    public static double Peak(byte[] pcm, int count)
    {
        var max = 0;
        for (var i = 0; i + 1 < count; i += 2)
        {
            var s = Math.Abs((short)(pcm[i] | (pcm[i + 1] << 8)));
            if (s > max) max = s;
        }
        return max / 32768.0;
    }

    public bool HasMicrophone => WaveInEvent.DeviceCount > 0;

    /// <summary>Stream mono 16-bit PCM — 16 kHz by default (what Vosk and Azure expect). Dispose to stop.
    /// Windows lets the same microphone be streamed twice, e.g. a second 44.1 kHz copy for a session recording.</summary>
    public IDisposable StartStreaming(string? deviceName, Action<byte[], int> onData, Action<string> onError, int sampleRate = 16000)
    {
        if (!HasMicrophone) throw new InvalidOperationException("No microphone found.");
        var waveIn = new WaveInEvent
        {
            DeviceNumber = DeviceIndex(deviceName),
            WaveFormat = new WaveFormat(sampleRate, 16, 1),
            BufferMilliseconds = 100,
        };
        waveIn.DataAvailable += (_, e) =>
        {
            var copy = new byte[e.BytesRecorded];
            Buffer.BlockCopy(e.Buffer, 0, copy, 0, e.BytesRecorded);
            onData(copy, copy.Length);
        };
        waveIn.RecordingStopped += (_, e) => { if (e.Exception is not null) onError(e.Exception.Message); };
        waveIn.StartRecording();
        return new Handle(waveIn);
    }

    /// <summary>Record a fixed-length sample as a mono WAV (44.1 kHz — what song-ID services expect).</summary>
    public async Task<byte[]> RecordWavAsync(string? deviceName, TimeSpan duration, CancellationToken ct)
    {
        if (!HasMicrophone) throw new InvalidOperationException("No microphone found.");
        const int rate = 44100;
        using var pcm = new MemoryStream();
        using var waveIn = new WaveInEvent
        {
            DeviceNumber = DeviceIndex(deviceName),
            WaveFormat = new WaveFormat(rate, 16, 1),
            BufferMilliseconds = 100,
        };
        waveIn.DataAvailable += (_, e) => { lock (pcm) pcm.Write(e.Buffer, 0, e.BytesRecorded); };
        waveIn.StartRecording();
        try { await Task.Delay(duration, ct); }
        finally { waveIn.StopRecording(); }

        byte[] data;
        lock (pcm) data = pcm.ToArray();
        return WavUtil.FromPcm16(data, rate);
    }

    private sealed class Handle : IDisposable
    {
        private WaveInEvent? _w;
        public Handle(WaveInEvent w) => _w = w;
        public void Dispose()
        {
            var w = Interlocked.Exchange(ref _w, null);
            if (w is null) return;
            try { w.StopRecording(); } catch { /* device gone */ }
            w.Dispose();
        }
    }
}
