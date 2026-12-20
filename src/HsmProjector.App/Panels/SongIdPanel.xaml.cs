using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using HsmProjector.App.Audio;
using HsmProjector.Core.Songs;
using HsmProjector.Core.Voice;

namespace HsmProjector.App.Panels;

public sealed record MatchRow(string SongId, string Title, string Detail, double Score)
{
    public string Percent => $"{Math.Round(Score * 100)}%";
}

public partial class SongIdPanel : UserControl, IPanel
{
    private static readonly TimeSpan ListenFor = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan LyricListenFor = TimeSpan.FromSeconds(12);

    private readonly AppServices _s;
    private readonly IShell _shell;
    private CancellationTokenSource? _cts;
    private IdResult? _found;
    private string _lyricText = "";

    public SongIdPanel(AppServices services, IShell shell)
    {
        _s = services;
        _shell = shell;
        InitializeComponent();
        _s.SongId.StatusChanged += st => Dispatcher.BeginInvoke(() => ShowStatus(st));
        RefreshMatches(null);
    }

    public void OnActivated() => RefreshMatches(ManualBox.Text);
    public bool HandleKey(Key key, ModifierKeys modifiers, bool inTextInput) => false;

    private bool Busy => _cts is not null;

    private void SetBusy(bool busy)
    {
        ListenButton.IsEnabled = !busy;
        LyricButton.IsEnabled = !busy;
        CancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        ListenProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    // ── Tiers 1–2: fingerprint ──────────────────────────────────────────────────

    private async void OnListen(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        if (_s.Voice.Active)
        {
            StatusText.Text = "Turn off voice detection first — the microphone is in use.";
            return;
        }
        if (!_s.Mic.HasMicrophone) { StatusText.Text = "No microphone found."; return; }

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        SetBusy(true);
        ResultCard.Visibility = Visibility.Collapsed;
        StatusText.Text = "Listening…";
        var progress = RunProgress(ListenFor, ct);

        try
        {
            var wav = await _s.Mic.RecordWavAsync(_s.Settings.Current.MicrophoneDevice, ListenFor, ct);
            await progress;
            ListenProgress.IsIndeterminate = true;
            StatusText.Text = "Identifying…";

            var result = await _s.SongId.IdentifyAsync(wav, _s.Settings.Current, _s.Songs.List(), ct);
            ShowResult(result);
        }
        catch (OperationCanceledException) { StatusText.Text = "Cancelled."; }
        catch (Exception ex) { StatusText.Text = $"Song ID failed: {ex.Message}"; }
        finally
        {
            ListenProgress.IsIndeterminate = false;
            _cts?.Dispose();
            _cts = null;
            SetBusy(false);
        }
    }

    private async Task RunProgress(TimeSpan total, CancellationToken ct)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        ListenProgress.IsIndeterminate = false;
        ListenProgress.Value = 0;
        while (sw.Elapsed < total && !ct.IsCancellationRequested)
        {
            ListenProgress.Value = sw.Elapsed / total * 100;
            await Task.Delay(100);
        }
    }

    private void ShowStatus(IdStatus st)
    {
        StatusText.Text = st.State switch
        {
            IdState.Processing => $"Tier {st.Tier}: asking ACRCloud…",
            IdState.Escalating when st.Tier == 2 => "Not found — trying Shazam…",
            IdState.Escalating => "Audio ID found nothing — try listening for lyrics, or search below.",
            IdState.Error => "Something went wrong.",
            _ => StatusText.Text,
        };
    }

    private void ShowResult(IdResult r)
    {
        _found = r.Found ? r : null;
        if (!r.Found)
        {
            StatusText.Text = (string.IsNullOrWhiteSpace(r.Notes) ? "Couldn't identify the song from audio." : r.Notes)
                + " You can also listen for lyrics, or search below.";
            ResultCard.Visibility = Visibility.Collapsed;
            return;
        }

        StatusText.Text = $"Identified (tier {r.Tier}).";
        ResultTitle.Text = r.Title;
        ResultArtist.Text = r.Artist;
        ResultMeta.Text = (string.IsNullOrWhiteSpace(r.Album) ? "" : r.Album + " · ") + (r.InLibrary ? "In your library" : "Not in your library");
        OpenLibraryButton.Visibility = r.InLibrary ? Visibility.Visible : Visibility.Collapsed;
        AddLibraryButton.Visibility = r.InLibrary ? Visibility.Collapsed : Visibility.Visible;
        FindOnlineButton.Visibility = AddLibraryButton.Visibility;
        ResultCard.Visibility = Visibility.Visible;

        // Also pre-fill the manual search so the operator can pick a library entry
        ManualBox.Text = r.Title;
    }

    private void OnCancelListen(object sender, RoutedEventArgs e) => _cts?.Cancel();

    private void OnOpenFound(object sender, RoutedEventArgs e)
    {
        if (_found is null) return;
        var song = _s.Songs.List().FirstOrDefault(x => x.Title.Equals(_found.Title, StringComparison.OrdinalIgnoreCase));
        if (song is not null) _shell.OpenSong(song.Id);
    }

