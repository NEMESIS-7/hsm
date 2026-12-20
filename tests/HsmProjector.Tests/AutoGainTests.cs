using HsmProjector.Core.Services;
using HsmProjector.Core.Voice;
using Xunit;

namespace HsmProjector.Tests;

public class AutoGainTests
{
    private static List<byte[]> Chunks(byte[] audio)
    {
        var list = new List<byte[]>();
        for (var o = 0; o < audio.Length; o += 3200) list.Add(audio[o..Math.Min(audio.Length, o + 3200)]);
        return list;
    }

    private static byte[] Run(AutoGain g, byte[] audio) => Chunks(audio).SelectMany(c => g.Process(c, c.Length)).ToArray();

    private static int Peak(byte[] pcm, int from = 0)
    {
        var p = 0;
        for (var i = from; i + 1 < pcm.Length; i += 2) p = Math.Max(p, Math.Abs((int)BitConverter.ToInt16(pcm, i)));
        return p;
    }

    [Fact]
    public void QuietSpeech_IsBroughtUpToANormalLevel_FromTheStart()
    {
        var quiet = Audio.Tone(2000, 600);                           // about -35 dB
        var loud = Run(new AutoGain(), quiet);
        Assert.Equal(quiet.Length, loud.Length);
        Assert.InRange(Peak(loud, 3200), 9000, 13000);               // ≈ 35 % of full scale after the first 100 ms
    }

    [Fact]
    public void QuietSpeech_NowReachesTheSpeechDetector()
    {
        var audio = Audio.Quiet(600).Concat(Audio.Tone(1200, 90)).Concat(Audio.Quiet(1200)).ToArray();   // too faint as is
        var before = new SpeechSegmenter();
        Assert.Empty(Chunks(audio).SelectMany(c => before.Push(c, c.Length)));
        var after = new SpeechSegmenter();
        Assert.Single(Chunks(Run(new AutoGain(), audio)).SelectMany(c => after.Push(c, c.Length)));
    }

    [Fact]
    public void LoudSpeech_IsLeftAlone()
    {
        var loud = Audio.Tone(1000, 20000);
        Assert.Equal(loud, Run(new AutoGain(), loud));
    }

    [Fact]
    public void ASuddenShout_AfterQuietSpeech_DoesNotClip()
    {
        var g = new AutoGain();
        Run(g, Audio.Tone(3000, 400));                               // gain rises
        Assert.True(g.Gain > 10);
        var shout = Audio.Tone(500, 25000);
        var result = Run(g, shout);
        Assert.True(Peak(result) <= 32100, $"peak {Peak(result)}");
        Assert.InRange(g.Gain, 1, 1.3);
    }

    [Fact]
    public void Silence_DoesNotPumpTheGainUp()
    {
        var g = new AutoGain();
        Run(g, Audio.Tone(1000, 5000));
        var held = g.Gain;
        Run(g, new byte[32000 * 20]);                                // 20 s of nothing
        Assert.Equal(held, g.Gain, 6);
    }

    [Fact]
    public void GainIsCapped_AndResets()
    {
        var g = new AutoGain();
        Run(g, Audio.Tone(1000, 60));
        Assert.True(g.Gain <= AutoGain.MaxGain);
        g.Reset();
        Assert.Equal(1, g.Gain);
    }

    private sealed class Capture : ISpeechEngine
    {
        public string Name => "capture";
        public int LoudestSeen;
        public event Action<string, bool>? Transcript { add { } remove { } }
        public event Action<string>? Error { add { } remove { } }
        public Task<bool> StartAsync(CancellationToken ct = default) => Task.FromResult(true);
        public void PushAudio(byte[] pcm, int count) { for (var i = 0; i + 1 < count; i += 2) LoudestSeen = Math.Max(LoudestSeen, Math.Abs((int)BitConverter.ToInt16(pcm, i))); }
        public Task StopAsync() => Task.CompletedTask;
        public void Dispose() { }
    }

    [Theory]
    [InlineData(true, 9000, 13000)]
    [InlineData(false, 590, 610)]
    public async Task Coordinator_BoostsOnlyWhenSwitchedOn(bool on, int min, int max)
    {
        var settings = new SettingsService(Path.Combine(Path.GetTempPath(), $"hsm-test-{Guid.NewGuid():N}.json"));
        settings.Current.VoiceMode.AutoGain = on;
        var v = new VoiceCoordinator(settings, new SemanticDetectionService(new LocalPhraseIndex()));
        var engine = new Capture();
        await v.StartAsync(new ISpeechEngine[] { engine });
        var audio = Audio.Tone(1000, 600);
        var original = audio.ToArray();
        foreach (var c in Chunks(audio)) v.PushAudio(c, c.Length);
        Assert.InRange(engine.LoudestSeen, min, max);
        Assert.Equal(original, audio);                               // the caller's buffer (used for recording) is untouched
        await v.StopAsync();
    }
}
