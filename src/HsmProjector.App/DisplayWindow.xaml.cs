using System.ComponentModel;
using System.Windows;
using HsmProjector.App.Views;
using HsmProjector.Core.Projection;
using HsmProjector.Core.Services;
using Screen = System.Windows.Forms.Screen;

namespace HsmProjector.App;

/// <summary>Projection output. Goes full-screen on the second monitor; windowed when only one exists.</summary>
public partial class DisplayWindow : Window
{
    private readonly AppServices _s;

    /// <summary>A background video could not be played.</summary>
    public event Action<string>? VideoFailed;

    public DisplayWindow(AppServices services)
    {
        _s = services;
        InitializeComponent();
        Host.VideoFailed += file => VideoFailed?.Invoke(file);

        ApplySettings(_s.Settings.Current);
        Render(_s.Projection);

        _s.Projection.SlideChanged += p => Dispatcher.BeginInvoke(() => Render(p));
        _s.Settings.Changed += cfg => Dispatcher.BeginInvoke(() => { ApplySettings(cfg); Render(_s.Projection, fade: false); });
    }

    private void ApplySettings(AppSettings cfg)
    {
        Host.ApplyTheme(Themes.Get(cfg.Theme), cfg.FontSize, cfg.Church.PrimaryColor);
    }

    private void Render(ProjectionController p, bool fade = true)
    {
        var useFade = fade && !string.Equals(_s.Settings.Current.Transition, "cut", StringComparison.OrdinalIgnoreCase);
        Host.SetBackground(_s.CurrentBackground(), _s.Settings.Current.Backgrounds.Dim);
        _s.ShowClipOn(Host);
        Host.Show(SlideViewFactory.ToView(p, _s.Settings.Current.Church.Name), useFade);
    }

    /// <summary>The projector's player, for the transport controls on the Service tab.</summary>
    public SlideHost Player => Host;

    /// <summary>Move to the projector screen. With a single monitor, stay a floating preview window.</summary>
    public void PlaceOnProjector()
    {
        var screens = Screen.AllScreens;
        if (screens.Length < 2)
        {
            Left = 100; Top = 100; Width = 1280; Height = 720;
            Topmost = false;
            return;
        }

        var cfg = _s.Settings.Current.DisplayMonitor;
        var target = cfg >= 0 && cfg < screens.Length && !screens[cfg].Primary
            ? screens[cfg]
            : screens.First(s => !s.Primary);

        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        var b = target.Bounds; // physical pixels
        WindowState = WindowState.Normal;
        Left = b.X / dpi.DpiScaleX;
        Top = b.Y / dpi.DpiScaleY;
        Width = b.Width / dpi.DpiScaleX;
        Height = b.Height / dpi.DpiScaleY;
        Topmost = true;
    }

    public static string ScreenSummary =>
        Screen.AllScreens.Length < 2 ? "Single monitor" : $"{Screen.AllScreens.Length} monitors";

    protected override void OnClosing(CancelEventArgs e)
    {
        // The projector must never be closed by accident (Alt+F4 while it has focus).
        if (!App.IsShuttingDown) e.Cancel = true;
        base.OnClosing(e);
    }
}
