using System.Text.RegularExpressions;
using HsmProjector.Core.Services;

namespace HsmProjector.Core.Projection;

// ─── Themes (port of themeEngine.js) ───────────────────────────────────────────

public sealed record Theme(
    string Name,
    string Bg, string Text, string Accent,
    string Meta, string Dim,
    string FontFamily, string LyricFamily,
    bool Italic,
    double RefLetterSpacingEm, double LabelSize);

public static class Themes
{
    // Meta/Dim are #AARRGGBB so WPF can parse them directly.
    public static readonly Theme HsmDark = new("hsm-dark", "#0A0A0A", "#F0EDE8", "#F0A500",
        "#47F0EDE8", "#8CF0EDE8", "EB Garamond, Georgia, Times New Roman", "EB Garamond, Georgia, Times New Roman",
        Italic: true, RefLetterSpacingEm: 0.24, LabelSize: 12);

    public static readonly Theme HsmLight = new("hsm-light", "#FAF8F4", "#1C1917", "#B07A00",
        "#591C1917", "#8C1C1917", "EB Garamond, Georgia, Times New Roman", "EB Garamond, Georgia, Times New Roman",
        Italic: true, RefLetterSpacingEm: 0.24, LabelSize: 12);

    public static readonly Theme Minimal = new("minimal", "#111111", "#F5F5F5", "#F5F5F5",
        "#4DF5F5F5", "#8CF5F5F5", "Inter, Segoe UI", "Inter, Segoe UI",
        Italic: false, RefLetterSpacingEm: 0.14, LabelSize: 11);

    public static readonly IReadOnlyList<Theme> All = new[] { HsmDark, HsmLight, Minimal };

    public static Theme Get(string? name) =>
        All.FirstOrDefault(t => t.Name == name) ?? HsmDark;
}

// ─── Long verse paging (port of splitVerse) ────────────────────────────────────

public static class VerseSplitter
{
    public const int MaxWords = 55;      // verses above this are split into pages
    private const double SplitMin = 0.45; // natural break must be ≥ 45% through a chunk

    public static IReadOnlyList<string> Split(string? text)
    {
        if (string.IsNullOrEmpty(text)) return new[] { "" };
        var words = Regex.Split(text.Trim(), @"\s+");
        if (words.Length <= MaxWords) return new[] { text.Trim() };

        var chunks = new List<string>();
        var start = 0;
        while (start < words.Length)
        {
            var end = Math.Min(start + MaxWords, words.Length);
            if (end < words.Length)
            {
                var slice = string.Join(" ", words[start..end]);
                var minPos = (int)Math.Floor(slice.Length * SplitMin);
                foreach (var punc in new[] { '.', ';', ',' })
                {
                    var pos = slice.LastIndexOf(punc);
                    if (pos >= minPos)
                    {
                        var breakWords = Regex.Split(slice[..(pos + 1)], @"\s+").Length;
                        end = start + breakWords;
                        break;
                    }
                }
            }
            chunks.Add(string.Join(" ", words[start..end]));
            start = end;
        }
        return chunks;
    }
}

// ─── Slides & controller (replaces the project:* IPC channels) ─────────────────

public abstract record ProjectionSlide;
public sealed record StandbySlide : ProjectionSlide;
public sealed record BlankSlide : ProjectionSlide;
public sealed record LogoSlide : ProjectionSlide;
public sealed record ScriptureSlide(string Reference, string Text, string Translation, string Method) : ProjectionSlide;
public sealed record LyricSlide(string Title, string Artist, string Section, string Text, int Index, int Total) : ProjectionSlide;
public sealed record AnnouncementSlide(string Title, string Body) : ProjectionSlide;
/// <summary>A picture or video filling the screen on its own (with sound, for a video).</summary>
public sealed record MediaSlide(string MediaId, string Name, bool IsVideo) : ProjectionSlide;

/// <summary>
/// Single source of truth for what the projector shows. The control panel calls Show*,
/// the display window subscribes to <see cref="SlideChanged"/>. Replaces ipcMain forwarding.
/// Also records projected content to history.
/// </summary>
public sealed class ProjectionController
{
    private readonly HistoryService _history;
    private IReadOnlyList<string> _pages = Array.Empty<string>();

    public ProjectionController(HistoryService history) => _history = history;

    public ProjectionSlide Current { get; private set; } = new StandbySlide();

    /// <summary>Page index within a long scripture (0-based).</summary>
    public int Page { get; private set; }

