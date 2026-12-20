using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using HsmProjector.App.Audio;
using HsmProjector.Core.Bible;
using HsmProjector.Core.Songs;
using HsmProjector.Core.Storage;
using HsmProjector.Core.Voice;

namespace HsmProjector.App.Panels;

/// <summary>
/// Guided accuracy test: shows a reference, records the operator saying it, reads the recording with the live
/// recognition chain and scores it. Every recording and a session.json are saved so VoiceBench can replay them
/// against other models. Nothing here touches the projector.
/// </summary>
public partial class AccuracyTestWindow : Window
{
    private enum Mode { Idle, Recording, Working, Reviewing, Done }

    private readonly AppServices _s = AppServices.Current;
    private readonly IReadOnlyList<AccuracyPrompt> _prompts;
    private readonly AccuracySession _session = new();
    private readonly string _folder;
    private readonly string? _model;
    private readonly MemoryStream _pcm = new();
    private readonly DispatcherTimer _meter = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private IDisposable? _mic;
    private volatile float _peak;
    private int _index;
    private Mode _mode = Mode.Idle;

    public AccuracyTestWindow(int count = 50)
    {
        InitializeComponent();
        _prompts = AccuracyTest.BuildPrompts(_s.Bible, count, seed: (int)(DateTime.Now.Ticks % 100000));
        _model = _s.ResolveVoskModel();
        _folder = Path.Combine(AppPaths.UserDataDir, "accuracy", DateTime.Now.ToString("yyyyMMdd-HHmmss"));

        var device = _s.Settings.Current.MicrophoneDevice;
        _session.Device = _s.Mic.HasMicrophone ? _s.Mic.ResolveDeviceName(device) : "(none)";
        _session.Engine = "Vosk (grammar + free pass)";
        _session.Model = _model is null ? "(none)" : Path.GetFileName(_model);
        Mic.Text = $"Microphone: {_session.Device}   ·   Model: {_session.Model}";

        _meter.Tick += (_, _) => { Level.Value = Math.Min(1, Math.Sqrt(_peak)); _peak = 0; };
        Closed += (_, _) => { _meter.Stop(); StopMic(); };

        if (_model is null) { Fail("No speech model found (data/vosk-model-lgraph or data/vosk-model)."); return; }
        if (!_s.Mic.HasMicrophone) { Fail("No microphone found."); return; }
        if (_s.Voice.Active) { Fail("Turn voice detection off first — only one thing can use the microphone."); return; }
        ShowPrompt();
    }

    private void Fail(string message)
    {
        _mode = Mode.Done;
        Prompt.Text = "Can't start";
        State.Text = message;
        MainButton.IsEnabled = SkipButton.IsEnabled = FinishButton.IsEnabled = false;
    }

    private AccuracyPrompt Current => _prompts[_index];

