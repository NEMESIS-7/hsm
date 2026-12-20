using HsmProjector.Core.Voice;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using HsmProjector.Core.Projection;
using HsmProjector.Core.Services;
using Screen = System.Windows.Forms.Screen;

namespace HsmProjector.App.Panels;

/// <summary>Settings form (built in code — it is a plain list of labelled fields).</summary>
public sealed class SettingsPanel : UserControl, IPanel
{
    private readonly AppServices _s;
    private readonly StackPanel _root = new() { Margin = new Thickness(18), MaxWidth = 720, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _status = new() { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };

    // Church
    private TextBox _churchName = null!, _color = null!;
    // Display
    private ComboBox _theme = null!, _transition = null!, _monitor = null!;
    private TextBox _fontSize = null!;
    // Voice
    private CheckBox _semantic = null!, _recordSessions = null!, _whisper = null!, _autoGain = null!, _cloud = null!;
    private PasswordBox _cloudKey = null!;
    private TextBox _cloudModel = null!, _cloudAddress = null!;
    private TextBox _threshold = null!, _debounce = null!, _minWords = null!, _voskPath = null!, _azureRegion = null!;
    private PasswordBox _azureKey = null!, _anthropicKey = null!;
    // Song ID
    private TextBox _acrHost = null!, _acrKey = null!;
    private PasswordBox _acrSecret = null!, _rapidKey = null!;
    private CheckBox _lyricOnline = null!, _licence = null!, _netEnabled = null!, _netLan = null!;
    private TextBox _netPort = null!, _netToken = null!;
    private TextBlock _netUrls = null!;
    // Bible
    private ComboBox _translation = null!;

    public SettingsPanel(AppServices services)
    {
        _s = services;
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _root };
        Build();
        Load();
    }

    public void OnActivated() => Load();
    public bool HandleKey(Key key, ModifierKeys modifiers, bool inTextInput) => false;

    // ── UI construction ─────────────────────────────────────────────────────────