    public int PageCount => Math.Max(_pages.Count, 1);

    /// <summary>Text of the page currently on screen (scripture only).</summary>
    public string? CurrentPageText => Current is ScriptureSlide && _pages.Count > 0 ? _pages[Page] : null;

    /// <summary>Raised on any change to what is on screen (slide, page).</summary>
    public event Action<ProjectionController>? SlideChanged;

    /// <summary>Background chosen for the item on screen ("" = use the default for its type).</summary>
    public string ItemBackground { get; private set; } = "";

    public void ShowScripture(string reference, string text, string translation = "kjv", string method = Methods.Manual, int page = 0,
        string background = "")
    {
        ItemBackground = background;
        _pages = VerseSplitter.Split(text);
        Page = Math.Clamp(page, 0, _pages.Count - 1);
        Current = new ScriptureSlide(reference, text, translation, method);
        if (Page == 0) _history.Add(HistoryType.Scripture, reference, text, method);   // later pages are the same reading
        SlideChanged?.Invoke(this);
    }

    public void ShowLyric(string title, string artist, string section, string text, int index, int total, string background = "")
    {
        ItemBackground = background;
        _pages = Array.Empty<string>();
        Page = 0;
        Current = new LyricSlide(title, artist, section, text, index, total);
        if (!string.IsNullOrEmpty(title)) _history.Add(HistoryType.Lyric, title, text);
        SlideChanged?.Invoke(this);
    }

    public void ShowAnnouncement(string title, string body, string background = "")
    {
        ItemBackground = background;
        _pages = Array.Empty<string>();
        Page = 0;
        Current = new AnnouncementSlide(title, body);
        if (!string.IsNullOrEmpty(title)) _history.Add(HistoryType.Announcement, title, body);
        SlideChanged?.Invoke(this);
    }

    public void ShowMedia(string mediaId, string name, bool isVideo)
    {
        ItemBackground = "";
        _pages = Array.Empty<string>();
        Page = 0;
        Current = new MediaSlide(mediaId, name, isVideo);
        SlideChanged?.Invoke(this);
    }

    // What to restore when blank/logo is toggled off again.
    private ProjectionSlide? _resume;
    private IReadOnlyList<string> _resumePages = Array.Empty<string>();
    private int _resumePage;

    private void EnterOverlay(ProjectionSlide overlay)
    {
        if (Current is not (BlankSlide or LogoSlide))
        {
            _resume = Current;
            _resumePages = _pages;
            _resumePage = Page;
        }
        _pages = Array.Empty<string>();
        Page = 0;
        Current = overlay;
        SlideChanged?.Invoke(this);
    }

    private void RestoreFromOverlay()
    {
        if (_resume is null) { Clear(); return; }
        Current = _resume;
        _pages = _resumePages;
        Page = _resumePage;
        _resume = null;
        SlideChanged?.Invoke(this);
    }

    /// <summary>Show a black screen (or the logo screen) over whatever was live.</summary>
    public void Blank(bool showLogo = false) =>
        EnterOverlay(showLogo ? new LogoSlide() : new BlankSlide());

    /// <summary>B key: blank ⇄ previous slide. Pressing it while the logo is up switches to blank.</summary>
    public void ToggleBlank()
    {
        if (Current is BlankSlide) RestoreFromOverlay();
        else EnterOverlay(new BlankSlide());
    }

    /// <summary>L key: logo ⇄ previous slide. Pressing it while blank switches to the logo.</summary>
    public void ToggleLogo()
    {
        if (Current is LogoSlide) RestoreFromOverlay();
        else EnterOverlay(new LogoSlide());
    }

    public bool IsLogo => Current is LogoSlide;

    public void Clear()
    {
        _resume = null;
        ItemBackground = "";
        _pages = Array.Empty<string>();
        Page = 0;
        Current = new StandbySlide();
        SlideChanged?.Invoke(this);
    }

    /// <summary>Advance one page of a long verse. Returns false at the last page.</summary>
    public bool NextPage()
    {
        if (Page >= _pages.Count - 1) return false;
        Page++;
        SlideChanged?.Invoke(this);
        return true;
    }

    public bool PrevPage()
    {
        if (Page <= 0) return false;
        Page--;
        SlideChanged?.Invoke(this);
        return true;
    }

    /// <summary>True while the projector is blank (B toggles between blank and the previous slide).</summary>
    public bool IsBlank => Current is BlankSlide;
}
