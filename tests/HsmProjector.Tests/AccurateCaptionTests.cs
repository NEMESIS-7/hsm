using HsmProjector.Core.Bible;
using HsmProjector.Core.Services;
using HsmProjector.Core.Voice;
using Xunit;

namespace HsmProjector.Tests;

internal static class Audio
{
    /// <summary>A 300 Hz tone ("speech") or near-silence, 16 kHz mono.</summary>
    public static byte[] Tone(int ms, int amplitude = 4000)
    {
        var b = new byte[16 * ms * 2];
        for (var i = 0; i < b.Length / 2; i++)
            BitConverter.GetBytes((short)(amplitude * Math.Sin(2 * Math.PI * 300 * i / 16000.0))).CopyTo(b, i * 2);
        return b;
    }
    public static byte[] Quiet(int ms) => Tone(ms, 20);
}

public class SpeechSegmenterTests
{
    private static List<SpeechSegment> Run(SpeechSegmenter s, params byte[][] parts)
    {
        var got = new List<SpeechSegment>();
        foreach (var p in parts)
            for (var off = 0; off < p.Length; off += 3200) { var n = Math.Min(3200, p.Length - off); got.AddRange(s.Push(p[off..(off + n)], n)); }
        return got;
    }

    [Fact]
    public void Silence_ProducesNothing()
    {
        var s = new SpeechSegmenter();
        Assert.Empty(Run(s, Audio.Quiet(10000)));
        Assert.Null(s.Flush());
    }

    [Fact]
    public void Speech_ThenAPause_IsOnePhrase_WithALittleAudioFromBeforeIt()
    {
        var got = Run(new SpeechSegmenter(), Audio.Quiet(1000), Audio.Tone(1500), Audio.Quiet(1500));
        var seg = Assert.Single(got);
        Assert.InRange(seg.SpeechMs, 1400, 1600);
        Assert.InRange(seg.Seconds, 1.9, 2.6);                  // 1.5 s speech + pre-roll + the closing pause
    }

    [Fact]
    public void TwoPhrases_SeparatedByAPause_AreTwoSegments()
    {
        var got = Run(new SpeechSegmenter(), Audio.Quiet(500), Audio.Tone(800), Audio.Quiet(900), Audio.Tone(800), Audio.Quiet(900));
        Assert.Equal(2, got.Count);
    }

    [Fact]
    public void AShortGapInsideASentence_DoesNotSplitIt() =>
        Assert.Single(Run(new SpeechSegmenter(), Audio.Quiet(500), Audio.Tone(700), Audio.Quiet(300), Audio.Tone(700), Audio.Quiet(900)));

    [Fact]
    public void AClick_IsIgnored() => Assert.Empty(Run(new SpeechSegmenter(), Audio.Quiet(500), Audio.Tone(90), Audio.Quiet(1500)));

    [Fact]
    public void NonStopSound_IsCutAtTheMaximumLength()
    {
        var got = Run(new SpeechSegmenter(new SegmenterOptions(MaxMs: 3000)), Audio.Quiet(300), Audio.Tone(10000));
        Assert.True(got.Count >= 3);
        Assert.All(got, g => Assert.True(g.Seconds <= 3.05));
    }

    [Fact]
    public void Flush_ReturnsThePhraseInProgress()
    {
        var s = new SpeechSegmenter();
        Assert.Empty(Run(s, Audio.Quiet(500), Audio.Tone(1000)));
        Assert.NotNull(s.Flush());
        Assert.Null(s.Flush());
    }

    [Fact]
    public void SteadyRoomNoise_StopsCountingAsSpeech()
    {
        var s = new SpeechSegmenter(new SegmenterOptions(MaxMs: 3000));
        Run(s, Audio.Quiet(500), Audio.Tone(30000, 600));        // a fan switches on and stays on
        var later = Run(s, Audio.Tone(12000, 600));
        Assert.Empty(later);
    }

    [Fact]
    public void OddChunkSizes_AreHandled()
    {
        var s = new SpeechSegmenter();
        var audio = Audio.Quiet(500).Concat(Audio.Tone(900)).Concat(Audio.Quiet(900)).ToArray();
        var got = new List<SpeechSegment>();
        for (var off = 0; off < audio.Length; off += 777) { var n = Math.Min(777, audio.Length - off); got.AddRange(s.Push(audio[off..(off + n)], n)); }
        Assert.Single(got);
    }
}

public class WhisperTextTests
{
    [Theory]
    [InlineData("[BLANK_AUDIO]", 2000, "")]
    [InlineData("(applause)", 2000, "")]
    [InlineData("♪♪", 2000, "")]
    [InlineData("Thanks for watching!", 3000, "")]
    [InlineData("Thank you.", 400, "")]                              // a blip of noise
    [InlineData("Thank you.", 1500, "Thank you.")]                    // actually said
    [InlineData(" Turn with me to Romans 8:28. ", 2500, "Turn with me to Romans 8:28.")]
    [InlineData("Amen (music) and amen", 2000, "Amen and amen")]
    [InlineData(null, 1000, "")]
    public void Cleans(string? raw, int speechMs, string expected) => Assert.Equal(expected, WhisperText.Clean(raw, speechMs));

