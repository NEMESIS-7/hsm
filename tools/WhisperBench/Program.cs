// WhisperBench — Whisper vs Vosk on IDENTICAL audio: word accuracy, verse detection and speed.
//
//   WhisperBench <whisper-model.bin> <vosk-model-dir> [--gpu N] [--cpu] [--prompt]
//       built-in test set (Windows voices, clean and noisy)
//   WhisperBench <whisper-model.bin> <vosk-model-dir> --session <folder> [--script file.txt]
//       a recording saved by the app (audio.wav), optionally scored against the text that was read
//
// Synthetic voices are an easy case: use them to compare engines and measure speed, not to judge real services.

using System.Diagnostics;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using System.Text;
using System.Text.Json;
using HsmProjector.Core.Bible;
using HsmProjector.Core.Voice;
using Vosk;
using Whisper.net;
using Whisper.net.LibraryLoader;
using Whisper.net.Logger;
using NAudio.Wave;
using Whisper.net.SamplingStrategy;

if (args.Length < 2) { Console.WriteLine("usage: WhisperBench <whisper-model.bin> <vosk-model-dir> [--gpu N] [--cpu] [--prompt] [--session dir [--script file]]"); return; }
var whisperPath = args[0];
var voskDir = args[1];
string? Arg(string name) => args.SkipWhile(a => a != name).Skip(1).FirstOrDefault();
var useCpu = args.Contains("--cpu");
var gpu = int.TryParse(Arg("--gpu"), out var g) ? g : 0;
var usePrompt = args.Contains("--prompt");

// ── Load both engines ──────────────────────────────────────────────────────────
RuntimeOptions.RuntimeLibraryOrder = useCpu
    ? new List<RuntimeLibrary> { RuntimeLibrary.Cpu }
    : new List<RuntimeLibrary> { RuntimeLibrary.Vulkan, RuntimeLibrary.Cpu };
var gpuLines = new List<string>();
using var logger = LogProvider.AddLogger((_, message) =>
{
    if (message is null) return;
    if (message.Contains("ggml_vulkan:") || message.Contains("using Vulkan", StringComparison.OrdinalIgnoreCase) || message.Contains("backend", StringComparison.OrdinalIgnoreCase))
        lock (gpuLines) gpuLines.Add(message.Trim());
});
var sw = Stopwatch.StartNew();
using var factory = WhisperFactory.FromPath(whisperPath, new WhisperFactoryOptions { UseGpu = !useCpu, GpuDevice = gpu });
var builder = factory.CreateBuilder().WithLanguage("en");
if (usePrompt)
    builder = builder.WithPrompt("A church sermon. Bible references such as Romans 8:28, John 3:16, Philippians 4:13, Habakkuk, Thessalonians, Haggai, Zechariah, Malachi.");
await using var processor = builder.Build();
var whisperLoad = sw.Elapsed.TotalSeconds;
sw.Restart();
Vosk.Vosk.SetLogLevel(-1);
using var vosk = new Model(voskDir);
var voskLoad = sw.Elapsed.TotalSeconds;
var grammarJson = JsonSerializer.Serialize(BibleGrammar.Words);

async Task<(string Text, double Ms)> Whisper(byte[] pcm)
{
    var floats = new float[pcm.Length / 2];
    for (var i = 0; i < floats.Length; i++) floats[i] = BitConverter.ToInt16(pcm, i * 2) / 32768f;
    var t = Stopwatch.StartNew();
    var sb = new StringBuilder();
    await foreach (var segment in processor.ProcessAsync(floats)) sb.Append(segment.Text);
    return (sb.ToString().Trim(), t.Elapsed.TotalMilliseconds);
}

