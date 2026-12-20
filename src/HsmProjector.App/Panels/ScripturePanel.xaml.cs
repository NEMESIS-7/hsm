using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using HsmProjector.Core.Bible;
using HsmProjector.Core.Services;
using HsmProjector.Core.Voice;

namespace HsmProjector.App.Panels;

public sealed record QueueItem(string Reference, string Text, string Translation)
{
    public string Preview => Text.Length > 70 ? Text[..70] + "…" : Text;
}

public sealed record RecentItem(string Reference, string Method);

public partial class ScripturePanel : UserControl, IPanel
{
    private readonly AppServices _s;
    private readonly IShell _shell;
    private readonly ObservableCollection<QueueItem> _queue = new();
    private VerseRangeResult? _result;
    private string _translation;

    private IDisposable? _mic;
    private IDisposable? _micHighQuality;               // 44.1 kHz copy, only while a session is being recorded
    private HsmProjector.Core.Voice.SessionRecorder? _recorder;     // only while listening, and only if switched on in Settings
    private volatile float _peak;                       // loudest sample since the last meter tick (0..1)
    private System.Windows.Threading.DispatcherTimer? _meter;
    private DateTime _lastSound = DateTime.UtcNow;     // last time the mic carried anything above the noise floor
    private DetectedVerse? _detected;
    private VerseRangeResult? _detectedVerse;
    private bool _voiceBusy;

    public ScripturePanel(AppServices services, IShell shell)
    {
        _s = services;
        _shell = shell;
        InitializeComponent();
        Focusable = true;               // lets us take focus away from the search box (so B / L / arrows work)
        FocusVisualStyle = null;

        _translation = _s.Bible.ListTranslations().FirstOrDefault() ?? "kjv";
        BuildTranslationBar();
        QueueList.ItemsSource = _queue;
        BuildMicList();

        _s.Voice.CaptionReceived += (text, isFinal) =>
        {
            if (isFinal) _recorder?.LogCaption(text);        // stamped at the moment it arrives
            Dispatcher.BeginInvoke(() => ShowCaption(text, isFinal));
        };
        _s.Voice.VerseDetected += d =>
        {
            _recorder?.LogVerse(d.Reference, d.Method, d.Confidence);
            Dispatcher.BeginInvoke(() => OnVerseDetected(d));
        };
        System.Windows.Application.Current.Exit += (_, _) => _recorder?.Dispose();   // closing the app mid-session still saves it
        _s.Voice.ErrorOccurred += msg => Dispatcher.BeginInvoke(() => ShowVoiceError(msg));
        _s.History.Added += _ => Dispatcher.BeginInvoke(RefreshRecent);
        _s.History.Cleared += () => Dispatcher.BeginInvoke(RefreshRecent);
        RefreshRecent();
    }

    // ── IPanel ──────────────────────────────────────────────────────────────────

    public void OnActivated() { }

    public void FocusSearch()
    {
        Dispatcher.BeginInvoke(() => { SearchBox.Focus(); SearchBox.SelectAll(); }, System.Windows.Threading.DispatcherPriority.Input);
    }

    public bool HandleKey(Key key, ModifierKeys modifiers, bool inTextInput)
    {
        // Queue navigation works even from the search box (like the Electron app)
        if (_queue.Count > 0 && modifiers == ModifierKeys.None &&
            key is Key.Right or Key.Left or Key.PageDown or Key.PageUp)
        {
            var delta = key is Key.Right or Key.PageDown ? 1 : -1;
            var next = Math.Clamp(QueueList.SelectedIndex + delta, 0, _queue.Count - 1);
            if (inTextInput) Focus();
            QueueList.SelectedIndex = next; // selection change projects
            return true;
        }

        if (!inTextInput && modifiers == ModifierKeys.None && key == Key.M && _recorder is not null) { MarkSong(); return true; }

        if (!inTextInput && modifiers == ModifierKeys.None && _detected is not null)
        {
            if (key == Key.Enter) { ProjectDetection(); return true; }
            if (key == Key.Escape) { DismissDetection(); return true; }
        }
        return false;
    }

    // ── Translation bar ─────────────────────────────────────────────────────────

