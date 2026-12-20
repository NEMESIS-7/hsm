using System.Text.Json;
using HsmProjector.Core.Voice;
using Xunit;

namespace HsmProjector.Tests;

public class WordErrorRateTests
{
    [Fact]
    public void IdenticalText_IsPerfect_IgnoringCaseAndPunctuation()
    {
        var r = WordErrorRate.Compute("Good morning, church!", "good morning church");
        Assert.Equal(0, r.Errors);
        Assert.Equal(0.0, r.Rate);
        Assert.Equal(1.0, r.Accuracy);
    }

    [Fact]
    public void CountsSubstitutionsDeletionsInsertions()
    {
        var r = WordErrorRate.Compute("the lord is my shepherd", "the lord was my good shepherd");   // is→was, +good
        Assert.Equal(5, r.ReferenceWords);
        Assert.Equal(1, r.Substitutions);
        Assert.Equal(0, r.Deletions);
        Assert.Equal(1, r.Insertions);
        Assert.Equal(0.4, r.Rate, 3);

        var d = WordErrorRate.Compute("we are glad you are here", "we glad you here");               // deletes "are" twice
        Assert.Equal(2, d.Deletions);
    }

    [Fact]
    public void EmptyHypothesis_IsAllDeletions() =>
        Assert.Equal(1.0, WordErrorRate.Compute("one two three four", "").Rate);

    [Fact]
    public void BothEmpty_IsZero() => Assert.Equal(0.0, WordErrorRate.Compute("", "").Rate);

    [Fact]
    public void ManyInsertions_CanExceedOne() => Assert.True(WordErrorRate.Compute("hi", "hi there my good friend").Rate > 1);
}

public class SessionRecorderTests
{
    private static string Temp() => Path.Combine(Path.GetTempPath(), $"hsm-session-{Guid.NewGuid():N}");

    [Fact]
    public void SavesAPlayableWav_AndATimeStampedTranscript()
    {
        var folder = Temp();
        try
        {
            using (var rec = new SessionRecorder(folder, "Test mic", "small"))
            {
                rec.AppendAudio(new byte[32000 * 3], 32000 * 3);          // 3 s of audio
                rec.LogCaption("good morning church");
                rec.AppendAudio(new byte[32000 * 2], 32000 * 2);          // +2 s
                rec.LogVerse("Romans 8:28", "explicit", 1.0);
            }

            var wav = File.ReadAllBytes(Path.Combine(folder, "audio.wav"));
            Assert.Equal(44 + 32000 * 5, wav.Length);
            Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wav, 0, 4));
            Assert.Equal("WAVE", System.Text.Encoding.ASCII.GetString(wav, 8, 4));
            Assert.Equal(32000 * 5, BitConverter.ToInt32(wav, 40));          // data length filled in
            Assert.Equal(36 + 32000 * 5, BitConverter.ToInt32(wav, 4));
            Assert.Equal(16000, BitConverter.ToInt32(wav, 24));              // sample rate

            var text = File.ReadAllText(Path.Combine(folder, "transcript.txt"));
            Assert.Contains("[00:03] good morning church", text);
            Assert.Contains("[00:05]", text);
            Assert.Contains("Romans 8:28", text);

            var lines = File.ReadAllLines(Path.Combine(folder, "events.jsonl")).Select(l => JsonDocument.Parse(l).RootElement).ToList();
            Assert.Equal(2, lines.Count);
            Assert.Equal("caption", lines[0].GetProperty("kind").GetString());
            Assert.Equal(3.0, lines[0].GetProperty("t").GetDouble());
            Assert.Equal("verse", lines[1].GetProperty("kind").GetString());
            Assert.Equal("explicit", lines[1].GetProperty("method").GetString());
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Fact]
    public void LateWrites_AfterDispose_AreIgnored_NotCrashes()
    {
        var folder = Temp();
        try
        {
            var rec = new SessionRecorder(folder);
            rec.Dispose();
            rec.AppendAudio(new byte[100], 100);
            rec.LogCaption("too late");
            rec.Dispose();                                                  // idempotent
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task ConcurrentWriters_DoNotCorruptTheFile()
    {
        var folder = Temp();
        try
        {
            using (var rec = new SessionRecorder(folder))
            {
                await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
                {
                    for (var i = 0; i < 50; i++) { rec.AppendAudio(new byte[3200], 3200); rec.LogCaption("x"); }
                })));
            }
            Assert.Equal(44 + 8 * 50 * 3200, new FileInfo(Path.Combine(folder, "audio.wav")).Length);
            Assert.Equal(400, File.ReadAllLines(Path.Combine(folder, "events.jsonl")).Length);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }
}

