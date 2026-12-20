using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using HsmProjector.App.Panels;
using HsmProjector.App.Views;
using HsmProjector.Core.Projection;
using Screen = System.Windows.Forms.Screen;

namespace HsmProjector.App;

/// <summary>Implemented by every tab so the window can route keyboard shortcuts to it.</summary>
public interface IPanel
{
    /// <summary>Return true if the key was consumed.</summary>
    bool HandleKey(Key key, ModifierKeys modifiers, bool inTextInput);
    void OnActivated();
}

/// <summary>What panels may ask of the surrounding window.</summary>
public interface IShell
{
    void SetVoiceState(bool active);
    void SetDetected(string reference);
    void OpenSong(string songId);
    void ShowTab(string key);
}

public sealed record ShortcutRow(string Key, string Description);

public partial class MainWindow : Window, IShell
{
    private readonly AppServices _s;
    private readonly DisplayWindow _display;
    private readonly Dictionary<string, (UserControl Panel, RadioButton Button)> _tabs = new();
    private string _activeTab = "bible";
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private int _seconds;

    private ScripturePanel _scripture = null!;
    private SongsPanel _songs = null!;

    public MainWindow(AppServices services, DisplayWindow display)
    {
        _s = services;
        _display = display;
        InitializeComponent();

        BuildTabs();
        ShowTab("bible");

        ShortcutList.ItemsSource = new[]
        {
            new ShortcutRow("B", "Blank / unblank projection"),
            new ShortcutRow("L", "Logo screen"),
            new ShortcutRow("Enter", "Project verse / confirm detection"),
            new ShortcutRow("Escape", "Dismiss detection / clear search"),
            new ShortcutRow("→ / Page Down", "Next slide, page or queue item"),
            new ShortcutRow("← / Page Up", "Previous slide, page or queue item"),
            new ShortcutRow("+ or =", "Add verse to queue (when verse loaded)"),
            new ShortcutRow("Ctrl+V", "Toggle voice detection"),
            new ShortcutRow("Ctrl+F", "Focus scripture search"),
            new ShortcutRow("F1", "Keyboard shortcut reference"),
        };

        // Live preview mirrors the projector.
        Preview.PlaysVideo = false;
        display.VideoFailed += file => Dispatcher.BeginInvoke(() => WarnText.Text = $"⚠ Couldn't play the video “{file}” — showing the plain background.");
        ApplyPreviewSettings();
        RefreshPreview();
        _s.Projection.SlideChanged += _ => Dispatcher.BeginInvoke(RefreshPreview);
        _s.Settings.Changed += _ => Dispatcher.BeginInvoke(() => { ApplyPreviewSettings(); RefreshPreview(); RefreshStatic(); });

        RefreshStatic();
        _clock.Tick += (_, _) => { _seconds++; TimerText.Text = $"{_seconds / 60:00}:{_seconds % 60:00}"; };
        _clock.Start();

        if (_s.StartupWarnings.Count > 0) WarnText.Text = "⚠ " + _s.StartupWarnings[0];

        // Make sure shortcuts (B, L, arrows) work from the first moment.
        Loaded += (_, _) => Keyboard.Focus(this);
        Closing += (_, _) => App.IsShuttingDown = true;
        Closed += async (_, _) => { try { await _s.Voice.StopAsync(); } catch { /* exiting */ } };
    }

    // ── Tabs ────────────────────────────────────────────────────────────────────

    private void BuildTabs()
    {
        _scripture = new ScripturePanel(_s, this);
        _songs = new SongsPanel(_s, this);

        void Add(string key, string icon, string label, UserControl panel)
        {
            var glyph = new TextBlock { Text = icon, Style = (Style)FindResource("Icon"), FontSize = 18, HorizontalAlignment = HorizontalAlignment.Center };
            var text = new TextBlock { Text = label, FontSize = 10, Foreground = System.Windows.Media.Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
            var stack = new StackPanel();
            stack.Children.Add(glyph);
            stack.Children.Add(text);
            var rb = new RadioButton { Style = (Style)FindResource("NavItem"), Content = stack, Focusable = false, ToolTip = label, GroupName = "nav" };
            // The label inherits the item's Foreground (accent when selected)
            text.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding("Foreground") { Source = rb });
            glyph.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding("Foreground") { Source = rb });
            rb.Checked += (_, _) => ShowTab(key);
            Nav.Children.Add(rb);
            _tabs[key] = (panel, rb);
        }

