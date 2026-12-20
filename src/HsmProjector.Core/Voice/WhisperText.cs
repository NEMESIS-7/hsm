using System.Text.RegularExpressions;
using HsmProjector.Core.Search;

namespace HsmProjector.Core.Voice;

/// <summary>
/// Cleans Whisper output. On music, noise or near-silence Whisper writes notes about the sound ("[BLANK_AUDIO]",
/// "(applause)") or stock phrases it learned from video subtitles ("Thanks for watching"). Those must not reach the screen
/// or the verse detector.
/// </summary>
public static class WhisperText
{
    // Never said in a service, whatever the length: subtitle boilerplate.
    private static readonly string[] Boilerplate =
    {
        "thanks for watching", "thank you for watching", "please subscribe", "subtitles by the amara org community",
        "like and subscribe", "see you in the next video",
    };

    // Real words, but also what Whisper writes for a blip of noise: dropped only when there was hardly any voice.
    private static readonly string[] ShortFillers = { "thank you", "you", "bye", "so", "okay", "thanks" };

    public static string Clean(string? text, int speechMs)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var t = Regex.Replace(text, @"\[[^\]]*\]|\([^)]*\)|\*[^*]*\*|[♪♫]+", " ");
        t = Regex.Replace(t, @"\s+", " ").Trim();
        if (t.Length == 0) return "";

        var norm = FuzzyMatcher.Normalize(t);
        if (norm.Length == 0) return "";
        if (Boilerplate.Contains(norm)) return "";
        if (speechMs < 700 && ShortFillers.Contains(norm)) return "";

        // A stuck decoder repeats one word over and over: keep two of them.
        return Regex.Replace(t, @"\b(\w+)(?:[\s,.!?]+\1\b){5,}", "$1 $1", RegexOptions.IgnoreCase);
    }
}

/// <summary>Chooses the graphics card from the Vulkan device list Whisper prints when it loads.</summary>
public static class VulkanDevices
{
    private static readonly Regex Line = new(@"ggml_vulkan:\s*(\d+)\s*=\s*(.*?)\s*\|\s*uma:\s*(\d)", RegexOptions.CultureInvariant);

    /// <summary>The first dedicated card (not sharing the computer's memory), else device 0.</summary>
    public static int PreferredIndex(IEnumerable<string> logLines)
    {
        foreach (var l in logLines)
        {
            var m = Line.Match(l);
            if (m.Success && m.Groups[3].Value == "0") return int.Parse(m.Groups[1].Value);
        }
        return 0;
    }
}
