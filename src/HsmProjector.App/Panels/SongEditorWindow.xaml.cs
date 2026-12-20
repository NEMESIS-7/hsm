using System.Windows;
using System.Windows.Controls;
using HsmProjector.Core.Services;

namespace HsmProjector.App.Panels;

public partial class SongEditorWindow : Window
{
    private readonly SongService _songs;
    private readonly Song? _existing;

    public string? SavedSongId { get; private set; }

    public SongEditorWindow(SongService songs, Song? existing)
    {
        _songs = songs;
        _existing = existing;
        InitializeComponent();

        if (existing is not null)
        {
            Heading.Text = "Edit song";
            TitleBox.Text = existing.Title;
            AuthorBox.Text = existing.Author;
            ArtistBox.Text = existing.Artist;
            LyricsBox.Text = SongService.ToRawLyrics(existing);
            DeleteButton.Visibility = Visibility.Visible;
        }
        TitleBox.Focus();
    }

    /// <summary>Open the online lyric finder as soon as the window appears (used from Song ID).</summary>
    public void OpenFinderOnShow() => Loaded += (_, _) => OnFindOnline(this, new RoutedEventArgs());

    private void OnFindOnline(object sender, RoutedEventArgs e)
    {
        var finder = new LyricFinderWindow(TitleBox.Text, ArtistBox.Text) { Owner = this };
        if (finder.ShowDialog() != true) return;

        if (LyricsBox.Text.Trim().Length > 0 &&
            MessageBox.Show(this, "Replace the lyrics already in the box?", "Find lyrics online",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        if (string.IsNullOrWhiteSpace(TitleBox.Text)) TitleBox.Text = finder.ChosenTitle;
        if (string.IsNullOrWhiteSpace(ArtistBox.Text)) ArtistBox.Text = finder.ChosenArtist;
        LyricsBox.Text = finder.ChosenLyrics;      // a draft — the operator reviews and saves
        LyricsBox.Focus();
        LyricsBox.ScrollToHome();
    }

    public void SetLyrics(string lyrics) => LyricsBox.Text = lyrics;

    /// <summary>Pre-fill a new song (e.g. from Song ID).</summary>
    public void Prefill(string title, string artist)
    {
        TitleBox.Text = title;
        ArtistBox.Text = artist;
        LyricsBox.Focus();
    }

    private void OnLyricsChanged(object sender, TextChangedEventArgs e)
    {
        var n = SongService.ParseLyrics(LyricsBox.Text).Count;
        SlideCount.Text = n == 1 ? "1 slide" : $"{n} slides";
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(TitleBox.Text))
        {
            MessageBox.Show(this, "Please give the song a title.", "Song", MessageBoxButton.OK, MessageBoxImage.Information);
            TitleBox.Focus();
            return;
        }
        if (SongService.ParseLyrics(LyricsBox.Text).Count == 0)
        {
            MessageBox.Show(this, "Add some lyrics first.", "Song", MessageBoxButton.OK, MessageBoxImage.Information);
            LyricsBox.Focus();
            return;
        }

        var saved = _songs.Save(_existing?.Id, TitleBox.Text.Trim(), AuthorBox.Text.Trim(), ArtistBox.Text.Trim(), LyricsBox.Text);
        SavedSongId = saved.Id;
        DialogResult = true;
    }

    private void OnDelete(object sender, RoutedEventArgs e)
    {
        if (_existing is null) return;
        var ok = MessageBox.Show(this, $"Delete \"{_existing.Title}\"? This cannot be undone.", "Delete song",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (ok != MessageBoxResult.Yes) return;
        _songs.Delete(_existing.Id);
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
