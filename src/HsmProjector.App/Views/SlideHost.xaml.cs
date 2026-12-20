using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using HsmProjector.Core.Projection;
using HsmProjector.Core.Services;

namespace HsmProjector.App.Views;

/// <summary>
/// Renders projection slides on a 1920×1080 canvas scaled to fit. Used for the real
/// projector output and for the small live preview in the control panel.
/// </summary>
public partial class SlideHost : UserControl
{
    private (Theme Theme, int FontSize, string? Accent)? _theme;
    private string _background = "";
    private string _backgroundId = "";

    public SlideHost() => InitializeComponent();

    /// <summary>The small preview shows a still stand-in for videos instead of decoding them a second time.</summary>
    public bool PlaysVideo { get; set; } = true;

    /// <summary>A video file that could not be played (missing codec, damaged file).</summary>
    public event Action<string>? VideoFailed;

    private static SolidColorBrush Brush(string hex) => new((Color)ColorConverter.ConvertFromString(hex));

    /// <summary>Apply a theme. Slides pick values up through DynamicResource.</summary>
    public void ApplyTheme(Theme t, int fontSize, string? accentOverride)
    {
        _theme = (t, fontSize, accentOverride);
        Resources["ProjBg"] = Brush(t.Bg);
        Resources["ProjAccent"] = Brush(string.IsNullOrWhiteSpace(accentOverride) ? t.Accent : accentOverride);
        Resources["ProjFont"] = new FontFamily(t.FontFamily);
        Resources["LyricFont"] = new FontFamily(t.LyricFamily);
        Resources["ProjFontStyle"] = t.Italic ? FontStyles.Italic : FontStyles.Normal;
        Resources["ProjFontSize"] = (double)fontSize;
        Resources["ProjLyricSize"] = Math.Round(fontSize * 1.18);
        Resources["ProjLabelSize"] = t.LabelSize;
        ApplyTextColours();
    }

    /// <summary>Over a picture or video the words are white with a shadow, whatever the theme (a light theme's dark text
    /// would vanish into a dimmed photo).</summary>
    private void ApplyTextColours()
    {
        var onPicture = _backgroundId.Length > 0;
        var t = _theme?.Theme ?? Themes.HsmDark;
        Resources["ProjText"] = Brush(onPicture ? "#FFFFFF" : t.Text);
        Resources["ProjMeta"] = Brush(onPicture ? "#B3FFFFFF" : t.Meta);
        Presenter.Effect = onPicture
            ? new DropShadowEffect { Color = Colors.Black, BlurRadius = 18, ShadowDepth = 3, Opacity = 0.85 }
            : null;
    }

    /// <summary>
    /// Set what is behind the words. <paramref name="item"/> null (or a file that has gone) means the plain theme colour.
    /// Setting the same background again does nothing, so a video keeps playing from slide to slide.
    /// </summary>
    public void SetBackground(MediaItem? item, int dimPercent)
    {
        var key = item is null ? "" : $"{item.Id}|{item.Path}";
        Dimmer.Opacity = item is null || item.Kind == MediaKind.BuiltIn ? 0 : Math.Clamp(dimPercent, 0, 80) / 100.0;
        if (key == _background) return;
        _background = key;
        _backgroundId = item?.Id ?? "";

        BackVideo.Stop();
        BackVideo.Source = null;
        BackImage.Source = null;
        BackBrush.Visibility = BackImage.Visibility = BackVideo.Visibility = Visibility.Collapsed;

        switch (item?.Kind)
        {
            case MediaKind.BuiltIn:
                BackBrush.Background = Gradient(item.Id);
                BackBrush.Visibility = Visibility.Visible;
                break;
            case MediaKind.Image:
                if (LoadImage(item.Path, 1920) is { } picture)
                {
                    BackImage.Source = picture;
                    BackImage.Visibility = Visibility.Visible;
                }
                else _backgroundId = "";
                break;
            case MediaKind.Video when PlaysVideo:
                BackVideo.Source = new Uri(item.Path);
                BackVideo.Visibility = Visibility.Visible;
                BackVideo.Play();
                break;
            case MediaKind.Video:                                  // preview stand-in
                BackBrush.Background = Gradient("");
                BackBrush.Visibility = Visibility.Visible;
                break;
        }
        ApplyTextColours();
    }

    private void OnVideoEnded(object sender, RoutedEventArgs e)
    {
        BackVideo.Position = TimeSpan.Zero;                        // loop
        BackVideo.Play();
    }

    private void OnVideoFailed(object? sender, ExceptionRoutedEventArgs e)
    {
        var file = BackVideo.Source?.LocalPath ?? "";
        BackVideo.Visibility = Visibility.Collapsed;
        _backgroundId = "";
        ApplyTextColours();
        VideoFailed?.Invoke(System.IO.Path.GetFileName(file));
    }

