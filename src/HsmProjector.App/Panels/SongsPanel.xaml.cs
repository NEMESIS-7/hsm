using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using HsmProjector.Core.Services;
using HsmProjector.Core.Songs;

namespace HsmProjector.App.Panels;

public sealed record SongRow(Song Song)
{
    public string Title => Song.Number is { } n ? $"{n}. {Song.Title}" : Song.Title;
    public string Subtitle => string.Join(" · ", new[] { Song.Artist, Song.Author }.Where(s => !string.IsNullOrWhiteSpace(s)).DefaultIfEmpty($"{Song.Slides.Count} slides"));
}

public sealed record SlideRow(string Label, string Text, int Index, int Total)
{
    public string Number => $"{Index + 1} / {Total}";
}

public partial class SongsPanel : UserControl, IPanel
{
    private readonly AppServices _s;
    private readonly IShell _shell;
    private Song? _song;
    private bool _suppress;

    public SongsPanel(AppServices services, IShell shell)
    {
        _s = services;
        _shell = shell;
        InitializeComponent();
        _s.Songs.LibraryChanged += () => Dispatcher.BeginInvoke(() => { RefreshList(); ReloadCurrent(); });
        RefreshList();
    }

    private void OnAddToService(object sender, RoutedEventArgs e)
    {
        if (_song is null || _s.Plan.AddSong(_song.Id) is null) return;
        ServiceButton.Content = "✓ Added";
    }

    public void OnActivated() => RefreshList();

    public bool HandleKey(Key key, ModifierKeys modifiers, bool inTextInput)
    {
        if (_song is null || inTextInput || modifiers != ModifierKeys.None) return false;
        switch (key)
        {
            case Key.Right or Key.PageDown: Step(1); return true;
            case Key.Left or Key.PageUp: Step(-1); return true;
            case Key.Enter when SlideList.SelectedIndex >= 0: ProjectSlide(SlideList.SelectedIndex); return true;
        }
        return false;
    }

    /// <summary>Called when Song ID finds a library match, or from History.</summary>
    public void LoadSong(string id)
    {
        SearchBox.Text = "";
        RefreshList();
        var row = SongList.Items.OfType<SongRow>().FirstOrDefault(r => r.Song.Id == id);
        if (row is not null) SongList.SelectedItem = row;
    }

    // ── Library ─────────────────────────────────────────────────────────────────

    private void RefreshList()
    {
        _suppress = true;
        var keep = _song?.Id;
        var songs = _s.Songs.Search(SearchBox.Text);
        SongList.ItemsSource = songs.Select(s => new SongRow(s)).ToList();
        CountText.Text = $"{_s.Songs.Count} in library";
        if (keep is not null)
            SongList.SelectedItem = SongList.Items.OfType<SongRow>().FirstOrDefault(r => r.Song.Id == keep);
        _suppress = false;
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshList();
    }

    private void OnSongSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress || SongList.SelectedItem is not SongRow row) return;
        ShowSong(row.Song);
    }

    private void ShowSong(Song song)
    {
        _song = song;
        NoSong.Visibility = Visibility.Collapsed;
        SongHeader.Visibility = Visibility.Visible;
        SlideList.Visibility = Visibility.Visible;
        SongTitle.Text = song.Number is { } num ? $"{num}. {song.Title}" : song.Title;
        SongMeta.Text = string.Join(" · ", new[] { song.Artist, song.Author, $"{song.Slides.Count} slides" }.Where(x => !string.IsNullOrWhiteSpace(x)));

        _suppress = true;
        SlideList.ItemsSource = song.Slides.Select((sl, i) => new SlideRow(sl.Label, sl.Text, i, song.Slides.Count)).ToList();
        _suppress = false;
        ServiceButton.Content = "+ Service";
    }

    private void ReloadCurrent()
    {
        if (_song is null) return;
        var fresh = _s.Songs.GetById(_song.Id);
        if (fresh is null) { _song = null; NoSong.Visibility = Visibility.Visible; SongHeader.Visibility = Visibility.Collapsed; SlideList.Visibility = Visibility.Collapsed; }
        else ShowSong(fresh);
    }

    // ── Slides ──────────────────────────────────────────────────────────────────

    private void OnSlideSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress || SlideList.SelectedIndex < 0) return;
        ProjectSlide(SlideList.SelectedIndex);
    }

    private void ProjectSlide(int index)
    {
        if (_song is null || index < 0 || index >= _song.Slides.Count) return;
        var sl = _song.Slides[index];
        _s.Projection.ShowLyric(_song.Title, _song.Artist, sl.Label, sl.Text, index, _song.Slides.Count);
    }

    private void Step(int delta)
    {
        if (_song is null || _song.Slides.Count == 0) return;
        var next = Math.Clamp(SlideList.SelectedIndex + delta, 0, _song.Slides.Count - 1);
        if (next == SlideList.SelectedIndex) { ProjectSlide(next); return; }
        SlideList.SelectedIndex = next; // selection change projects
        SlideList.ScrollIntoView(SlideList.SelectedItem);
    }

    private void OnNext(object sender, RoutedEventArgs e) => Step(1);
    private void OnPrev(object sender, RoutedEventArgs e) => Step(-1);

    // ── Editing ─────────────────────────────────────────────────────────────────

    private void OnImportHymnal(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Import hymnal",
            Filter = "Hymnal pages (*.json)|*.json",
            InitialDirectory = _s.DataDir,
            FileName = "hymnal-pages.json",
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;

        HymnalReport report;
        try { report = HymnalParser.Parse(HymnalImporter.LoadPages(dialog.FileName)); }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this), $"Couldn't read that file: {ex.Message}", "Import hymnal", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var notes = report.Warnings.Count == 0 ? "" :
            $"\n\n{report.Warnings.Count} thing(s) to check afterwards:\n• " + string.Join("\n• ", report.Warnings.Take(8)) +
            (report.Warnings.Count > 8 ? $"\n… and {report.Warnings.Count - 8} more" : "");
        var ok = MessageBox.Show(Window.GetWindow(this),
            $"Found {report.Songs.Count} songs. Songs with the same hymnal number are replaced; nothing is projected.{notes}\n\nImport them?",
            "Import hymnal", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes);
        if (ok != MessageBoxResult.Yes) return;

        var result = HymnalImporter.Import(report.Songs, _s.Songs);
        RefreshList();
        MessageBox.Show(Window.GetWindow(this), $"Added {result.Added} songs, updated {result.Updated}. Type a number in the search box to jump to a song.",
            "Import hymnal", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void OnNewSong(object sender, RoutedEventArgs e) => OpenEditor(null);
    private void OnEdit(object sender, RoutedEventArgs e) { if (_song is not null) OpenEditor(_song); }

    private void OpenEditor(Song? song)
    {
        var win = new SongEditorWindow(_s.Songs, song) { Owner = Window.GetWindow(this) };
        if (win.ShowDialog() == true && win.SavedSongId is { } id) LoadSong(id);
    }
}