    private void Build()
    {
        _root.Children.Add(new TextBlock { Text = "Settings", Style = (Style)FindResource("PageTitle") });
        _root.Children.Add(new TextBlock
        {
            Text = "Saved on this computer. API keys are stored in your user profile.",
            Style = (Style)FindResource("Muted"),
            Margin = new Thickness(0, 2, 0, 18),
        });

        Section("Church");
        _churchName = Text("Church name");
        _color = Text("Accent colour (hex)", "#BA9F68");

        Section("Projection display");
        _theme = Combo("Theme", "hsm-dark", "hsm-light", "minimal");
        _fontSize = Text("Scripture font size (px)", "72");
        _transition = Combo("Transition", "fade", "cut");
        _monitor = new ComboBox { Height = 32 };
        Add("Projector monitor", _monitor);
        var screens = Screen.AllScreens;
        for (var i = 0; i < screens.Length; i++)
            _monitor.Items.Add($"Monitor {i + 1}{(screens[i].Primary ? " (primary)" : "")} — {screens[i].Bounds.Width}×{screens[i].Bounds.Height}");

        Section("Bible");
        _translation = new ComboBox { Height = 32 };
        foreach (var t in _s.Bible.ListTranslations()) _translation.Items.Add(t);
        Add("Default translation", _translation);

        Section("Voice detection");
        _semantic = new CheckBox { Content = "AI paraphrase detection (when no explicit reference is spoken)", Margin = new Thickness(0, 0, 0, 10) };
        _root.Children.Add(_semantic);
        _recordSessions = new CheckBox { Content = "Save a recording and transcript of each listening session (for checking accuracy — stores what is said in the room)", Margin = new Thickness(0, 0, 0, 10) };
        _root.Children.Add(_recordSessions);
        _autoGain = new CheckBox { Content = "Boost a quiet microphone automatically", Margin = new Thickness(0, 0, 0, 10) };
        _root.Children.Add(_autoGain);
        _whisper = new CheckBox { Content = "Accurate captions with Whisper (runs on the graphics card; text arrives about 2 s after each phrase)", Margin = new Thickness(0, 0, 0, 4) };
        _root.Children.Add(_whisper);
        _root.Children.Add(new TextBlock
        {
            Text = _s.ResolveWhisperModel() is { } wm ? $"Whisper model: {Path.GetFileName(wm)}" : "Whisper model not found (data/whisper/*.bin) — basic captions will be used.",
            Style = (Style)FindResource("Muted"), FontSize = 11, Margin = new Thickness(22, 0, 0, 10), TextWrapping = TextWrapping.Wrap,
        });
        _threshold = Text("Confidence threshold (0–1)", "0.75");
        _debounce = Text("Wait after speech before checking (ms)", "2500");
        _minWords = Text("Minimum words before checking", "8");
        _voskPath = Text("Vosk model folder (blank = data/vosk-model)");
        _azureKey = Secret("Azure Speech key");
        _azureRegion = Text("Azure region", "eastus");
        _anthropicKey = Secret("Anthropic API key (AI detection online path)");
        var accuracy = new Button
        {
            Content = "Run the voice accuracy test…",
            Margin = new Thickness(0, 6, 0, 10),
            Padding = new Thickness(16, 8, 16, 8),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        accuracy.Click += (_, _) =>
        {
            if (_s.Voice.Active)
            {
                MessageBox.Show(Window.GetWindow(this), "Turn voice detection off first — the microphone can only be used by one thing at a time.",
                    "Accuracy test", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            new AccuracyTestWindow { Owner = Window.GetWindow(this) }.ShowDialog();
        };
        _root.Children.Add(accuracy);

        Section("Cloud transcription (optional)");
        _cloud = new CheckBox { Content = "Send speech to a cloud service for transcription (what is said leaves this computer)", Margin = new Thickness(0, 0, 0, 10) };
        _root.Children.Add(_cloud);
        _cloudKey = Secret("Cloud API key (Groq: console.groq.com → API Keys)");
        _cloudModel = Text("Model", "whisper-large-v3");
        _cloudAddress = Text("Server address (blank = Groq)");
        var test = new Button { Content = "Test connection", HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(0, 4, 0, 4) };
        var testResult = new TextBlock { Style = (Style)FindResource("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
        test.Click += async (_, _) =>
        {
            test.IsEnabled = false;
            testResult.Text = "Checking… (sends one second of silence)";
            try
            {
                await using var remote = new RemoteTranscriber(_cloudAddress.Text, _cloudKey.Password, _cloudModel.Text);
                var watch = System.Diagnostics.Stopwatch.StartNew();
                await remote.TranscribeAsync(new byte[32000], CancellationToken.None);
                testResult.Text = $"Connected: the key works and the answer took {watch.Elapsed.TotalSeconds:0.0} s. Remember to Save settings.";
            }
            catch (Exception ex) when (ex is CloudTranscriptionException or ArgumentException or UriFormatException)
            {
                testResult.Text = ex.Message;
            }
            finally { test.IsEnabled = true; }
        };
        _root.Children.Add(test);
        _root.Children.Add(testResult);

        Section("Song identification");
        _acrHost = Text("ACRCloud host", "identify-eu-west-1.acrcloud.com");
        _acrKey = Text("ACRCloud access key");
        _acrSecret = Secret("ACRCloud access secret");
        _rapidKey = Secret("RapidAPI (Shazam) key");

        Section("Song lyrics (online lookup)");
        _lyricOnline = new CheckBox { Content = "Allow online lyric lookup (LRCLIB — sends only the song title and artist)", Margin = new Thickness(0, 0, 0, 8) };
        _licence = new CheckBox { Content = "My church holds a licence to project song lyrics (e.g. CCLI)", Margin = new Thickness(0, 0, 0, 10) };
        _root.Children.Add(_lyricOnline);
        _root.Children.Add(_licence);

        Section("Network output (OBS / vMix browser source, remote control)");
        _netEnabled = new CheckBox { Content = "Turn on the network output", Margin = new Thickness(0, 0, 0, 8) };
        _root.Children.Add(_netEnabled);
        _netPort = Text("Port", "8765");
        _netLan = new CheckBox { Content = "Allow other computers on this network (otherwise only this PC)", Margin = new Thickness(0, 0, 0, 8) };
        _root.Children.Add(_netLan);
        _netToken = Text("Access token (required for remote control from other computers)");
        _netUrls = new TextBlock { Style = (Style)FindResource("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10), FontSize = 12 };
        _root.Children.Add(_netUrls);

        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 22, 0, 30) };
        var save = new Button { Content = "Save settings", Style = (Style)FindResource("PrimaryButton"), Padding = new Thickness(20, 9, 20, 9) };
        save.Click += (_, _) => Save();
        var reset = new Button { Content = "Reset to defaults", Margin = new Thickness(10, 0, 0, 0), Padding = new Thickness(16, 9, 16, 9), Style = (Style)FindResource("DangerButton") };
        reset.Click += (_, _) => Reset();
        bar.Children.Add(save);
        bar.Children.Add(reset);
        bar.Children.Add(_status);
        _root.Children.Add(bar);
    }

    private void ShowNetworkUrls()
    {
        var urls = _s.Remote.Urls();
        if (urls.Count == 0) { _netUrls.Text = _s.Remote.LastError ?? "Off."; return; }
        var lan = _s.Settings.Current.Network.AllowLan;
        _netUrls.Text = "Browser source URL" + (urls.Count > 1 ? "s" : "") + ":  " + string.Join("   ·   ", urls) +
            "\nTransparent: add ?transparent=1   ·  Lower third: add ?transparent=1&mode=lowerthird" +
            (lan && string.IsNullOrWhiteSpace(_s.Settings.Current.Network.AccessToken)
                ? "\nSet an access token to allow remote control from other computers."
                : "");
    }

    private void Section(string title) =>
        _root.Children.Add(new TextBlock
        {
            Text = title.ToUpperInvariant(),
            Style = (Style)FindResource("SectionLabel"),
            Margin = new Thickness(0, 18, 0, 10),
            FontSize = 11,
        });

    private void Add(string label, FrameworkElement control)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(new TextBlock { Text = label, Style = (Style)FindResource("Muted"), VerticalAlignment = VerticalAlignment.Center, FontSize = 12 });
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        _root.Children.Add(grid);
    }

    private TextBox Text(string label, string? placeholder = null)
    {
        var tb = new TextBox { ToolTip = placeholder };
        Add(label, tb);
        return tb;
    }

    private PasswordBox Secret(string label)
    {
        var pb = new PasswordBox { Padding = new Thickness(10, 8, 10, 8), BorderThickness = new Thickness(1), FontSize = 13 };
        Add(label, pb);
        return pb;
    }

    private ComboBox Combo(string label, params string[] items)
    {
        var cb = new ComboBox { Height = 32 };
        foreach (var i in items) cb.Items.Add(i);
        Add(label, cb);
        return cb;
    }

    // ── Load / save ─────────────────────────────────────────────────────────────

    private void Load()
    {
        var c = _s.Settings.Current;
        _churchName.Text = c.Church.Name;
        _color.Text = c.Church.PrimaryColor;
        _theme.SelectedItem = Themes.All.Any(t => t.Name == c.Theme) ? c.Theme : "hsm-dark";
        _fontSize.Text = c.FontSize.ToString(CultureInfo.InvariantCulture);
        _transition.SelectedItem = c.Transition == "cut" ? "cut" : "fade";
        var screens = Screen.AllScreens.Length;
        _monitor.SelectedIndex = Math.Clamp(c.DisplayMonitor, 0, Math.Max(screens - 1, 0));
        _translation.SelectedItem = _s.Bible.HasTranslation(c.Translations.Default) ? c.Translations.Default : _s.Bible.ListTranslations().FirstOrDefault();

        _semantic.IsChecked = c.SemanticDetection.Enabled;
        _recordSessions.IsChecked = c.VoiceMode.RecordSessions;
        _autoGain.IsChecked = c.VoiceMode.AutoGain;
        _whisper.IsChecked = c.Whisper.Enabled;
        _cloud.IsChecked = c.CloudSpeech.Enabled;
        _cloudKey.Password = c.CloudSpeech.ApiKey;
        _cloudModel.Text = c.CloudSpeech.Model;
        _cloudAddress.Text = c.CloudSpeech.Address;
        _threshold.Text = c.SemanticDetection.ConfidenceThreshold.ToString(CultureInfo.InvariantCulture);
        _debounce.Text = c.SemanticDetection.DebounceMs.ToString(CultureInfo.InvariantCulture);
        _minWords.Text = c.SemanticDetection.MinWordsBeforeCheck.ToString(CultureInfo.InvariantCulture);
        _voskPath.Text = c.VoskModelPath;
        _azureKey.Password = c.Azure.SpeechKey;
        _azureRegion.Text = c.Azure.SpeechRegion;
        _anthropicKey.Password = c.Anthropic.ApiKey;

        _lyricOnline.IsChecked = c.LyricLookup.OnlineLookupEnabled;
        _licence.IsChecked = c.LyricLookup.ChurchHoldsLicence;
        _netEnabled.IsChecked = c.Network.Enabled;
        _netLan.IsChecked = c.Network.AllowLan;
        _netPort.Text = c.Network.Port.ToString(CultureInfo.InvariantCulture);
        _netToken.Text = c.Network.AccessToken;
        ShowNetworkUrls();
        _acrHost.Text = c.Acrcloud.Host;
        _acrKey.Text = c.Acrcloud.AccessKey;
        _acrSecret.Password = c.Acrcloud.AccessSecret;
        _rapidKey.Password = c.Rapidapi.Key;
        _status.Text = "";
    }

    private void Save()
    {
        var c = _s.Settings.Current;

        if (!TryParseColor(_color.Text, out var colorHex)) { Fail("Accent colour must be a hex value like #BA9F68."); return; }
        if (!int.TryParse(_fontSize.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var font) || font is < 20 or > 200) { Fail("Font size must be a number between 20 and 200."); return; }
        if (!double.TryParse(_threshold.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var thr) || thr is < 0 or > 1) { Fail("Confidence threshold must be between 0 and 1."); return; }
        if (!int.TryParse(_debounce.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var deb) || deb is < 200 or > 30000) { Fail("Wait time must be between 200 and 30000 ms."); return; }
        if (!int.TryParse(_minWords.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var minWords) || minWords is < 1 or > 50) { Fail("Minimum words must be between 1 and 50."); return; }

        c.Church.Name = _churchName.Text.Trim();
        c.Church.PrimaryColor = colorHex;
        c.Theme = (string)_theme.SelectedItem;
        c.FontSize = font;
        c.Transition = (string)_transition.SelectedItem;
        c.DisplayMonitor = Math.Max(0, _monitor.SelectedIndex);
        if (_translation.SelectedItem is string tr)
        {
            c.Translations.Default = tr;
            _s.Bible.SetDefaultTranslation(tr);
        }

        c.SemanticDetection.Enabled = _semantic.IsChecked == true;
        c.VoiceMode.RecordSessions = _recordSessions.IsChecked == true;
        c.VoiceMode.AutoGain = _autoGain.IsChecked == true;
        c.Whisper.Enabled = _whisper.IsChecked == true;
        c.CloudSpeech.Enabled = _cloud.IsChecked == true;
        c.CloudSpeech.ApiKey = _cloudKey.Password.Trim();
        c.CloudSpeech.Model = _cloudModel.Text.Trim();
        c.CloudSpeech.Address = _cloudAddress.Text.Trim();
        c.SemanticDetection.ConfidenceThreshold = thr;
        c.SemanticDetection.DebounceMs = deb;
        c.SemanticDetection.MinWordsBeforeCheck = minWords;
        c.VoskModelPath = _voskPath.Text.Trim();
        c.Azure.SpeechKey = _azureKey.Password.Trim();
        c.Azure.SpeechRegion = _azureRegion.Text.Trim();
        c.Anthropic.ApiKey = _anthropicKey.Password.Trim();

        c.LyricLookup.OnlineLookupEnabled = _lyricOnline.IsChecked == true;
        c.LyricLookup.ChurchHoldsLicence = _licence.IsChecked == true;
        c.Network.Enabled = _netEnabled.IsChecked == true;
        c.Network.AllowLan = _netLan.IsChecked == true;
        if (int.TryParse(_netPort.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var port) && port is >= 1024 and <= 65535)
            c.Network.Port = port;
        c.Network.AccessToken = _netToken.Text.Trim();
        c.Acrcloud.Host = _acrHost.Text.Trim();
        c.Acrcloud.AccessKey = _acrKey.Text.Trim();
        c.Acrcloud.AccessSecret = _acrSecret.Password.Trim();
        c.Rapidapi.Key = _rapidKey.Password.Trim();

        _s.Settings.Save();
        var netError = _s.Remote.Apply();
        ShowNetworkUrls();
        if (netError is not null)
        {
            _status.Foreground = (Brush)FindResource("Red");
            _status.Text = "Saved, but " + netError;
            return;
        }
        _status.Foreground = (Brush)FindResource("Green");
        _status.Text = "Saved. Voice engine changes apply the next time you start listening.";
    }

    private void Reset()
    {
        var ok = MessageBox.Show(Window.GetWindow(this), "Reset all settings (including API keys) to defaults?", "Reset settings",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (ok != MessageBoxResult.Yes) return;
        _s.Settings.Reset();
        Load();
        _status.Foreground = (Brush)FindResource("Green");
        _status.Text = "Settings reset.";
    }

    private void Fail(string message)
    {
        _status.Foreground = (Brush)FindResource("Red");
        _status.Text = message;
    }

    private static bool TryParseColor(string text, out string hex)
    {
        hex = text.Trim();
        if (hex.Length == 0) { hex = "#BA9F68"; return true; }
        if (!hex.StartsWith('#')) hex = "#" + hex;
        try { ColorConverter.ConvertFromString(hex); return true; }
        catch (FormatException) { return false; }
    }
}