    private void ShowPrompt()
    {
        _mode = Mode.Idle;
        Prompt.Text = Current.Display;
        State.Text = "Press Space, say it, press Space again";
        State.Foreground = (System.Windows.Media.Brush)FindResource("TextSecondary");
        Overall.Value = (double)_index / _prompts.Count;
        ProgressText.Text = $"{_index + 1} of {_prompts.Count}";
        MainButton.Content = "Start  (Space)";
        RedoButton.IsEnabled = false;
        SkipButton.IsEnabled = FinishButton.IsEnabled = MainButton.IsEnabled = true;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space) return;
        e.Handled = true;
        OnMain(this, new RoutedEventArgs());
    }

    private void OnMain(object sender, RoutedEventArgs e)
    {
        switch (_mode)
        {
            case Mode.Idle: StartRecording(); break;
            case Mode.Recording: _ = StopAndScoreAsync(); break;
            case Mode.Reviewing: Next(); break;
        }
    }

    private void StartRecording()
    {
        lock (_pcm) { _pcm.SetLength(0); }
        _peak = 0;
        try
        {
            _mic = _s.Mic.StartStreaming(_s.Settings.Current.MicrophoneDevice, (buf, n) =>
            {
                var p = (float)MicrophoneService.Peak(buf, n);
                if (p > _peak) _peak = p;
                lock (_pcm) _pcm.Write(buf, 0, n);
            }, err => Dispatcher.BeginInvoke(() => State.Text = err));
        }
        catch (Exception ex) { State.Text = $"Couldn't open the microphone: {ex.Message}"; return; }

        _meter.Start();
        _mode = Mode.Recording;
        State.Text = "● Recording… say the reference, then press Space";
        State.Foreground = (System.Windows.Media.Brush)FindResource("Red");
        MainButton.Content = "Done  (Space)";
        SkipButton.IsEnabled = FinishButton.IsEnabled = false;
    }

    private void StopMic()
    {
        _mic?.Dispose();
        _mic = null;
    }

    private async Task StopAndScoreAsync()
    {
        _mode = Mode.Working;
        await Task.Delay(350);                         // keep the tail of the last word
        StopMic();
        _meter.Stop();
        Level.Value = 0;
        State.Text = "Reading the recording…";
        State.Foreground = (System.Windows.Media.Brush)FindResource("TextSecondary");
        MainButton.IsEnabled = false;

        byte[] pcm;
        lock (_pcm) pcm = _pcm.ToArray();
        var prompt = Current;
        var sw = Stopwatch.StartNew();
        string heard;
        try { heard = await Task.Run(() => VoskEngine.RecognizeOffline(_model!, pcm)); }
        catch (Exception ex) { heard = ""; State.Text = $"Recognition failed: {ex.Message}"; }
        sw.Stop();

        var result = AccuracyTest.Score(prompt.Expected, heard, _s.Bible);
        var file = $"{_index + 1:00}_{prompt.Expected.Book}_{prompt.Expected.Chapter}_{prompt.Expected.Verse}.wav";
        Directory.CreateDirectory(_folder);
        File.WriteAllBytes(Path.Combine(_folder, file), WavUtil.FromPcm16(pcm, 16000));

        var item = _session.Items.FirstOrDefault(i => i.Index == _index + 1);
        if (item is null) { item = new AccuracyItem { Index = _index + 1 }; _session.Items.Add(item); }
        item.File = file; item.Expected = prompt.Display;
        item.Book = prompt.Expected.Book; item.Chapter = prompt.Expected.Chapter; item.Verse = prompt.Expected.Verse; item.EndVerse = prompt.Expected.EndVerse;
        item.Heard = heard; item.Got = result.Got is null ? "" : AccuracyTest.Format(result.Got, _s.Bible);
        item.Outcome = result.Outcome; item.RecognizeMs = (int)sw.ElapsedMilliseconds; item.Skipped = false;
        _session.Save(_folder);

        var ok = result.IsHit;
        State.Foreground = (System.Windows.Media.Brush)FindResource(ok ? "Green" : "Red");
        State.Text = ok ? $"✓ Understood: {item.Got}" : $"✗ {AccuracySession.Label(result.Outcome)} — understood: {(item.Got.Length == 0 ? "nothing" : item.Got)}";
        Report.Text = $"Heard: “{heard}”\n\n" + string.Join("\n", _session.Items.OrderByDescending(i => i.Index).Take(12)
            .Select(i => $"{(i.Skipped ? "–" : i.Outcome is AccuracyOutcome.Correct or AccuracyOutcome.Repaired ? "✓" : "✗")}  {i.Expected,-24} {(i.Skipped ? "skipped" : i.Heard)}"));

        _mode = Mode.Reviewing;
        MainButton.Content = _index + 1 >= _prompts.Count ? "See results  (Space)" : "Next  (Space)";
        MainButton.IsEnabled = RedoButton.IsEnabled = FinishButton.IsEnabled = SkipButton.IsEnabled = true;
        SkipButton.IsEnabled = false;
    }

    private void Next()
    {
        _index++;
        if (_index >= _prompts.Count) { Finish(); return; }
        ShowPrompt();
    }

    private void OnRedo(object sender, RoutedEventArgs e)
    {
        if (_mode == Mode.Reviewing) ShowPrompt();
    }

    private void OnSkip(object sender, RoutedEventArgs e)
    {
        if (_mode != Mode.Idle) return;
        _session.Items.RemoveAll(i => i.Index == _index + 1);
        _session.Items.Add(new AccuracyItem { Index = _index + 1, Expected = Current.Display, Skipped = true });
        _session.Save(_folder);
        Next();
    }

    private void OnFinish(object sender, RoutedEventArgs e)
    {
        if (_mode is Mode.Idle or Mode.Reviewing) Finish();
    }

    private void Finish()
    {
        _mode = Mode.Done;
        Overall.Value = 1;
        Prompt.Text = "Finished";
        State.Foreground = (System.Windows.Media.Brush)FindResource("TextSecondary");
        State.Text = "Results are below and saved with the recordings.";
        ProgressText.Text = "";
        _session.Items.Sort((a, b) => a.Index.CompareTo(b.Index));
        if (_session.Items.Count > 0) _session.Save(_folder);
        Report.Text = _session.Summarize() + (_session.Items.Count > 0 ? $"\n\nSaved to:\n{_folder}" : "");
        MainButton.Content = "Close";
        MainButton.Click -= OnMain;
        MainButton.Click += (_, _) => Close();
        MainButton.IsEnabled = true;
        RedoButton.IsEnabled = SkipButton.IsEnabled = FinishButton.IsEnabled = false;
        OpenFolder.Visibility = _session.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnOpenFolder(object sender, RoutedEventArgs e)
    {
        if (Directory.Exists(_folder)) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_folder}\"") { UseShellExecute = true });
    }
}
