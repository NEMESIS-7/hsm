using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using HsmProjector.Core.Services;

namespace HsmProjector.App.Panels;

public sealed record HistoryRow(HistoryItem Item)
{
    public string Time => Item.Timestamp.ToString("HH:mm:ss");
    public string Reference => Item.Reference;
    public string Preview => Item.Text.Replace('\n', ' ');
    public string Kind => Item.Type switch
    {
        HistoryType.Scripture => Item.Method == Methods.Manual ? "scripture" : $"scripture · {Item.Method}",
        HistoryType.Lyric => "song",
        _ => "announcement",
    };
}

public partial class HistoryPanel : UserControl, IPanel
{
    private readonly AppServices _s;
    private readonly IShell _shell;

    public HistoryPanel(AppServices services, IShell shell)
    {
        _s = services;
        _shell = shell;
        InitializeComponent();
        _s.History.Added += _ => Dispatcher.BeginInvoke(Refresh);
        _s.History.Cleared += () => Dispatcher.BeginInvoke(Refresh);
        Refresh();
    }

    public void OnActivated() => Refresh();
    public bool HandleKey(Key key, ModifierKeys modifiers, bool inTextInput) => false;

    private void Refresh()
    {
        var all = _s.History.List();
        IEnumerable<HistoryItem> view = all;
        if (FilterScripture?.IsChecked == true) view = all.Where(i => i.Type == HistoryType.Scripture);
        else if (FilterLyric?.IsChecked == true) view = all.Where(i => i.Type == HistoryType.Lyric);
        else if (FilterAnnc?.IsChecked == true) view = all.Where(i => i.Type == HistoryType.Announcement);

        var rows = view.Select(i => new HistoryRow(i)).ToList();
        List.ItemsSource = rows;
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        CountText.Text = all.Count == 1 ? "1 item this session" : $"{all.Count} items this session";
    }

    private void OnFilter(object sender, RoutedEventArgs e) { if (IsLoaded) Refresh(); }

    private void OnClear(object sender, RoutedEventArgs e) => _s.History.Clear();

    private void OnDouble(object sender, MouseButtonEventArgs e)
    {
        if (List.SelectedItem is HistoryRow row) Reproject(row.Item);
    }

    private void OnReproject(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is HistoryRow row) Reproject(row.Item);
    }

    private void Reproject(HistoryItem item)
    {
        switch (item.Type)
        {
            case HistoryType.Scripture:
                _s.Projection.ShowScripture(item.Reference, item.Text, _s.Bible.ListTranslations().FirstOrDefault() ?? "kjv", item.Method);
                break;
            case HistoryType.Announcement:
                _s.Projection.ShowAnnouncement(item.Reference, item.Text);
                break;
            case HistoryType.Lyric:
                // History keeps only the text of one slide; take the operator back to the song.
                var song = _s.Songs.List().FirstOrDefault(x => x.Title == item.Reference);
                if (song is not null) _shell.OpenSong(song.Id);
                break;
        }
    }
}