    [Fact]
    public void StuckRepetition_IsCollapsed()
    {
        var t = WhisperText.Clean("holy holy holy holy holy holy holy holy holy is the Lord", 5000);
        Assert.Equal("holy holy is the Lord", t);
        Assert.Equal("holy, holy, holy is the Lord", WhisperText.Clean("holy, holy, holy is the Lord", 5000));   // real singing stays
    }

    [Fact]
    public void PicksTheDedicatedGraphicsCard()
    {
        var log = new[]
        {
            "ggml_vulkan: Found 2 Vulkan devices:",
            "ggml_vulkan: 0 = AMD Radeon(TM) Graphics (AMD proprietary driver) | uma: 1 | fp16: 1 | warp size: 64",
            "ggml_vulkan: 1 = NVIDIA GeForce GTX 1650 (NVIDIA) | uma: 0 | fp16: 1 | warp size: 32",
        };
        Assert.Equal(1, VulkanDevices.PreferredIndex(log));
        Assert.Equal(0, VulkanDevices.PreferredIndex(log.Take(2)));
        Assert.Equal(0, VulkanDevices.PreferredIndex(Array.Empty<string>()));
    }
}

public class AccurateCaptionEngineTests
{
    private sealed class Fast : ISpeechEngine, IFreeTextSource
    {
        public string Name => "fast";
        public bool Starts = true, Stopped, DisposedFlag;
        public int Chunks;
        public event Action<string, bool>? Transcript;
        public event Action<string>? Error { add { } remove { } }
        public event Action<string>? FreeText;
        public event Action<string, bool>? FreeCaption;
        public Task<bool> StartAsync(CancellationToken ct = default) => Task.FromResult(Starts);
        public void PushAudio(byte[] pcm, int count) => Chunks++;
        public Task StopAsync() { Stopped = true; return Task.CompletedTask; }
        public void Dispose() => DisposedFlag = true;
        public void Grammar(string t, bool f) => Transcript?.Invoke(t, f);
        public void Caption(string t, bool f) => FreeCaption?.Invoke(t, f);
        public void Free(string t) => FreeText?.Invoke(t);
    }

    private sealed class Slow : IPhraseTranscriber
    {
        public Func<string> Answer = () => "turn with me to romans 8:28";
        public TimeSpan Delay = TimeSpan.Zero;
        public int Calls;
        public bool Busy, DisposedWhileBusy, Disposed;
        public async Task<string> TranscribeAsync(byte[] pcm, CancellationToken ct)
        {
            Calls++; Busy = true;
            try { if (Delay > TimeSpan.Zero) await Task.Delay(Delay, ct); return Answer(); }
            finally { Busy = false; }
        }
        public ValueTask DisposeAsync() { Disposed = true; DisposedWhileBusy = Busy; return ValueTask.CompletedTask; }
    }

    private static AccurateCaptionEngine Make(Fast f, Slow s, TimeSpan? slowLimit = null) =>
        new(f, _ => Task.FromResult<IPhraseTranscriber>(s), slowLimit: slowLimit);

    private static void SayPhrase(ISpeechEngine e)
    {
        var audio = Audio.Quiet(400).Concat(Audio.Tone(900)).Concat(Audio.Quiet(900)).ToArray();
        for (var off = 0; off < audio.Length; off += 3200) { var n = Math.Min(3200, audio.Length - off); e.PushAudio(audio[off..(off + n)], n); }
    }

    private static void WaitFor(Func<bool> done) { for (var i = 0; i < 100 && !done(); i++) Thread.Sleep(30); }

    [Fact]
    public async Task AccurateText_ReplacesTheCaption_AndFastTextBecomesPreviewOnly()
    {
        var fast = new Fast(); var slow = new Slow();
        var e = Make(fast, slow);
        var captions = new List<(string, bool)>(); var accurate = new List<string>(); var free = new List<string>(); var grammar = new List<string>();
        e.FreeCaption += (t, f) => { lock (captions) captions.Add((t, f)); };
        e.AccurateText += accurate.Add;
        e.FreeText += free.Add;
        e.Transcript += (t, _) => grammar.Add(t);
        Assert.True(await e.StartAsync());
        Assert.Equal("fast + Whisper", e.Name);

        fast.Grammar("romans 8 28", false);                    // references still come from the fast engine at once
        fast.Caption("turn with me to romance", true);         // its final caption is only a preview now
        fast.Free("turn with me to romance");                  // and does not feed quote detection
        SayPhrase(e);
        WaitFor(() => accurate.Count > 0);

        Assert.Equal("romans 8 28", Assert.Single(grammar));
        Assert.Contains(("turn with me to romance", false), captions);
        Assert.Contains(("turn with me to romans 8:28", true), captions);
        Assert.Equal("turn with me to romans 8:28", Assert.Single(accurate));
        Assert.Empty(free);
        Assert.True(fast.Chunks > 0);

        await e.StopAsync(); e.Dispose();
        Assert.True(fast.Stopped && fast.DisposedFlag && slow.Disposed);
    }

