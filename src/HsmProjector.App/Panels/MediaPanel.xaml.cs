using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using HsmProjector.App.Views;
using HsmProjector.Core.Services;
using Microsoft.Win32;

namespace HsmProjector.App.Panels;

public sealed record MediaTile(MediaItem Item, System.Windows.Media.Brush Fill, string UsedFor)
{
    public string Name => Item.Name;
    public Visibility VideoVisibility => Item.Kind == MediaKind.Video ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>Add background pictures and videos and choose which kind of slide each is used for.</summary>
public partial class MediaPanel : UserControl, IPanel
{
    private readonly AppServices _s;
    private bool _loading;

    public MediaPanel(AppServices services)
    {
        _s = services;
        InitializeComponent();
        Refresh();
    }

    public void OnActivated() => Refresh();
    public bool HandleKey(Key key, ModifierKeys modifiers, bool inTextInput) => false;

    private BackgroundSettings Choices => _s.Settings.Current.Backgrounds;
    private MediaItem? Selected => (Tiles.SelectedItem as MediaTile)?.Item;

    private void Refresh(string? select = null)
    {
        _loading = true;
        var keep = select ?? Selected?.Id;
        var tiles = _s.Media.Items().Select(m =>
        {
            var uses = new[] { (Choices.Songs, "Songs"), (Choices.Scripture, "Bible"), (Choices.Announcements, "Announcements") }
                .Where(u => u.Item1 == m.Id).Select(u => u.Item2);
            System.Windows.Media.Brush fill = m.Kind switch
            {
                MediaKind.BuiltIn => SlideHost.Gradient(m.Id),
                MediaKind.Image when SlideHost.LoadImage(m.Path, 240) is { } image => new ImageBrush(image) { Stretch = Stretch.UniformToFill },
                _ => SlideHost.Gradient(""),
            };
            return new MediaTile(m, fill, string.Join(" · ", uses));
        }).ToList();
        Tiles.ItemsSource = tiles;
        Tiles.SelectedItem = tiles.FirstOrDefault(t => t.Item.Id == keep);
        Dim.Value = Choices.Dim;
        DimText.Text = $"{Choices.Dim}%";
        DeleteButton.IsEnabled = Selected is { Kind: not MediaKind.BuiltIn };
        _loading = false;
    }

    private void OnSelected(object sender, SelectionChangedEventArgs e)
    {
        DeleteButton.IsEnabled = Selected is { Kind: not MediaKind.BuiltIn };
    }

    private void OnAdd(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Add background pictures or videos",
            Multiselect = true,
            Filter = "Pictures and videos|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.mp4;*.m4v;*.wmv;*.avi;*.mov|All files|*.*",
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        var added = dialog.FileNames.Select(_s.Media.Add).Where(m => m is not null).ToList();
        var failed = dialog.FileNames.Length - added.Count;
        Note.Text = (added.Count == 1 ? "1 file added." : $"{added.Count} files added.") + (failed > 0 ? $" {failed} could not be read." : "");
        Refresh(added.LastOrDefault()?.Id);
    }

    /// <summary>Save and let the projector pick the change up at once.</summary>
    private void Apply(string note)
    {
        _s.Settings.Save();
        Note.Text = note;
        Refresh();
    }

    private bool Chosen(out string id)
    {
        id = Selected?.Id ?? "";
        if (id.Length == 0) Note.Text = "Click a background first.";
        return id.Length > 0;
    }

    private void OnUseSongs(object sender, RoutedEventArgs e) { if (Chosen(out var id)) { Choices.Songs = id; Apply("Used for songs."); } }
    private void OnUseScripture(object sender, RoutedEventArgs e) { if (Chosen(out var id)) { Choices.Scripture = id; Apply("Used for Bible readings."); } }
    private void OnUseAnnouncements(object sender, RoutedEventArgs e) { if (Chosen(out var id)) { Choices.Announcements = id; Apply("Used for announcements."); } }

    private void OnUseAll(object sender, RoutedEventArgs e)
    {
        if (!Chosen(out var id)) return;
        Choices.Songs = Choices.Scripture = Choices.Announcements = id;
        Apply("Used for songs, Bible readings and announcements.");
    }

    private void OnClear(object sender, RoutedEventArgs e)
    {
        Choices.Songs = Choices.Scripture = Choices.Announcements = "";
        Apply("Backgrounds are off. Items with their own background in a service keep it.");
    }

    private void OnDelete(object sender, RoutedEventArgs e)
    {
        if (Selected is not { Kind: not MediaKind.BuiltIn } item) return;
        var ok = MessageBox.Show(Window.GetWindow(this), $"Delete “{item.Name}” from the app? The original file you added it from is not touched.",
            "Delete background", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (ok != MessageBoxResult.Yes) return;
        // A video that is playing holds its file open: take it off the screen before deleting.
        if (Choices.Songs == item.Id) Choices.Songs = "";
        if (Choices.Scripture == item.Id) Choices.Scripture = "";
        if (Choices.Announcements == item.Id) Choices.Announcements = "";
        _s.Settings.Save();
        Note.Text = _s.Media.Delete(item.Id) ? "Deleted." : "Couldn't delete it while it is on the screen. Blank the screen and try again.";
        Refresh();
    }

    private void OnDim(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        Choices.Dim = (int)Dim.Value;
        DimText.Text = $"{Choices.Dim}%";
        _s.Settings.Save();
    }
}