    // ── Full-screen picture or video ────────────────────────────────────────────

    private string _clip = "";
    private bool _clipPlaying, _clipHidden;

    /// <summary>Show a picture, or start a video from the beginning. Calling again for the same one changes nothing,
    /// except that a video put aside by a black or logo screen carries on from where it was.</summary>
    public void ShowClip(MediaItem item)
    {
        ClipLayer.Visibility = Visibility.Visible;
        if (item.Path == _clip)
        {
            if (_clipHidden && _clipPlaying && PlaysVideo) ClipVideo.Play();
            _clipHidden = false;
            return;
        }
        ReleaseClip();
        _clip = item.Path;
        ClipLayer.Visibility = Visibility.Visible;
        if (item.Kind == MediaKind.Image)
        {
            ClipImage.Source = LoadImage(item.Path, 1920);
        }
        else if (PlaysVideo)
        {
            ClipVideo.Source = new Uri(item.Path);
            ClipVideo.Volume = 1;
            ClipVideo.Play();
            _clipPlaying = true;
        }
        else
        {
            ClipLabel.Text = "▶  " + item.Name;                     // preview stand-in: never a second soundtrack
            ClipLabel.Visibility = Visibility.Visible;
        }
    }

    /// <summary>Black or logo screen over a clip: hide and pause it, ready to carry on.</summary>
    public void SetClipAside()
    {
        if (_clip.Length == 0 || _clipHidden) return;
        ClipVideo.Pause();
        ClipLayer.Visibility = Visibility.Collapsed;
        _clipHidden = true;
    }

    /// <summary>Something else is on the screen now: stop and let go of the file.</summary>
    public void ReleaseClip()
    {
        ClipVideo.Stop();
        ClipVideo.Source = null;
        ClipImage.Source = null;
        ClipLabel.Visibility = ClipLayer.Visibility = Visibility.Collapsed;
        _clip = "";
        _clipPlaying = _clipHidden = false;
    }

    public bool HasVideo => ClipVideo.Source is not null;
    public bool VideoPlaying => HasVideo && _clipPlaying && !_clipHidden;
    public TimeSpan VideoPosition => ClipVideo.Position;
    public TimeSpan? VideoLength => ClipVideo.NaturalDuration.HasTimeSpan ? ClipVideo.NaturalDuration.TimeSpan : null;

    public void ToggleVideo()
    {
        if (!HasVideo) return;
        if (_clipPlaying) { ClipVideo.Pause(); _clipPlaying = false; return; }
        if (VideoLength is { } length && ClipVideo.Position >= length) ClipVideo.Position = TimeSpan.Zero;   // play again
        ClipVideo.Play();
        _clipPlaying = true;
    }

    public void RestartVideo()
    {
        if (!HasVideo) return;
        ClipVideo.Position = TimeSpan.Zero;
        ClipVideo.Play();
        _clipPlaying = true;
    }

    private void OnClipEnded(object sender, RoutedEventArgs e) => _clipPlaying = false;   // stays on its last frame

    private void OnClipFailed(object? sender, ExceptionRoutedEventArgs e)
    {
        var file = ClipVideo.Source?.LocalPath ?? "";
        ReleaseClip();
        VideoFailed?.Invoke(System.IO.Path.GetFileName(file));
    }

    /// <summary>Load a picture decoded at about the size it is needed, without locking the file.</summary>
    public static BitmapImage? LoadImage(string path, int width)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            image.DecodePixelWidth = width;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is NotSupportedException or System.IO.IOException or UnauthorizedAccessException or ArgumentException
                                     or System.Runtime.InteropServices.COMException)
        {
            return null;                                           // damaged or not really a picture
        }
    }

    /// <summary>The built-in backgrounds, drawn rather than shipped as files.</summary>
    public static System.Windows.Media.Brush Gradient(string id)
    {
        var (a, b, c) = id switch
        {
            "builtin:dusk" => ("#1B1B3A", "#693668", "#A74482"),
            "builtin:royal" => ("#050A2A", "#14307A", "#2E6BD0"),
            "builtin:forest" => ("#04140D", "#0F4531", "#2E7D55"),
            "builtin:ember" => ("#1A0603", "#6E1D0B", "#C05A12"),
            _ => ("#202020", "#383838", "#505050"),
        };
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        brush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(a), 0));
        brush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(b), 0.6));
        brush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(c), 1));
        brush.Freeze();
        return brush;
    }

    /// <summary>Swap the slide, optionally with the 320 ms fade-in.</summary>
    public void Show(object view, bool fade)
    {
        Presenter.Content = view;
        if (!fade) { Presenter.BeginAnimation(OpacityProperty, null); Presenter.Opacity = 1; return; }

        Presenter.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(320))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
        });
    }
}