        Add("service", "", "Service", new ServicePanel(_s));
        Add("bible", "", "Scripture", _scripture);
        Add("songs", "", "Songs", _songs);
        Add("songid", "", "Song ID", new SongIdPanel(_s, this));
        Add("media", "", "Backgrounds", new MediaPanel(_s));
        Add("announce", "", "Announce", new AnnouncementsPanel(_s));
        Add("history", "", "History", new HistoryPanel(_s, this));
        Add("settings", "", "Settings", new SettingsPanel(_s));
    }

    public void ShowTab(string key)
    {
        if (!_tabs.TryGetValue(key, out var tab)) return;
        _activeTab = key;
        tab.Button.IsChecked = true;
        TabHost.Content = tab.Panel;
        (tab.Panel as IPanel)?.OnActivated();
    }

    // ── IShell ──────────────────────────────────────────────────────────────────

    public void SetVoiceState(bool active)
    {
        VoiceChipText.Text = active ? "VOICE ON" : "VOICE OFF";
        VoiceChipText.Foreground = active ? (System.Windows.Media.Brush)FindResource("Green") : (System.Windows.Media.Brush)FindResource("TextMuted");
        VoiceChip.Background = active ? (System.Windows.Media.Brush)FindResource("GreenMuted") : System.Windows.Media.Brushes.Transparent;
        VoiceChip.BorderBrush = active ? (System.Windows.Media.Brush)FindResource("GreenBorder") : (System.Windows.Media.Brush)FindResource("Border");

        var ai = active && _s.Settings.Current.SemanticDetection.Enabled;
        AiChipText.Text = ai ? "AI ON" : "AI OFF";
        AiChipText.Foreground = ai ? (System.Windows.Media.Brush)FindResource("Purple") : (System.Windows.Media.Brush)FindResource("TextMuted");
        AiChip.Background = ai ? (System.Windows.Media.Brush)FindResource("PurpleMuted") : System.Windows.Media.Brushes.Transparent;
    }

    public void SetDetected(string reference)
    {
        DetectedText.Text = "DETECTED  " + reference.ToUpperInvariant();
        DetectedChip.Visibility = Visibility.Visible;
    }

    public void OpenSong(string songId)
    {
        ShowTab("songs");
        _songs.LoadSong(songId);
    }

    // ── Strip / preview ─────────────────────────────────────────────────────────

    private void ApplyPreviewSettings()
    {
        var cfg = _s.Settings.Current;
        Preview.ApplyTheme(Themes.Get(cfg.Theme), cfg.FontSize, cfg.Church.PrimaryColor);
    }

    private void RefreshPreview()
    {
        var p = _s.Projection;
        Preview.SetBackground(_s.CurrentBackground(), _s.Settings.Current.Backgrounds.Dim);
        _s.ShowClipOn(Preview);
        Preview.Show(SlideViewFactory.ToView(p, _s.Settings.Current.Church.Name), fade: false);
        BlankButton.BorderBrush = p.IsBlank ? (System.Windows.Media.Brush)FindResource("AccentBorder") : (System.Windows.Media.Brush)FindResource("Border");
        LogoButton.BorderBrush = p.IsLogo ? (System.Windows.Media.Brush)FindResource("AccentBorder") : (System.Windows.Media.Brush)FindResource("Border");
        LiveText.Text = p.Current switch
        {
            ScriptureSlide s => $"Live: {s.Reference}" + (p.PageCount > 1 ? $"  ({p.Page + 1}/{p.PageCount})" : ""),
            LyricSlide l => $"Live: {l.Title} — {l.Section}",
            AnnouncementSlide a => $"Live: {a.Title}",
            MediaSlide m => $"Live: {m.Name}",
            BlankSlide => "Blank",
            LogoSlide => "Logo screen",
            _ => "Standby · no output",
        };
    }

    private void RefreshStatic()
    {
        var cfg = _s.Settings.Current;
        ChurchText.Text = cfg.Church.Name;
        ScreenText.Text = DisplayWindow.ScreenSummary;
        MonitorText.Text = Screen.AllScreens.Length < 2 ? "1 monitor — display in window" : $"{Screen.AllScreens.Length} monitors";
        TransitionText.Text = cfg.Transition == "cut" ? "Cut · 0 ms" : "Fade · 320 ms";
        ThemeText.Text = "Theme: " + cfg.Theme switch { "hsm-light" => "HSM Light", "minimal" => "Minimal", _ => "HSM Dark" };
    }

    private void OnBlankClick(object sender, RoutedEventArgs e) => _s.Projection.ToggleBlank();
    private void OnLogoClick(object sender, RoutedEventArgs e) => _s.Projection.ToggleLogo();

    // ── Keyboard ────────────────────────────────────────────────────────────────

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        var inInput = Keyboard.FocusedElement is TextBox or PasswordBox or ComboBox;
        var ctrl = mods.HasFlag(ModifierKeys.Control);
        var plain = mods == ModifierKeys.None;

        if (key == Key.F1) { ToggleShortcuts(); e.Handled = true; return; }
        if (ShortcutsOverlay.Visibility == Visibility.Visible && key == Key.Escape) { ToggleShortcuts(); e.Handled = true; return; }

        if (ctrl && key == Key.F)
        {
            ShowTab("bible");
            _scripture.FocusSearch();
            e.Handled = true;
            return;
        }
        if (ctrl && key == Key.V && !inInput)
        {
            _ = _scripture.ToggleVoiceAsync();
            e.Handled = true;
            return;
        }

        // The active panel gets first refusal (queue navigation, confirming a detection, ...)
        if (_tabs[_activeTab].Panel is IPanel panel && panel.HandleKey(key, mods, inInput))
        {
            e.Handled = true;
            return;
        }

        if (inInput || !plain) return;

        switch (key)
        {
            case Key.B: _s.Projection.ToggleBlank(); e.Handled = true; break;
            case Key.L: _s.Projection.ToggleLogo(); e.Handled = true; break;
            case Key.Right or Key.PageDown: _s.Projection.NextPage(); e.Handled = true; break;
            case Key.Left or Key.PageUp: _s.Projection.PrevPage(); e.Handled = true; break;
        }
    }

    private void ToggleShortcuts() =>
        ShortcutsOverlay.Visibility = ShortcutsOverlay.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

    private void OnOverlayClick(object sender, MouseButtonEventArgs e) => ShortcutsOverlay.Visibility = Visibility.Collapsed;
    private void OnOverlayInnerClick(object sender, MouseButtonEventArgs e) => e.Handled = true;
}