    private void OnAddFound(object sender, RoutedEventArgs e)
    {
        if (_found is null) return;
        var win = new SongEditorWindow(_s.Songs, null) { Owner = Window.GetWindow(this) };
        win.Prefill(_found.Title, _found.Artist);
        if (win.ShowDialog() == true && win.SavedSongId is { } id) _shell.OpenSong(id);
    }

    private void OnFindFoundOnline(object sender, RoutedEventArgs e)
    {
        if (_found is null) return;
        // Straight to the lyrics: no empty editor in between. "Edit first…" opens the editor with the lyrics filled in.
        var finder = new LyricFinderWindow(_found.Title, _found.Artist, directSave: true) { Owner = Window.GetWindow(this) };
        if (finder.ShowDialog() != true) return;

        if (finder.SavedSongId is { } saved) { _shell.OpenSong(saved); return; }
        if (finder.WantsEditor)
        {
            var win = new SongEditorWindow(_s.Songs, null) { Owner = Window.GetWindow(this) };
            win.Prefill(finder.ChosenTitle, finder.ChosenArtist);
            win.SetLyrics(finder.ChosenLyrics);
            if (win.ShowDialog() == true && win.SavedSongId is { } id) _shell.OpenSong(id);
        }
    }

    // ── Tier 3: lyrics by speech ────────────────────────────────────────────────

    private async void OnListenLyrics(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        if (_s.Voice.Active) { StatusText.Text = "Turn off voice detection first — the microphone is in use."; return; }
        var model = _s.ResolveVoskModel();
        if (model is null)
        {
            LyricTranscript.Text = "No Vosk speech model found (data/vosk-model). Use the search box below instead.";
            return;
        }
        if (!_s.Mic.HasMicrophone) { LyricTranscript.Text = "No microphone found."; return; }

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        SetBusy(true);
        _lyricText = "";
        LyricTranscript.Text = "Listening…";
        var progress = RunProgress(LyricListenFor, ct);

        // Free-vocabulary recognition (the Bible grammar would reject lyrics)
        using var engine = new VoskEngine(model, bibleGrammar: false);
        IDisposable? mic = null;
        try
        {
            string partial = "";
            engine.Transcript += (text, isFinal) => Dispatcher.BeginInvoke(() =>
            {
                if (isFinal) { _lyricText = (_lyricText + " " + text).Trim(); partial = ""; }
                else partial = text;
                var shown = (_lyricText + " " + partial).Trim();
                LyricTranscript.Text = shown.Length == 0 ? "Listening…" : shown;
                RefreshMatches(shown);
            });

            if (!await engine.StartAsync(ct)) { LyricTranscript.Text = "Speech engine could not start."; return; }
            mic = _s.Mic.StartStreaming(_s.Settings.Current.MicrophoneDevice, (b, n) => engine.PushAudio(b, n),
                err => Dispatcher.BeginInvoke(() => LyricTranscript.Text = err));

            await progress;
            mic.Dispose(); mic = null;
            await engine.StopAsync();
            await Task.Delay(150); // let the final result flush through the dispatcher
            var final = LyricTranscript.Text;
            if (final == "Listening…") LyricTranscript.Text = "Didn't catch any words — try again closer to the source.";
        }
        catch (OperationCanceledException) { LyricTranscript.Text = "Cancelled."; }
        catch (Exception ex) { LyricTranscript.Text = $"Lyric listening failed: {ex.Message}"; }
        finally
        {
            mic?.Dispose();
            _cts?.Dispose();
            _cts = null;
            SetBusy(false);
        }
    }

    // ── Library search / matches ────────────────────────────────────────────────

    private void OnManualChanged(object sender, TextChangedEventArgs e)
    {
        ManualHint.Visibility = ManualBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshMatches(ManualBox.Text);
    }

    /// <summary>Show title matches for the query; if it's a long phrase also match lyric text.</summary>
    private void RefreshMatches(string? query)
    {
        var rows = new List<MatchRow>();
        if (!string.IsNullOrWhiteSpace(query))
        {
            var words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
            if (words >= 4)
                rows.AddRange(_s.LyricSearch.MatchSlides(query, 8)
                    .Select(m => new MatchRow(m.SongId, m.SongTitle, $"{m.Label}: {m.Text.Replace('\n', ' ')}", m.Score)));
            if (rows.Count == 0)
                rows.AddRange(_s.LyricSearch.SearchSongs(query)
                    .Select(m => new MatchRow(m.Song.Id, m.Song.Title, m.Song.Artist, m.Score)));
        }
        else
        {
            rows.AddRange(_s.LyricSearch.SearchSongs(null).Select(m => new MatchRow(m.Song.Id, m.Song.Title, m.Song.Artist, 0)));
        }

        // Keep the best row per song
        rows = rows.GroupBy(r => r.SongId).Select(g => g.OrderByDescending(r => r.Score).First()).OrderByDescending(r => r.Score).ToList();
        Matches.ItemsSource = rows;
        ResultsEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnMatchOpen(object sender, MouseButtonEventArgs e) => OpenSelectedMatch();
    private void OnMatchOpenClick(object sender, RoutedEventArgs e) => OpenSelectedMatch();

    private void OpenSelectedMatch()
    {
        if (Matches.SelectedItem is MatchRow row) _shell.OpenSong(row.SongId);
    }
}
