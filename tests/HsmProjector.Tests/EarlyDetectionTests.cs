using HsmProjector.Core.Bible;
using HsmProjector.Core.Services;
using HsmProjector.Core.Voice;
using Xunit;

namespace HsmProjector.Tests;

public class PartialReferenceDetectorTests
{
    [Fact]
    public void FiresOnlyAfterTheReferenceStaysTheSame()
    {
        var d = new PartialReferenceDetector(500);
        Assert.Null(d.Update("turn to john", 0));
        Assert.Null(d.Update("turn to john 3 16", 100));      // first seen
        Assert.Null(d.Update("turn to john 3 16", 400));      // only 300 ms stable
        var r = d.Update("turn to john three sixteen", 650);  // 550 ms stable
        Assert.Equal(new BibleRef("john", 3, 16), r);
    }

    [Fact]
    public void ChangingNumber_RestartsTheClock_SoAMidNumberPauseIsNotShown()
    {
        var d = new PartialReferenceDetector(500);
        Assert.Null(d.Update("john 3 1", 0));                 // "...three one" — about to say "sixteen"
        Assert.Null(d.Update("john 3 1", 300));
        Assert.Null(d.Update("john 3 16", 400));              // the number grew: clock restarts
        Assert.Null(d.Update("john 3 16", 800));
        Assert.Equal(16, d.Update("john 3 16", 950)?.Verse);
    }

    [Fact]
    public void FiresOnlyOncePerReference_UntilReset()
    {
        var d = new PartialReferenceDetector(100);
        d.Update("romans 8 28", 0);
        Assert.NotNull(d.Update("romans 8 28", 150));
        Assert.Null(d.Update("romans 8 28", 400));
        d.Reset();
        d.Update("romans 8 28", 1000);
        Assert.NotNull(d.Update("romans 8 28", 1150));
    }

    [Fact]
    public void NoReference_NeverFires()
    {
        var d = new PartialReferenceDetector(0);
        for (var t = 0; t < 2000; t += 100) Assert.Null(d.Update("good morning church we are glad you are here", t));
    }

    [Fact]
    public void RangeGrowing_ReplacesTheEarlierSingleVerse()
    {
        var d = new PartialReferenceDetector(300);
        d.Update("romans 8 28", 0);
        Assert.Equal(new BibleRef("romans", 8, 28), d.Update("romans 8 28", 350));
        d.Update("romans 8 28 to 30", 400);
        Assert.Equal(new BibleRef("romans", 8, 28, 30), d.Update("romans 8 28 to 30", 750));
    }
}

public class EarlyDetectionCoordinatorTests
{
    private sealed class FakeEngine : ISpeechEngine
    {
        public string Name => "fake";
        public event Action<string, bool>? Transcript;
        public event Action<string>? Error { add { } remove { } }
        public Task<bool> StartAsync(CancellationToken ct = default) => Task.FromResult(true);
        public void PushAudio(byte[] pcm16kMono, int count) { }
        public Task StopAsync() => Task.CompletedTask;
        public void Dispose() { }
        public void Say(string text, bool final) => Transcript?.Invoke(text, final);
    }

    private static (VoiceCoordinator V, FakeEngine E, List<DetectedVerse> Got) Make()
    {
        var settings = new SettingsService(Path.Combine(Path.GetTempPath(), $"hsm-test-{Guid.NewGuid():N}.json"));
        var v = new VoiceCoordinator(settings, new SemanticDetectionService(new LocalPhraseIndex()));
        var e = new FakeEngine();
        var got = new List<DetectedVerse>();
        v.VerseDetected += got.Add;
        v.StartAsync(new ISpeechEngine[] { e }).GetAwaiter().GetResult();
        return (v, e, got);
    }

    [Fact]
    public void EarlyDetection_ThenFinal_ShowsTheVerseOnce()
    {
        var (v, e, got) = Make();
        e.Say("romans eight", false);
        e.Say("romans eight twenty eight", false);
        Thread.Sleep(EarlyWait);
        e.Say("romans eight twenty eight", false);          // still unchanged → early detection fires
        Assert.Single(got);
        Assert.Equal(new BibleRef("romans", 8, 28), got[0].Ref);

        e.Say("romans eight twenty eight", true);           // the engine's final result: same verse → no duplicate
        Assert.Single(got);
        v.Dispose();
    }

    [Fact]
    public void FinalWithADifferentNumber_ReplacesTheEarlyGuess()
    {
        var (v, e, got) = Make();
        e.Say("romans eight twenty eight", false);
        Thread.Sleep(EarlyWait);
        e.Say("romans eight twenty eight", false);
        e.Say("romans eight twenty eight to thirty", true);
        Assert.Equal(2, got.Count);
        Assert.Equal(30, got[1].Ref!.EndVerse);
        v.Dispose();
    }

    [Fact]
    public void FinalOnly_StillWorks()
    {
        var (v, e, got) = Make();
        e.Say("john three sixteen", true);
        Assert.Equal(new BibleRef("john", 3, 16), Assert.Single(got).Ref);
        v.Dispose();
    }

    private static int EarlyWait => VoiceCoordinator.EarlyStableMs + 120;
}

public class FreeTextParaphraseTests
{
    private sealed class DualEngine : ISpeechEngine, IFreeTextSource
    {
        public string Name => "dual";
        public event Action<string, bool>? Transcript;
        public event Action<string>? FreeText;
        public event Action<string, bool>? FreeCaption;
        public event Action<string>? Error { add { } remove { } }
        public Task<bool> StartAsync(CancellationToken ct = default) => Task.FromResult(true);
        public void PushAudio(byte[] pcm16kMono, int count) { }
        public Task StopAsync() => Task.CompletedTask;
        public void Dispose() { }
        // The real engine raises the grammar transcript first (only if it heard something), then the free-vocabulary one.
        public void Say(string live, bool final) => FreeCaption?.Invoke(live, final);