    [Fact]
    public async Task IfWhisperCannotLoad_TheFastEngineCarriesOn_AndSaysWhy()
    {
        var fast = new Fast();
        var e = new AccurateCaptionEngine(fast, _ => throw new InvalidOperationException("no graphics card"));
        var errors = new List<string>(); var free = new List<string>(); var captions = new List<(string, bool)>();
        e.Error += errors.Add; e.FreeText += free.Add; e.FreeCaption += (t, f) => captions.Add((t, f));
        Assert.True(await e.StartAsync());
        Assert.Equal("fast", e.Name);
        Assert.Contains("no graphics card", Assert.Single(errors));
        fast.Caption("hello", true); fast.Free("hello");
        Assert.Equal(("hello", true), Assert.Single(captions));      // behaves exactly like the fast engine alone
        Assert.Equal("hello", Assert.Single(free));
        await e.StopAsync(); e.Dispose();
    }

    [Fact]
    public async Task TooSlowAComputer_FallsBack()
    {
        var fast = new Fast(); var slow = new Slow { Delay = TimeSpan.FromMilliseconds(3200) };
        var e = Make(fast, slow, slowLimit: TimeSpan.FromMilliseconds(100));      // limit = max(0.1 s, 1.5 × ~1.8 s audio)
        var errors = new List<string>();
        e.Error += errors.Add;
        await e.StartAsync();
        for (var i = 0; i < 3; i++) { SayPhrase(e); WaitFor(() => slow.Calls > i && !slow.Busy); await Task.Delay(100); }
        for (var i = 0; i < 100 && e.Accurate; i++) await Task.Delay(50);
        Assert.False(e.Accurate);
        Assert.Contains("too slow", errors.Last());
        await e.StopAsync(); e.Dispose();
    }

    [Fact]
    public async Task StoppingMidPhrase_NeverFreesTheTranscriberWhileItIsWorking()
    {
        var fast = new Fast(); var slow = new Slow { Delay = TimeSpan.FromSeconds(5) };
        var e = Make(fast, slow);
        await e.StartAsync();
        SayPhrase(e);
        WaitFor(() => slow.Busy);
        await e.StopAsync();
        e.Dispose();
        WaitFor(() => slow.Disposed);
        Assert.True(slow.Disposed);
        Assert.False(slow.DisposedWhileBusy);
    }

    [Fact]
    public async Task Coordinator_UsesTheAccurateText_ForVerses_WithoutShowingTheSameOneTwice()
    {
        var settings = new SettingsService(Path.Combine(Path.GetTempPath(), $"hsm-test-{Guid.NewGuid():N}.json"));
        settings.Current.SemanticDetection.DebounceMs = 80;
        settings.Current.SemanticDetection.MinWordsBeforeCheck = 5;
        var phrases = new LocalPhraseIndex();
        phrases.Load(new[] { new PhraseEntry("for god so loved the world", "John 3:16") });
        var coordinator = new VoiceCoordinator(settings, new SemanticDetectionService(phrases));
        var found = new List<DetectedVerse>();
        coordinator.VerseDetected += d => { lock (found) found.Add(d); };

        var fast = new Fast(); var slow = new Slow();
        await coordinator.StartAsync(new ISpeechEngine[] { Make(fast, slow) });

        fast.Grammar("romans 8 28", true);                               // fast engine: shown at once
        for (var off = 0; off < 1; off++)
        {
            var audio = Audio.Quiet(400).Concat(Audio.Tone(900)).Concat(Audio.Quiet(900)).ToArray();
            for (var o = 0; o < audio.Length; o += 3200) { var n = Math.Min(3200, audio.Length - o); coordinator.PushAudio(audio[o..(o + n)], n); }
        }
        WaitFor(() => slow.Calls == 1 && !slow.Busy);
        await Task.Delay(200);
        Assert.Equal(new BibleRef("romans", 8, 28), Assert.Single(found).Ref);     // the accurate reading added nothing new

        // the accurate engine hears a verse the fast one missed
        slow.Answer = () => "our text is 1 Thessalonians 5:18";
        var more = Audio.Quiet(400).Concat(Audio.Tone(900)).Concat(Audio.Quiet(900)).ToArray();
        for (var o = 0; o < more.Length; o += 3200) { var n = Math.Min(3200, more.Length - o); coordinator.PushAudio(more[o..(o + n)], n); }
        WaitFor(() => found.Count == 2);
        Assert.Equal(new BibleRef("1thessalonians", 5, 18), found[1].Ref);

        // and a quotation with no reference goes to quote detection
        slow.Answer = () => "and so for God so loved the world that he gave his Son";
        for (var o = 0; o < more.Length; o += 3200) { var n = Math.Min(3200, more.Length - o); coordinator.PushAudio(more[o..(o + n)], n); }
        WaitFor(() => found.Count == 3);
        Assert.Equal("John 3:16", found[2].Reference);
        await coordinator.StopAsync();
    }
}
