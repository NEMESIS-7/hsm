using System.Text;
using System.Text.Json;
using HsmProjector.Core.Songs;

namespace HsmProjector.Core.Voice;

/// <summary>
/// Saves a listening session so it can be checked afterwards:
///   <c>audio.wav</c>     what the speech recogniser heard (16 kHz mono)
///   <c>audio_hq.wav</c>  the same room at full quality (44.1 kHz mono), which song identification needs
///   <c>transcript.txt</c> / <c>events.jsonl</c>  caption phrases, detected verses and operator marks, with times
/// Replay with <c>VoiceBench --session</c> (transcription) and <c>VoiceBench --songs</c> (song ID on the marks).
///
/// Off unless the operator turns it on: it stores what was said in the room.
/// </summary>
public sealed class SessionRecorder : IDisposable
{
    public const int SpeechRate = 16000;
    public const int HighQualityRate = 44100;

    private readonly object _lock = new();
    private readonly WavTrack _audio;
    private WavTrack? _highQuality;
    private readonly StreamWriter _events;
    private readonly StreamWriter _transcript;
    private bool _disposed;

    public string Folder { get; }

    public SessionRecorder(string folder, string deviceName = "", string model = "")
    {
        Folder = folder;
        Directory.CreateDirectory(folder);
        _audio = new WavTrack(Path.Combine(folder, "audio.wav"), SpeechRate);
        _events = new StreamWriter(Path.Combine(folder, "events.jsonl"), false, new UTF8Encoding(false)) { AutoFlush = true };
        _transcript = new StreamWriter(Path.Combine(folder, "transcript.txt"), false, new UTF8Encoding(false)) { AutoFlush = true };
        _transcript.WriteLine($"Listening session {DateTime.Now:yyyy-MM-dd HH:mm:ss}   microphone: {deviceName}   model: {model}");
        _transcript.WriteLine("(times are mm:ss from the start of audio.wav)");
        _transcript.WriteLine();
    }

    /// <summary>Seconds of audio saved so far (what a transcript time stamp is measured against).</summary>
    public double AudioSeconds { get { lock (_lock) return _audio.Seconds; } }

    /// <summary>16 kHz mono 16-bit PCM, as it goes to the recogniser.</summary>
    public void AppendAudio(byte[] pcm, int count)
    {
        lock (_lock) if (!_disposed) _audio.Append(pcm, count);
    }

    /// <summary>44.1 kHz mono 16-bit PCM from the same microphone. The file is created on the first call.</summary>
    public void AppendHighQuality(byte[] pcm, int count)
    {
        lock (_lock)
        {
            if (_disposed) return;
            _highQuality ??= new WavTrack(Path.Combine(Folder, "audio_hq.wav"), HighQualityRate);
            _highQuality.Append(pcm, count);
        }
    }

    /// <summary>A finished phrase of the live caption (ordinary-speech transcript).</summary>
    public void LogCaption(string text)
    {
        if (!string.IsNullOrWhiteSpace(text)) Write("caption", text, text);
    }

    /// <summary>A verse the app detected (explicit reference, quote, or AI paraphrase).</summary>
    public void LogVerse(string reference, string method, double confidence) =>
        Write("verse", reference, $"  → {reference}  ({method}, {confidence:0.00})", method, confidence);

    /// <summary>The operator flagged this moment (e.g. "a song starts here").</summary>
    public void LogMark(string label) => Write("mark", label, $"  ★ MARK: {label}");

    private void Write(string kind, string text, string line, string? method = null, double? confidence = null)
    {
        lock (_lock)
        {
            if (_disposed) return;
            var t = TimeSpan.FromSeconds(_audio.Seconds);
            _transcript.WriteLine($"[{(int)t.TotalMinutes:00}:{t.Seconds:00}] {line}");
            _events.WriteLine(JsonSerializer.Serialize(new { t = Math.Round(_audio.Seconds, 2), kind, text, method, confidence }));
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _audio.Dispose();
            _highQuality?.Dispose();
            _events.Dispose();
            _transcript.Dispose();
        }
    }

    /// <summary>
    /// A growing 16-bit mono WAV whose header is refreshed every few seconds, so a crash or a closed app loses seconds of a
    /// long service, not the whole recording.
    /// </summary>
    private sealed class WavTrack : IDisposable
    {
        private const int HeaderBytes = 44;
        private readonly FileStream _file;
        private readonly int _rate;
        private long _bytes;
        private long _covered;

        public WavTrack(string path, int rate)
        {
            _rate = rate;
            _file = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.Read);
            WriteHeader();                                                  // a valid (empty) WAV from the first moment
        }

        public double Seconds => _bytes / (_rate * 2.0);

        public void Append(byte[] pcm, int count)
        {
            _file.Write(pcm, 0, count);
            _bytes += count;
            if (_bytes - _covered >= _rate * 2 * 5) WriteHeader();          // every 5 s of audio
        }

        private void WriteHeader()
        {
            var header = WavUtil.FromPcm16(Array.Empty<byte>(), _rate)[..HeaderBytes];
            BitConverter.GetBytes((int)(36 + _bytes)).CopyTo(header, 4);
            BitConverter.GetBytes((int)_bytes).CopyTo(header, 40);
            _file.Seek(0, SeekOrigin.Begin);
            _file.Write(header);
            _file.Seek(0, SeekOrigin.End);
            _file.Flush();
            _covered = _bytes;
        }

        public void Dispose()
        {
            WriteHeader();
            _file.Dispose();
        }
    }
}

public sealed record SessionMark(double Seconds, string Label);

/// <summary>Reads back what <see cref="SessionRecorder"/> saved.</summary>
public static class SessionReader
{
    public static IReadOnlyList<SessionMark> Marks(string folder)
    {
        var path = Path.Combine(folder, "events.jsonl");
        if (!File.Exists(path)) return Array.Empty<SessionMark>();
        var marks = new List<SessionMark>();
        foreach (var line in File.ReadLines(path))
        {
            try
            {
                var e = JsonDocument.Parse(line).RootElement;
                if (e.GetProperty("kind").GetString() == "mark")
                    marks.Add(new SessionMark(e.GetProperty("t").GetDouble(), e.GetProperty("text").GetString() ?? ""));
            }
            catch (JsonException) { /* a half-written last line after a crash */ }
        }
        return marks;
    }

    /// <summary>
    /// <paramref name="seconds"/> of audio starting at <paramref name="start"/> from one of the session's WAV files, as a
    /// complete WAV. Returns null if the file is missing or the start is past its end.
    /// </summary>
    public static byte[]? Clip(string folder, string fileName, double start, double seconds)
    {
        var path = Path.Combine(folder, fileName);
        if (!File.Exists(path)) return null;
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (f.Length <= 44) return null;
        var header = new byte[44];
        f.ReadExactly(header);
        var rate = BitConverter.ToInt32(header, 24);
        long from = 44 + (long)(Math.Max(0, start) * rate) * 2;
        if (from >= f.Length) return null;
        var count = (int)Math.Min((long)(seconds * rate) * 2, f.Length - from);
        var pcm = new byte[count - count % 2];
        f.Seek(from, SeekOrigin.Begin);
        f.ReadExactly(pcm);
        return WavUtil.FromPcm16(pcm, rate);
    }
}