string VoskRead(byte[] pcm, bool grammar)
{
    using var rec = grammar ? new VoskRecognizer(vosk, 16000f, grammarJson) : new VoskRecognizer(vosk, 16000f);
    var sb = new StringBuilder();
    var padded = pcm.Concat(new byte[16000]).ToArray();
    for (var off = 0; off < padded.Length; off += 3200)
    {
        var len = Math.Min(3200, padded.Length - off);
        if (rec.AcceptWaveform(padded[off..(off + len)], len)) sb.Append(' ').Append(JsonDocument.Parse(rec.Result()).RootElement.GetProperty("text").GetString());
    }
    sb.Append(' ').Append(JsonDocument.Parse(rec.FinalResult()).RootElement.GetProperty("text").GetString());
    return sb.ToString().Replace("[unk]", "").Trim();
}

// Warm-up (first GPU run compiles shaders) — timed separately.
var warm = await Whisper(new byte[32000]);
Console.WriteLine($"Whisper: {Path.GetFileName(whisperPath)}   load {whisperLoad:0.0} s, first run {warm.Ms / 1000:0.0} s   runtime: {RuntimeOptions.LoadedLibrary}{(useCpu ? "" : $" (GPU #{gpu})")}{(usePrompt ? "  with church prompt" : "")}");
Console.WriteLine($"Vosk   : {Path.GetFileName(voskDir)}   load {voskLoad:0.0} s");
foreach (var line in gpuLines.Where(l => l.Contains("ggml_vulkan:")).Distinct().Take(5)) Console.WriteLine("   " + line);

// Numbers are written differently by the two engines ("8:28" vs "eight twenty eight"): compare after the app's normaliser.
WerResult Wer(string said, string heard) => WordErrorRate.Compute(VoiceTextNormalizer.Normalize(said.ToLowerInvariant()), VoiceTextNormalizer.Normalize(heard.ToLowerInvariant()));

// ── Any audio file (m4a, mp3, wav…) ────────────────────────────────────────────
//   --file <audio> --stats                         level, noise and clipping over the whole file
//   --file <audio> --full [--out text.txt]         transcribe all of it (timestamps), with the current settings
//   --file <audio> --compare --at 600,1800 [--len 120] [--terms "extra words"] [--outdir dir]
//                                                  the same excerpts through different settings
if (Arg("--file") is { } audioFile)
{
    float[] all;
    using (var reader = new NAudio.Wave.MediaFoundationReader(audioFile))
    {
        NAudio.Wave.ISampleProvider source = reader.ToSampleProvider();
        if (source.WaveFormat.Channels == 2) source = new NAudio.Wave.SampleProviders.StereoToMonoSampleProvider(source) { LeftVolume = 0.5f, RightVolume = 0.5f };
        source = new NAudio.Wave.SampleProviders.WdlResamplingSampleProvider(source, 16000);
        var list = new List<float>((int)(reader.TotalTime.TotalSeconds * 16000) + 16000);
        var buf = new float[16000];
        int n;
        while ((n = source.Read(buf, 0, buf.Length)) > 0) list.AddRange(buf.AsSpan(0, n).ToArray());
        all = list.ToArray();
    }
    string Clock(double s) => $"{(int)(s / 3600):0}:{(int)(s / 60) % 60:00}:{(int)s % 60:00}";
    Console.WriteLine($"{Path.GetFileName(audioFile)}: {Clock(all.Length / 16000.0)} of audio");

    if (args.Contains("--stats"))
    {
        double Db(double v) => v <= 0 ? -120 : 20 * Math.Log10(v);
        var frames = new List<double>();
        double peak = 0, sum = 0; long clipped = 0;
        for (var i = 0; i < all.Length; i++)
        {
            var a = Math.Abs(all[i]); if (a > peak) peak = a; if (a >= 0.99) clipped++; sum += (double)all[i] * all[i];
        }
        for (var o = 0; o + 480 <= all.Length; o += 480) { double q = 0; for (var i = 0; i < 480; i++) q += (double)all[o + i] * all[o + i]; frames.Add(Math.Sqrt(q / 480)); }
        var sorted = frames.OrderBy(x => x).ToList();
        double P(double p) => sorted[(int)Math.Min(sorted.Count - 1, sorted.Count * p)];
        Console.WriteLine($"peak {Db(peak):0.0} dBFS   average {Db(Math.Sqrt(sum / all.Length)):0.0} dBFS   clipped samples {clipped}");
        Console.WriteLine($"quiet parts (10th percentile) {Db(P(0.10)):0.0} dBFS   typical {Db(P(0.5)):0.0}   loud speech (90th) {Db(P(0.90)):0.0}   → speech above background about {Db(P(0.90)) - Db(P(0.10)):0} dB");
        Console.WriteLine("loudness by 5-minute block (loud-speech level):");
        for (var b = 0; b * 10000 < frames.Count; b++)
        {
            var block = frames.Skip(b * 10000).Take(10000).OrderBy(x => x).ToList();
            Console.WriteLine($"   {Clock(b * 300),8}  {Db(block[(int)(block.Count * 0.9)]),6:0.0} dBFS   background {Db(block[(int)(block.Count * 0.1)]),6:0.0}");
        }
        return;
    }

    byte[] Bytes(float[] f, float gain = 1f)
    {
        var b = new byte[f.Length * 2];
        for (var i = 0; i < f.Length; i++) BitConverter.GetBytes((short)Math.Clamp(f[i] * gain * 32767f, short.MinValue, short.MaxValue)).CopyTo(b, i * 2);
        return b;
    }
    async Task<List<(double T, string Text)>> Whole(WhisperProcessor p, float[] audio)
    {
        var res = new List<(double, string)>();
        await foreach (var s in p.ProcessAsync(audio)) res.Add((s.Start.TotalSeconds, s.Text.Trim()));
        return res;
    }

    if (args.Contains("--full"))
    {
        var t = Stopwatch.StartNew();
        var res = await Whole(processor, all);
        Console.WriteLine($"transcribed in {t.Elapsed.TotalMinutes:0.0} min ({all.Length / 16000.0 / t.Elapsed.TotalSeconds:0.0}× real time), {res.Count} lines");
        var text = string.Join(Environment.NewLine, res.Select(r => $"[{Clock(r.Item1)}] {r.Item2}"));
        if (Arg("--out") is { } outPath) { File.WriteAllText(outPath, text); Console.WriteLine($"written to {outPath}"); }
        else Console.WriteLine(text);
        return;
    }

    // --compare
    var starts = (Arg("--at") ?? "0").Split(',').Select(double.Parse).ToList();
    var seconds = double.TryParse(Arg("--len"), out var ln) ? ln : 120;
    var terms = "A church sermon in Ghana. Bible, Holy Spirit, Jesus Christ, hallelujah, amen. Romans, Corinthians, Philippians, Thessalonians, Habakkuk, Deuteronomy. " + (Arg("--terms") ?? "");
    var plain = factory.CreateBuilder().WithLanguage("en").Build();
    var prompted = factory.CreateBuilder().WithLanguage("en").WithPrompt(terms).Build();
    var beamBuilder = factory.CreateBuilder().WithLanguage("en").WithPrompt(terms);
    beamBuilder.WithBeamSearchSamplingStrategy(b => b.WithBeamSize(5));
    var beam = beamBuilder.Build();

    async Task<string> AsApp(WhisperProcessor p, float[] audio, SegmenterOptions? o, bool level)
    {
        var seg = new SpeechSegmenter(o);
        var pcm = Bytes(audio);
        var phrases = new List<SpeechSegment>(seg.Push(pcm, pcm.Length));
        if (seg.Flush() is { } last) phrases.Add(last);
        var sb = new StringBuilder();
        foreach (var ph in phrases)
        {
            var f = new float[Math.Max(ph.Pcm.Length / 2, 16000)];
            for (var i = 0; i < ph.Pcm.Length / 2; i++) f[i] = BitConverter.ToInt16(ph.Pcm, i * 2) / 32768f;
            if (level) { var m = f.Max(Math.Abs); if (m > 0.001f) { var g = Math.Min(0.9f / m, 20f); for (var i = 0; i < f.Length; i++) f[i] *= g; } }
            var text = new StringBuilder();
            await foreach (var s in p.ProcessAsync(f)) text.Append(s.Text);
            var clean = WhisperText.Clean(text.ToString().Trim(), ph.SpeechMs);
            if (clean.Length > 0) sb.AppendLine(clean);
        }
        return sb.ToString().Trim();
    }

    var variants = new (string Name, Func<float[], Task<string>> Run)[]
    {
        ("A app today (0.6 s pause, 12 s max)",       a => AsApp(plain, a, null, false)),
        ("B app + church words",                       a => AsApp(prompted, a, null, false)),
        ("C app + longer phrases (1.0 s, 24 s)",       a => AsApp(plain, a, new SegmenterOptions(SilenceMs: 1000, MaxMs: 24000), false)),
        ("D app + volume levelling",                   a => AsApp(plain, a, null, true)),
        ("E app + longer + words + levelling",         a => AsApp(prompted, a, new SegmenterOptions(SilenceMs: 1000, MaxMs: 24000), true)),
        ("R reference: whole excerpt, words, beam 5",  async a => string.Join(Environment.NewLine, (await Whole(beam, a)).Select(x => x.Text))),
        ("V Vosk (basic engine)",                      a => Task.FromResult(VoskRead(Bytes(a), false))),
        ("F boost BEFORE detection, 0.6 s/12 s",       a => AsApp(plain, Boost(a), null, false)),
        ("G boost BEFORE detection, 1.0 s/24 s",       a => AsApp(plain, Boost(a), new SegmenterOptions(SilenceMs: 1000, MaxMs: 24000), false)),
    };
    // Raise the whole excerpt so its loudest 0.1% of samples sits at half scale (what an automatic gain control would do).
    float[] Boost(float[] a)
    {
        var mags = a.Select(Math.Abs).OrderBy(x => x).ToArray();
        var loud = mags[(int)(mags.Length * 0.999)];
        var g = loud > 0.0005f ? Math.Min(0.5f / loud, 30f) : 1f;
        return a.Select(x => Math.Clamp(x * g, -1f, 1f)).ToArray();
    }
    // How much of the audio the speech detector actually hands to Whisper.
    double Kept(float[] a, SegmenterOptions? o)
    {
        var seg = new SpeechSegmenter(o); var pcm = Bytes(a);
        var list = new List<SpeechSegment>(seg.Push(pcm, pcm.Length)); if (seg.Flush() is { } l) list.Add(l);
        return 100.0 * list.Sum(x => x.Seconds) / (a.Length / 16000.0);
    }
    // The app's own automatic gain, fed in 100 ms chunks like a microphone, with the phrase settings under test.
    float[] Agc(float[] a)
    {
        var gain = new AutoGain(); var pcm = Bytes(a); var outp = new float[a.Length];
        for (var off = 0; off < pcm.Length; off += 3200)
        {
            var len = Math.Min(3200, pcm.Length - off);
            var c = gain.Process(pcm[off..(off + len)], len);
            for (var i = 0; i + 1 < c.Length; i += 2) outp[(off + i) / 2] = BitConverter.ToInt16(c, i) / 32768f;
        }
        return outp;
    }
    variants = variants.Concat(new (string Name, Func<float[], Task<string>> Run)[]
    {
        ("H auto gain, 0.6 s/12 s",  a => AsApp(plain, Agc(a), null, false)),
        ("I auto gain, 0.8 s/15 s",  a => AsApp(plain, Agc(a), new SegmenterOptions(SilenceMs: 800, MaxMs: 15000), false)),
        ("J auto gain, 1.0 s/24 s",  a => AsApp(plain, Agc(a), new SegmenterOptions(SilenceMs: 1000, MaxMs: 24000), false)),
        ("K no gain,   0.8 s/15 s",  a => AsApp(plain, a, new SegmenterOptions(SilenceMs: 800, MaxMs: 15000), false)),
    }).ToArray();
    // --attenuate 0.2 makes the excerpt quieter first (to test a weak microphone on audio whose words are known)
    if (double.TryParse(Arg("--attenuate"), System.Globalization.CultureInfo.InvariantCulture, out var att))
        for (var i = 0; i < all.Length; i++) all[i] = (float)(all[i] * att);
    var truth = Arg("--truth") is { } tp ? File.ReadAllText(tp) : null;
    // --cloud: ALSO send the excerpts to the cloud service saved in the app's settings (this uploads that audio).
    if (args.Contains("--cloud"))
    {
        var cs = new HsmProjector.Core.Services.SettingsService().Current.CloudSpeech;
        if (string.IsNullOrWhiteSpace(cs.ApiKey)) { Console.WriteLine("No cloud key saved: add it in the app under Settings, then Save settings."); return; }
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(90) };
        var remote = new RemoteTranscriber(cs.Address, cs.ApiKey, cs.Model, http);
        Console.WriteLine($"Uploading excerpts to {(cs.Address.Length == 0 ? RemoteTranscriber.GroqAddress : cs.Address)} ({cs.Model})");
        async Task<string> Send(byte[] pcm)
        {
            for (var attempt = 0; ; attempt++)
            {
                try { return await remote.TranscribeAsync(pcm, CancellationToken.None); }
                catch (CloudTranscriptionException ex) when (!ex.Permanent && attempt < 5)
                {
                    Console.WriteLine($"    {ex.Message} waiting {ex.RetryAfter.TotalSeconds:0} s");
                    await Task.Delay(ex.RetryAfter);
                }
            }
        }
        variants = variants.Concat(new (string Name, Func<float[], Task<string>> Run)[]
        {
            ("X cloud, phrases as the app cuts them", async a =>
            {
                var seg = new SpeechSegmenter(new SegmenterOptions(SilenceMs: 800, MaxMs: 15000));
                var pcm = Bytes(Agc(a));
                var phrases = new List<SpeechSegment>(seg.Push(pcm, pcm.Length));
                if (seg.Flush() is { } last) phrases.Add(last);
                var sb = new StringBuilder();
                foreach (var ph in phrases)
                {
                    var clean = WhisperText.Clean(await Send(ph.Pcm), ph.SpeechMs);
                    if (clean.Length > 0) sb.AppendLine(clean);
                }
                return sb.ToString().Trim();
            }),
            ("Y cloud, whole excerpt at once", async a => await Send(Bytes(Agc(a)))),
        }).ToArray();
    }
    if (Arg("--only") is { } only) variants = variants.Where(v => only.Split(',').Contains(v.Name[..1])).ToArray();
    foreach (var s0 in starts)
    {
        var ex = all.Skip((int)(s0 * 16000)).Take((int)(seconds * 16000)).ToArray();
        Console.WriteLine($"  at {Clock(s0)}: audio passed to Whisper — today {Kept(ex, null):0}%   boosted first {Kept(Boost(ex), null):0}%   (the rest is treated as silence)");
    }
    var outdir = Arg("--outdir");
    if (outdir is not null) Directory.CreateDirectory(outdir);
    var totals = variants.ToDictionary(v => v.Name, _ => (Words: 0, Diff: 0, Sec: 0.0));
    foreach (var s0 in starts)
    {
        var excerpt = all.Skip((int)(s0 * 16000)).Take((int)(seconds * 16000)).ToArray();
        var texts = new Dictionary<string, string>();
        var times = new Dictionary<string, double>();
        foreach (var (name, run) in variants)
        {
            var t = Stopwatch.StartNew();
            texts[name] = await run(excerpt);
            times[name] = t.Elapsed.TotalSeconds;
        }
        var reference = texts[variants.First(v => v.Name.StartsWith("R ")).Name];
        foreach (var (name, _) in variants)
        {
            var w = Wer(reference, texts[name]);
            var tot = totals[name];
            totals[name] = (tot.Words + w.ReferenceWords, tot.Diff + w.Errors, tot.Sec + times[name]);
            if (outdir is not null) File.WriteAllText(Path.Combine(outdir, $"{(int)s0:0000}s_{name[0]}.txt"), texts[name]);
            if (truth is not null)
            {
                var tw = Wer(truth, texts[name]);          // share of the KNOWN words that came out right (extra talk is ignored)
                Console.WriteLine($"    {name,-44} known passage recovered: {100.0 * (tw.ReferenceWords - tw.Substitutions - tw.Deletions) / tw.ReferenceWords,5:0.0}%  ({times[name]:0} s)");
            }
        }
    }
    Console.WriteLine($"\n{starts.Count} excerpt(s) of {seconds:0} s. 'Agreement' is with variant R, which is NOT ground truth — only a stronger reading.");
    Console.WriteLine($"{"variant",-46}{"agreement with R",18}{"words",8}{"seconds",9}");
    foreach (var (name, _) in variants)
    {
        var t = totals[name];
        var words = outdir is null ? 0 : Directory.GetFiles(outdir, $"*_{name[0]}.txt").Sum(f => WordErrorRate.Words(File.ReadAllText(f)).Length);
        Console.WriteLine($"{name,-46}{100.0 * Math.Max(0, t.Words - t.Diff) / Math.Max(1, t.Words),17:0.0}%{words,8}{t.Sec,9:0}");
    }
    return;
}

// ── A saved session ────────────────────────────────────────────────────────────
if (Arg("--session") is { } folder)
{
    var pcm = File.ReadAllBytes(Path.Combine(folder, "audio.wav"))[44..];
    var seconds = pcm.Length / 32000.0;
    var w = await Whisper(pcm);
    sw.Restart();
    var v = VoskRead(pcm, grammar: false);
    var vms = sw.Elapsed.TotalMilliseconds;
    Console.WriteLine($"\nSession {Path.GetFileName(folder)} — {seconds:0} s of audio");
    Console.WriteLine($"\nWHISPER ({w.Ms / 1000:0.0} s to process = {seconds / (w.Ms / 1000):0.0}× faster than real time):\n{w.Text}");
    Console.WriteLine($"\nVOSK ({vms / 1000:0.0} s = {seconds / (vms / 1000):0.0}× faster than real time):\n{v}");
    if (Arg("--script") is { } scriptPath)
    {
        var script = File.ReadAllText(scriptPath);
        Console.WriteLine($"\nAgainst the script:  Whisper {100 * Wer(script, w.Text).Accuracy:0.0}% words right    Vosk {100 * Wer(script, v).Accuracy:0.0}%");
    }
    return;
}

// ── Built-in test set ──────────────────────────────────────────────────────────
(string Said, BibleRef? Ref)[] set =
{
    ("good morning church we are so glad that you could join us today", null),
    ("before we begin let us bow our heads and thank the lord for his faithfulness this week", null),
    ("the offering will be received after the choir ministers and then we will hear the announcements", null),
    ("i want to talk to you this morning about forgiveness and what it costs us to let go", null),
    ("when you are going through a difficult season remember that god has not abandoned you", null),
    ("our youth fellowship meets on friday evening at six thirty in the main auditorium", null),
    ("turn with me to romans chapter eight verse twenty eight", new BibleRef("romans", 8, 28)),
    ("our text today is taken from philippians chapter four verse thirteen", new BibleRef("philippians", 4, 13)),
    ("let us read john chapter three and verse sixteen", new BibleRef("john", 3, 16)),
    ("open your bibles to habakkuk chapter two verse three", new BibleRef("habakkuk", 2, 3)),
    ("first thessalonians chapter five verse eighteen", new BibleRef("1thessalonians", 5, 18)),
    ("psalm one hundred and nineteen verse one hundred and five", new BibleRef("psalms", 119, 105)),
    ("galatians chapter five verses twenty two to twenty three", new BibleRef("galatians", 5, 22, 23)),
    ("and so the scripture says for god so loved the world that he gave his only begotten son", null),
    ("the lord is my shepherd i shall not want he maketh me to lie down in green pastures", null),
    ("brothers and sisters i can do all things through christ which strengtheneth me", null),
};
var rng = new Random(7);
byte[] Speak(string text, string voice)
{
    var path = Path.Combine(Path.GetTempPath(), $"wb-{Environment.ProcessId}.wav");
    using (var s = new SpeechSynthesizer())
    {
        s.SelectVoice(voice);
        s.SetOutputToWaveFile(path, new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
        s.Speak(text);
    }
    var all = File.ReadAllBytes(path); File.Delete(path);
    return all[44..];
}
byte[] Noisy(byte[] pcm, double snrDb)
{
    var samples = new double[pcm.Length / 2];
    for (var i = 0; i < samples.Length; i++) samples[i] = BitConverter.ToInt16(pcm, i * 2) * 0.6;
    var rms = Math.Sqrt(samples.Average(x => x * x));
    var noise = rms / Math.Pow(10, snrDb / 20);
    var outp = new byte[pcm.Length];
    for (var i = 0; i < samples.Length; i++)
    {
        var gauss = Math.Sqrt(-2 * Math.Log(1 - rng.NextDouble())) * Math.Cos(2 * Math.PI * rng.NextDouble());
        BitConverter.GetBytes((short)Math.Clamp(samples[i] + gauss * noise, short.MinValue, short.MaxValue)).CopyTo(outp, i * 2);
    }
    return outp;
}

var bible = new BibleService();
bible.LoadTranslationFromFile("kjv", Path.Combine(HsmProjector.Core.Storage.AppPaths.ResolveDataDir(), "kjv.json"));
foreach (var (condition, snr) in new[] { ("clean", (double?)null), ("noisy (SNR 8 dB)", 8.0), ("very noisy (SNR 3 dB)", 3.0) })
{
    int wErr = 0, vErr = 0, words = 0, wRef = 0, vRef = 0, refs = 0;
    var times = new List<double>(); var audio = new List<double>(); var examples = new List<string>();
    var i = 0;
    foreach (var (said, expected) in set)
    {
        var pcm = Speak(said, i++ % 2 == 0 ? "Microsoft David Desktop" : "Microsoft Zira Desktop");
        if (snr is { } db) pcm = Noisy(pcm, db);
        var w = await Whisper(pcm);
        var vFree = VoskRead(pcm, grammar: false);
        var ww = Wer(said, w.Text); var vw = Wer(said, vFree);
        wErr += ww.Errors; vErr += vw.Errors; words += ww.ReferenceWords;
        times.Add(w.Ms); audio.Add(pcm.Length / 32000.0);
        if (expected is not null)
        {
            refs++;
            // Vosk gets the app's real chain (grammar + free-vocabulary rescue); Whisper's text goes straight to the parser.
            var vChain = BookRescue.Merge(VoskRead(pcm, grammar: true), vFree);
            if (AccuracyTest.Score(expected, vChain, bible).IsHit) vRef++;
            if (AccuracyTest.Score(expected, w.Text, bible).IsHit) wRef++;
            else examples.Add($"    verse missed by Whisper: “{w.Text}”");
        }
        if (ww.Errors > 1 && examples.Count < 6) examples.Add($"    said    : {said}\n    whisper : {w.Text}\n    vosk    : {vFree}");
    }
    times.Sort();
    Console.WriteLine($"\n== {condition}: {set.Length} utterances, {words} words");
    Console.WriteLine($"   words right     Whisper {100.0 * (words - wErr) / words,5:0.0}%    Vosk {100.0 * (words - vErr) / words,5:0.0}%");
    Console.WriteLine($"   verses detected Whisper {wRef}/{refs}       Vosk (app chain) {vRef}/{refs}");
    Console.WriteLine($"   Whisper time per utterance: median {times[times.Count / 2] / 1000:0.00} s, slowest {times[^1] / 1000:0.00} s (utterances average {audio.Average():0.0} s)");
    foreach (var e in examples.Take(4)) Console.WriteLine(e);
}
