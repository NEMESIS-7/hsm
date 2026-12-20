using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using HsmProjector.Core.Songs;

namespace HsmProjector.App.Panels;

/// <summary>
/// Search LRCLIB for a song's lyrics, preview how they will be split into slides, and hand the
/// chosen draft back to the song editor. Nothing is saved or projected here.
/// </summary>
public partial class LyricFinderWindow : Window
{
    private readonly AppServices _s = AppServices.Current;
    private CancellationTokenSource? _cts;

    public string ChosenTitle { get; private set; } = "";
    public string ChosenArtist { get; private set; } = "";
    /// <summary>Lyrics in editor format ([Verse 1] … [Chorus] …).</summary>
    public string ChosenLyrics { get; private set; } = "";

    /// <summary>Set when the lyrics were saved straight to the library (direct mode).</summary>
    public string? SavedSongId { get; private set; }
    /// <summary>Direct mode: the operator wants to adjust the lyrics in the song editor before saving.</summary>
    public bool WantsEditor { get; private set; }

    /// <param name="directSave">true = offer "Save to library" / "Edit first…" instead of handing text back to an open editor.</param>
    public LyricFinderWindow(string title, string artist, bool directSave = false)
    {
        InitializeComponent();
        if (directSave)
        {
            UseButton.Visibility = Visibility.Collapsed;
            SaveButton.Visibility = Visibility.Visible;
            EditFirstButton.Visibility = Visibility.Visible;
        }
        TitleBox.Text = title;
        ArtistBox.Text = artist;
        Status.Text = "Search to see matching songs.";
        Loaded += (_, _) =>
        {
            if (TitleBox.Text.Trim().Length > 0) OnSearch(this, new RoutedEventArgs());
            else TitleBox.Focus();
        };
        Closed += (_, _) => _cts?.Cancel();
    }

    private void OnBoxKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OnSearch(sender, e);
    }

    /// <summary>Lookup is allowed only when switched on AND the church has confirmed it holds a licence.</summary>
    private bool EnsureAllowed()
    {
        var lookup = _s.Settings.Current.LyricLookup;
        if (!lookup.OnlineLookupEnabled)
        {
            Status.Text = "Online lyric lookup is switched off in Settings.";
            return false;
        }
        if (lookup.ChurchHoldsLicence) return true;

        var ok = MessageBox.Show(this,
            "Song lyrics are copyrighted. Projecting them normally needs a licence (for example CCLI).\n\n" +
            "Does your church hold a licence that covers projecting song lyrics?\n\n" +
            "Choosing Yes records this in Settings; you can change it there any time.",
            "Licence check", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (ok != MessageBoxResult.Yes)
        {
            Status.Text = "Lookup stays off until the licence is confirmed.";
            return false;
        }
        lookup.ChurchHoldsLicence = true;
        _s.Settings.Save();
        return true;
    }

    private async void OnSearch(object? sender, RoutedEventArgs e)
    {
        if (_cts is not null) return;
        if (string.IsNullOrWhiteSpace(TitleBox.Text) && string.IsNullOrWhiteSpace(ArtistBox.Text))
        {
            Status.Text = "Enter a song title first.";
            return;
        }
        if (!EnsureAllowed()) return;

        _cts = new CancellationTokenSource();
        SearchButton.IsEnabled = false;
        Results.ItemsSource = null;
        Preview.Text = "";
        UseButton.IsEnabled = false;
        Status.Text = "Searching…";
        try
        {
            var found = await _s.Lyrics.SearchAsync(TitleBox.Text, ArtistBox.Text, _cts.Token);
            Results.ItemsSource = found;
            Status.Text = found.Count == 0
                ? "No lyrics found. Try a shorter title, or leave the artist blank — or type the lyrics yourself."
                : "";
            if (found.Count > 0) Results.SelectedIndex = Math.Max(0, LrclibService.PickBest(found, TitleBox.Text, ArtistBox.Text));
        }
        catch (OperationCanceledException) { Status.Text = "Cancelled."; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            Status.Text = "Couldn't reach the lyrics service — check the internet connection. You can still type the lyrics yourself.";
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            SearchButton.IsEnabled = true;
        }
    }

    private void OnResultSelected(object sender, SelectionChangedEventArgs e)
    {
        var has = Results.SelectedItem is LyricCandidate;
        Preview.Text = Results.SelectedItem is LyricCandidate c ? LyricsToSlides.Build(c.PlainLyrics) : "";
        UseButton.IsEnabled = SaveButton.IsEnabled = EditFirstButton.IsEnabled = has;
    }

    private void OnEditFirst(object sender, RoutedEventArgs e)
    {
        if (!Choose()) return;
        WantsEditor = true;
        DialogResult = true;
    }

    /// <summary>Save the chosen lyrics as a new library song (or reuse an identical existing one). Nothing is projected.</summary>
    private void OnSaveDirect(object sender, RoutedEventArgs e)
    {
        if (!Choose()) return;
        var existing = _s.Songs.List().FirstOrDefault(s =>
            SongIdentificationService.IsInLibrary(ChosenTitle, ChosenArtist, new[] { s }));
        SavedSongId = existing?.Id ?? _s.Songs.Save(null, ChosenTitle, "", ChosenArtist, ChosenLyrics).Id;
        DialogResult = true;
    }

    private bool Choose()
    {
        if (Results.SelectedItem is not LyricCandidate c) return false;
        ChosenTitle = c.Title;
        ChosenArtist = c.Artist;
        ChosenLyrics = LyricsToSlides.Build(c.PlainLyrics);
        return true;
    }

    private void OnUse(object sender, RoutedEventArgs e)
    {
        if (Results.SelectedItem is not LyricCandidate c) return;
        ChosenTitle = c.Title;
        ChosenArtist = c.Artist;
        ChosenLyrics = LyricsToSlides.Build(c.PlainLyrics);
        DialogResult = true;
    }
}