public class SessionRecorderCrashSafetyTests
{
    [Fact]
    public void RecordingIsPlayable_BeforeItIsEverClosed()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"hsm-session-{Guid.NewGuid():N}");
        try
        {
            var rec = new SessionRecorder(folder);
            for (var i = 0; i < 120; i++) rec.AppendAudio(new byte[3200], 3200);      // 12 s, never disposed ("the app crashed")

            using (var f = new FileStream(Path.Combine(folder, "audio.wav"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var head = new byte[44];
                f.ReadExactly(head);
                Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(head, 0, 4));
                var declared = BitConverter.ToInt32(head, 40);
                Assert.InRange(declared, 32000 * 10, 32000 * 12);                      // at most the last 5 s unaccounted
                Assert.True(f.Length >= 44 + declared);                                 // and the audio is really on disk
            }

            rec.AppendAudio(new byte[3200], 3200);                                     // still appends at the end after checkpoints
            rec.Dispose();
            var bytes = File.ReadAllBytes(Path.Combine(folder, "audio.wav"));
            Assert.Equal(44 + 121 * 3200, bytes.Length);
            Assert.Equal(121 * 3200, BitConverter.ToInt32(bytes, 40));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }
}

public class SessionSongTrackTests
{
    private static string Temp() => Path.Combine(Path.GetTempPath(), $"hsm-session-{Guid.NewGuid():N}");

    private static byte[] Filled(int count, byte value) { var b = new byte[count]; Array.Fill(b, value); return b; }

    [Fact]
    public void HighQualityTrack_IsAValid441kHzWav_AndOnlyExistsIfUsed()
    {
        var folder = Temp();
        try
        {
            using (var rec = new SessionRecorder(folder)) rec.AppendAudio(new byte[3200], 3200);
            Assert.False(File.Exists(Path.Combine(folder, "audio_hq.wav")));

            using (var rec = new SessionRecorder(folder)) rec.AppendHighQuality(new byte[88200], 88200);      // 1 s
            var wav = File.ReadAllBytes(Path.Combine(folder, "audio_hq.wav"));
            Assert.Equal(44100, BitConverter.ToInt32(wav, 24));
            Assert.Equal(88200, BitConverter.ToInt32(wav, 40));
            Assert.Equal(44 + 88200, wav.Length);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Fact]
    public void Marks_AreSavedWithTheirTime_AndReadBack()
    {
        var folder = Temp();
        try
        {
            using (var rec = new SessionRecorder(folder))
            {
                rec.AppendAudio(new byte[32000 * 4], 32000 * 4);
                rec.LogMark("song");
                rec.AppendAudio(new byte[32000 * 6], 32000 * 6);
                rec.LogCaption("amazing grace");
                rec.LogMark("song");
            }
            File.AppendAllText(Path.Combine(folder, "events.jsonl"), "{\"t\":11,\"kind\":\"ma");       // torn line after a crash
            var marks = SessionReader.Marks(folder);
            Assert.Equal(new[] { 4.0, 10.0 }, marks.Select(m => m.Seconds));
            Assert.Contains("[00:04]   ★ MARK: song", File.ReadAllText(Path.Combine(folder, "transcript.txt")));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Fact]
    public void Clip_CutsTheRequestedSeconds_AtTheTracksOwnRate()
    {
        var folder = Temp();
        try
        {
            using (var rec = new SessionRecorder(folder))
            {
                // second 0 = 1s, second 1 = 2s, second 2 = 3s … so a clip's content shows where it was cut
                for (byte s = 1; s <= 5; s++) rec.AppendHighQuality(Filled(88200, s), 88200);
            }
            var clip = SessionReader.Clip(folder, "audio_hq.wav", 2, 2)!;
            Assert.Equal(44100, BitConverter.ToInt32(clip, 24));
            Assert.Equal(44 + 2 * 88200, clip.Length);
            Assert.Equal(3, clip[44]);                    // starts in the third second
            Assert.Equal(4, clip[^1]);                    // ends at the end of the fourth

            Assert.Equal(44 + 88200, SessionReader.Clip(folder, "audio_hq.wav", 4, 30)!.Length);    // trimmed at the end
            Assert.Null(SessionReader.Clip(folder, "audio_hq.wav", 60, 5));                          // past the end
            Assert.Null(SessionReader.Clip(folder, "nope.wav", 0, 5));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }
}