        public void Utterance(string grammar, string free)
        {
            if (grammar.Length > 0) Transcript?.Invoke(grammar, true);
            FreeText?.Invoke(free);
        }
    }

    private static (VoiceCoordinator V, DualEngine E, List<DetectedVerse> Got) Make()
    {
        var settings = new SettingsService(Path.Combine(Path.GetTempPath(), $"hsm-test-{Guid.NewGuid():N}.json"));
        settings.Current.SemanticDetection.DebounceMs = 80;
        settings.Current.SemanticDetection.MinWordsBeforeCheck = 5;
        var phrases = new LocalPhraseIndex();
        phrases.Load(new[] { new PhraseEntry("for god so loved the world", "John 3:16") });
        var v = new VoiceCoordinator(settings, new SemanticDetectionService(phrases));
        var e = new DualEngine();
        var got = new List<DetectedVerse>();
        v.VerseDetected += got.Add;
        v.StartAsync(new ISpeechEngine[] { e }).GetAwaiter().GetResult();
        return (v, e, got);
    }

    private static void WaitFor(Func<bool> done)
    {
        for (var i = 0; i < 60 && !done(); i++) Thread.Sleep(50);
    }

    [Fact]
    public void QuoteInOrdinarySpeech_IsDetected_EvenWhenTheGrammarHeardNothing()
    {
        var (v, e, got) = Make();
        e.Utterance("", "and so we remember that for god so loved the world that he gave his only begotten son");
        WaitFor(() => got.Count > 0);
        var d = Assert.Single(got);
        Assert.Equal("John 3:16", d.Reference);
        Assert.Equal(Methods.SemanticLocal, d.Method);
        v.Dispose();
    }

    [Fact]
    public void ExplicitReference_SuppressesTheParaphrasePath()
    {
        var (v, e, got) = Make();
        e.Utterance("romans 8 28", "turn to romans chapter eight verse twenty eight for god so loved the world");
        Thread.Sleep(400);
        var d = Assert.Single(got);
        Assert.Equal(Methods.Explicit, d.Method);
        v.Dispose();
    }

    [Fact]
    public void OrdinaryTalk_IsNotDetected()
    {
        var (v, e, got) = Make();
        e.Utterance("", "please remember to park in the lower lot after service so the buses can get through");
        Thread.Sleep(500);
        Assert.Empty(got);
        v.Dispose();
    }
}


public class LiveCaptionTests
{
    private sealed class CaptionEngine : ISpeechEngine, IFreeTextSource
    {
        public string Name => "caption";
        public event Action<string, bool>? Transcript;
        public event Action<string>? FreeText { add { } remove { } }
        public event Action<string, bool>? FreeCaption;
        public event Action<string>? Error { add { } remove { } }
        public Task<bool> StartAsync(CancellationToken ct = default) => Task.FromResult(true);
        public void PushAudio(byte[] pcm16kMono, int count) { }
        public Task StopAsync() => Task.CompletedTask;
        public void Dispose() { }
        public void Grammar(string t, bool f) => Transcript?.Invoke(t, f);
        public void Free(string t, bool f) => FreeCaption?.Invoke(t, f);
    }

    private sealed class PlainEngine : ISpeechEngine
    {
        public string Name => "plain";
        public event Action<string, bool>? Transcript;
        public event Action<string>? Error { add { } remove { } }
        public Task<bool> StartAsync(CancellationToken ct = default) => Task.FromResult(true);
        public void PushAudio(byte[] pcm16kMono, int count) { }
        public Task StopAsync() => Task.CompletedTask;
        public void Dispose() { }
        public void Say(string t, bool f) => Transcript?.Invoke(t, f);
    }

    private static VoiceCoordinator Coordinator() =>
        new(new SettingsService(Path.Combine(Path.GetTempPath(), $"hsm-test-{Guid.NewGuid():N}.json")), new SemanticDetectionService(new LocalPhraseIndex()));

    [Fact]
    public void Caption_ShowsWhatWasSaid_NotTheBibleOnlyTranscript()
    {
        var v = Coordinator();
        var e = new CaptionEngine();
        var caption = new List<(string, bool)>();
        v.CaptionReceived += (t, f) => caption.Add((t, f));
        v.StartAsync(new ISpeechEngine[] { e }).GetAwaiter().GetResult();

        e.Grammar("romans ezra esther", false);                         // the Bible-only recogniser's garbled guess
        e.Free("good morning church", false);
        e.Free("good morning church we are glad you are here", true);

        Assert.Equal(new[] { ("good morning church", false), ("good morning church we are glad you are here", true) }, caption);
        v.Dispose();
    }

    [Fact]
    public void Caption_StillWorks_ForEnginesWithoutAFreeTranscript()
    {
        var v = Coordinator();
        var e = new PlainEngine();
        var caption = new List<(string, bool)>();
        v.CaptionReceived += (t, f) => caption.Add((t, f));
        v.StartAsync(new ISpeechEngine[] { e }).GetAwaiter().GetResult();
        e.Say("welcome to church", false);
        Assert.Equal(("welcome to church", false), Assert.Single(caption));
        v.Dispose();
    }

    [Fact]
    public void UnknownMarkers_AreStrippedFromTheCaption()
    {
        var v = Coordinator();
        var e = new CaptionEngine();
        var caption = new List<string>();
        v.CaptionReceived += (t, _) => caption.Add(t);
        v.StartAsync(new ISpeechEngine[] { e }).GetAwaiter().GetResult();
        e.Free("hello [unk] world", false);
        Assert.Equal("hello world", Assert.Single(caption));
        v.Dispose();
    }
}