    private void BuildTranslationBar()
    {
        TranslationBar.Children.Clear();
        foreach (var key in _s.Bible.ListTranslations())
        {
            var rb = new RadioButton
            {
                Style = (Style)FindResource("ChipToggle"),
                Content = key.ToUpperInvariant(),
                GroupName = "translation",
                IsChecked = key == _translation,
                Focusable = false,
            };
            var k = key;
            rb.Checked += (_, _) =>
            {
                _translation = k;
                if (SearchBox.Text.Trim().Length > 0) Lookup(SearchBox.Text);
            };
            TranslationBar.Children.Add(rb);
        }
    }

    // ── Search ──────────────────────────────────────────────────────────────────

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        SetResult(null, null);
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                e.Handled = true;
                if (_result is not null) Project(); else Lookup(SearchBox.Text);
                break;
            case Key.Escape:
                e.Handled = true;
                SetResult(null, null);
                Focus();
                break;
            case Key.OemPlus or Key.Add when _result is not null:
                e.Handled = true; // '+' / '=' adds to queue instead of typing
                AddToQueue();
                break;
        }
    }

    private void Lookup(string query)
    {
        query = query.Trim();
        if (query.Length == 0) return;
        var r = _s.Bible.Lookup(query, _translation);
        if (r is null)
        {
            var parsed = ReferenceParser.Parse(query);
            SetResult(null, parsed is null
                ? "No scripture reference found. Try \"Psalm 23:1\" or \"John 3:16\"."
                : $"Verse not found: {query}");
            return;
        }
        SetResult(r, null);
    }

    private void SetResult(VerseRangeResult? r, string? error)
    {
        _result = r;
        ToServiceButton.Content = "+ Service";
        EmptyText.Visibility = r is null && error is null ? Visibility.Visible : Visibility.Collapsed;
        ErrorText.Visibility = error is null ? Visibility.Collapsed : Visibility.Visible;
        ErrorText.Text = error ?? "";
        VerseBody.Visibility = r is null ? Visibility.Collapsed : Visibility.Visible;
        if (r is null) return;
        VerseRef.Text = r.Reference;
        VerseTrans.Text = r.Translation.ToUpperInvariant();
        VerseText.Text = r.Text;
    }

    // ── Projection ──────────────────────────────────────────────────────────────

    private void Project()
    {
        if (_result is null) return;
        _s.Projection.ShowScripture(_result.Reference, _result.Text, _result.Translation);
    }

    private void OnProjectClick(object sender, RoutedEventArgs e) => Project();

    private void OnNextVerse(object sender, RoutedEventArgs e)
    {
        if (_result is null) return;
        var m = Regex.Match(_result.Reference, @"^(.*?)\s+(\d+):(\d+)(?:-(\d+))?$");
        if (!m.Success) return;
        var last = int.Parse(m.Groups[4].Success ? m.Groups[4].Value : m.Groups[3].Value);
        var next = $"{m.Groups[1].Value} {m.Groups[2].Value}:{last + 1}";
        SearchBox.Text = next;           // TextChanged clears the result…
        Lookup(next);                     // …so look it up again
    }

    // ── Queue ───────────────────────────────────────────────────────────────────

    private void AddToQueue()
    {
        if (_result is null || _queue.Any(q => q.Reference == _result.Reference)) return;
        _queue.Add(new QueueItem(_result.Reference, _result.Text, _result.Translation));
        QueueCard.Visibility = Visibility.Visible;
    }

    private void OnAddQueue(object sender, RoutedEventArgs e) => AddToQueue();

    private void OnAddToService(object sender, RoutedEventArgs e)
    {
        if (_result is null) return;
        if (_s.Plan.AddScripture(_result.Reference, _result.Translation) is not null) ToServiceButton.Content = "✓ Added";
    }

    private void OnRemoveQueueItem(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is QueueItem item) _queue.Remove(item);
        QueueCard.Visibility = _queue.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        e.Handled = true;
    }

    private void OnClearQueue(object sender, RoutedEventArgs e)
    {
        _queue.Clear();
        QueueCard.Visibility = Visibility.Collapsed;
    }

    private void OnQueueSelected(object sender, SelectionChangedEventArgs e)
    {
        if (QueueList.SelectedItem is QueueItem q)
            _s.Projection.ShowScripture(q.Reference, q.Text, q.Translation);
    }

    private void OnProjectAll(object sender, RoutedEventArgs e)
    {
        if (_queue.Count == 0) return;
        QueueList.SelectedIndex = -1;
        _s.Projection.ShowScripture(
            string.Join(" · ", _queue.Select(q => q.Reference)),
            string.Join("  ", _queue.Select(q => q.Text)),
            _queue[0].Translation);
    }

    // ── Recent ──────────────────────────────────────────────────────────────────

    private void RefreshRecent()
    {
        var items = _s.History.Scriptures().Take(8).Select(h => new RecentItem(h.Reference, h.Method)).ToList();
        RecentList.ItemsSource = items;
        RecentEmpty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnRecentClick(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is not RecentItem item) return;
        SearchBox.Text = item.Reference;
        Lookup(item.Reference);
    }

    // ── Voice ───────────────────────────────────────────────────────────────────

    private void BuildMicList()
    {
        MicCombo.Items.Clear();
        MicCombo.Items.Add("System default");
        foreach (var d in _s.Mic.ListDevices()) MicCombo.Items.Add(d);

        // A saved "Stereo Mix" would record the speakers, not a microphone — forget it and use the real default.
        if (HsmProjector.App.Audio.MicrophoneService.IsLoopback(_s.Settings.Current.MicrophoneDevice ?? ""))
        {
            _s.Settings.Current.MicrophoneDevice = "";
            _s.Settings.Save();
        }
        var saved = _s.Settings.Current.MicrophoneDevice;
        var idx = string.IsNullOrEmpty(saved) ? 0 : MicCombo.Items.IndexOf(MicCombo.Items.Cast<string>().FirstOrDefault(i => i.StartsWith(saved, StringComparison.OrdinalIgnoreCase)) ?? "");
        MicCombo.SelectedIndex = Math.Max(0, idx);
        if (!_s.Mic.HasMicrophone) ShowVoiceError("No microphone detected. Plug one in and restart the app.");
        ShowIdleMicHint();
    }

    // Rolling live caption of what is actually being said (the last few phrases plus the one in progress).
    private readonly List<string> _captionDone = new();
    private string _captionLive = "";

    private void ShowCaption(string text, bool isFinal)
    {
        if (isFinal)
        {
            _captionDone.Add(text);
            while (_captionDone.Count > 3) _captionDone.RemoveAt(0);
            _captionLive = "";
        }
        else _captionLive = text;
        var shown = string.Join("  ", _captionDone.Append(_captionLive).Where(t => t.Length > 0));
        CaptionText.Text = shown.Length == 0 ? "—" : shown;
    }

    private void ShowIdleMicHint()
    {
        MicHint.Foreground = (System.Windows.Media.Brush)FindResource("TextSecondary");
        MicHint.Text = _s.Mic.HasMicrophone
            ? $"Will use: {_s.Mic.ResolveDeviceName(_s.Settings.Current.MicrophoneDevice)}"
            : "No microphone found.";
    }

    /// <summary>Drive the level bar and warn when the chosen microphone is carrying no sound at all.</summary>
    private void StartMeter(string deviceName)
    {
        _lastSound = DateTime.UtcNow;
        _peak = 0;
        _meter?.Stop();
        _meter = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        var recent = new Queue<float>();
        _meter.Tick += (_, _) =>
        {
            var p = _peak; _peak = 0;
            MicLevel.Value = Math.Min(1, Math.Sqrt(p));            // sqrt: quiet speech still moves the bar
            if (p > 0.01f) _lastSound = DateTime.UtcNow;
            var silentFor = DateTime.UtcNow - _lastSound;
            if (silentFor > TimeSpan.FromSeconds(5))
            {
                MicHint.Foreground = (System.Windows.Media.Brush)FindResource("Red");
                MicHint.Text = $"Hearing nothing from “{deviceName}”. Speak, check it isn't muted, or pick another microphone above.";
            }
            else
            {
                // Loudest moment of the last 15 s: if even that is low, the microphone is too far away or turned down.
                recent.Enqueue(p);
                while (recent.Count > 150) recent.Dequeue();
                if (recent.Count >= 80 && recent.Max() < 0.08f)
                {
                    MicHint.Foreground = (System.Windows.Media.Brush)FindResource("Accent");
                    MicHint.Text = $"“{deviceName}” is very quiet. Move the mic closer or raise its level — accuracy suffers when speech is faint.";
                }
                else
                {
                    MicHint.Foreground = (System.Windows.Media.Brush)FindResource("Green");
                    MicHint.Text = $"Listening on: {deviceName}";
                }
            }
        };
        _meter.Start();
    }

    private void StopMeter()
    {
        _meter?.Stop();
        _meter = null;
        MicLevel.Value = 0;
        ShowIdleMicHint();
    }

    private void OnMicChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MicCombo.SelectedIndex < 0 || !IsLoaded) return;
        var name = MicCombo.SelectedIndex == 0 ? "" : (string)MicCombo.SelectedItem;
        if (_s.Settings.Current.MicrophoneDevice == name) return;
        _s.Settings.Current.MicrophoneDevice = name;
        _s.Settings.Save();
        if (!_s.Voice.Active) ShowIdleMicHint();   // while listening the choice applies from the next start
    }

    private void OnVoiceClick(object sender, RoutedEventArgs e) => _ = ToggleVoiceAsync();

    public async Task ToggleVoiceAsync()
    {
        if (_voiceBusy) return;
        _voiceBusy = true;
        try
        {
            if (_s.Voice.Active) await StopVoiceAsync();
            else await StartVoiceAsync();
        }
        finally { _voiceBusy = false; }
    }

    private async Task StartVoiceAsync()
    {
        VoiceError.Visibility = Visibility.Collapsed;
        VoiceLabel.Text = "Starting…";
        VoiceButton.IsEnabled = false;
        try
        {
            var engine = await _s.Voice.StartAsync(_s.CreateSpeechEngines());
            if (engine is null) { VoiceLabel.Text = "Start listening"; return; }

            var device = _s.Settings.Current.MicrophoneDevice;
            if (_s.Settings.Current.VoiceMode.RecordSessions)
                _recorder = new HsmProjector.Core.Voice.SessionRecorder(
                    Path.Combine(HsmProjector.Core.Storage.AppPaths.UserDataDir, "sessions", DateTime.Now.ToString("yyyyMMdd-HHmmss")),
                    _s.Mic.ResolveDeviceName(device), Path.GetFileName(_s.ResolveVoskModel() ?? ""));
            var recorder = _recorder;
            _mic = _s.Mic.StartStreaming(device, (buf, n) =>
                {
                    var p = (float)HsmProjector.App.Audio.MicrophoneService.Peak(buf, n);
                    if (p > _peak) _peak = p;
                    recorder?.AppendAudio(buf, n);
                    _s.Voice.PushAudio(buf, n);
                },
                err => Dispatcher.BeginInvoke(() => ShowVoiceError(err)));
            StartMeter(_s.Mic.ResolveDeviceName(device));
            if (recorder is not null) StartHighQualityTrack(device, recorder);

            EngineText.Text = engine;
            VoiceLabel.Text = "Stop listening";
            VoiceIcon.Foreground = (System.Windows.Media.Brush)FindResource("Green");
            VoiceButton.BorderBrush = (System.Windows.Media.Brush)FindResource("GreenBorder");
            _shell.SetVoiceState(true);
        }
        catch (Exception ex)
        {
            await StopVoiceAsync();
            ShowVoiceError($"Could not open microphone: {ex.Message}");
        }
        finally { VoiceButton.IsEnabled = true; }
    }

    private async Task StopVoiceAsync()
    {
        _mic?.Dispose();
        _mic = null;
        _micHighQuality?.Dispose();
        _micHighQuality = null;
        MarkButton.Visibility = Visibility.Collapsed;
        StopMeter();
        await _s.Voice.StopAsync();
        if (_recorder is { } rec)
        {
            _recorder = null;
            rec.Dispose();
            MicHint.Foreground = (System.Windows.Media.Brush)FindResource("TextSecondary");
            MicHint.Text = $"Session saved: {rec.Folder}";
        }
        VoiceLabel.Text = "Start listening";
        VoiceIcon.Foreground = (System.Windows.Media.Brush)FindResource("TextPrimary");
        VoiceButton.BorderBrush = (System.Windows.Media.Brush)FindResource("Border");
        EngineText.Text = "";
        CaptionText.Text = "—";
        _captionDone.Clear();
        _captionLive = "";
        _shell.SetVoiceState(false);
    }

    // ── Session recording extras ────────────────────────────────────────────────

    /// <summary>A second, 44.1 kHz copy of the microphone for song identification. If it can't open, listening carries on.</summary>
    private void StartHighQualityTrack(string? device, HsmProjector.Core.Voice.SessionRecorder recorder)
    {
        try
        {
            _micHighQuality = _s.Mic.StartStreaming(device, recorder.AppendHighQuality,
                err => Dispatcher.BeginInvoke(() => ShowVoiceError($"Full-quality recording stopped: {err}")),
                HsmProjector.Core.Voice.SessionRecorder.HighQualityRate);
        }
        catch (Exception ex)
        {
            ShowVoiceError($"Recording speech only — the full-quality track couldn't start: {ex.Message}");
        }
        MarkButton.Content = MarkText;
        MarkButton.Visibility = Visibility.Visible;
    }

    private const string MarkText = "★ Mark song  (M)";

    private void OnMarkClick(object sender, RoutedEventArgs e) => MarkSong();

    private async void MarkSong()
    {
        if (_recorder is not { } rec) return;
        rec.LogMark("song");
        var t = TimeSpan.FromSeconds(rec.AudioSeconds);
        var done = $"✓ Marked at {(int)t.TotalMinutes:00}:{t.Seconds:00}";
        MarkButton.Content = done;
        Focus();                                              // keep the keyboard shortcuts working after a click
        await Task.Delay(1800);
        if (Equals(MarkButton.Content, done)) MarkButton.Content = MarkText;
    }

    private void ShowVoiceError(string message)
    {
        VoiceError.Text = message;
        VoiceError.Visibility = Visibility.Visible;
    }

    private void OnVerseDetected(DetectedVerse d)
    {
        VerseRangeResult? verse = d.Ref is not null
            ? _s.Bible.GetByRef(d.Ref, _translation)
            : _s.Bible.Lookup(d.Reference, _translation);

        var label = verse?.Reference ?? d.Reference;
        _shell.SetDetected(label);

        _detected = d;
        _detectedVerse = verse;

        DetRef.Text = label;
        DetText.Text = verse?.Text ?? "Verse text not found in this translation.";
        DetProject.IsEnabled = verse is not null;
        var isAi = d.Method != Methods.Explicit;
        AiBadge.Visibility = isAi || d.Repaired ? Visibility.Visible : Visibility.Collapsed;
        AiBadgeText.Text = d.Repaired ? "CORRECTED — check" : d.Method == Methods.SemanticAi ? "AI" : "AI · offline";
        DetectionCard.Visibility = Visibility.Visible;

        // While a video is playing, the microphone hears its soundtrack: never let that replace the video by itself.
        if (ModeAuto.IsChecked == true && verse is not null && _s.Projection.Current is not HsmProjector.Core.Projection.MediaSlide { IsVideo: true })
        {
            ProjectDetection(dismiss: false);
            // Leave the card up briefly so the operator sees what went out
            var shown = d;
            _ = Task.Delay(2000).ContinueWith(_ => Dispatcher.BeginInvoke(() => { if (_detected == shown) DismissDetection(); }));
        }
    }

    private void ProjectDetection(bool dismiss = true)
    {
        if (_detected is null || _detectedVerse is null) return;
        _s.Projection.ShowScripture(_detectedVerse.Reference, _detectedVerse.Text, _detectedVerse.Translation, _detected.Method);
        if (dismiss) DismissDetection();
    }

    private void DismissDetection()
    {
        _detected = null;
        _detectedVerse = null;
        DetectionCard.Visibility = Visibility.Collapsed;
    }

    private void OnDetProject(object sender, RoutedEventArgs e) => ProjectDetection();
    private void OnDetDismiss(object sender, RoutedEventArgs e) => DismissDetection();
}
