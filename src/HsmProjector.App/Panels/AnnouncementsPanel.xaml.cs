using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using HsmProjector.Core.Services;

namespace HsmProjector.App.Panels;

public partial class AnnouncementsPanel : UserControl, IPanel
{
    private readonly AppServices _s;
    private Announcement? _current;
    private bool _suppress;

    public AnnouncementsPanel(AppServices services)
    {
        _s = services;
        InitializeComponent();
        Refresh();
    }

    public void OnActivated() => Refresh();
    public bool HandleKey(Key key, ModifierKeys modifiers, bool inTextInput) => false;

    private void Refresh()
    {
        _suppress = true;
        var items = _s.Announcements.List();
        List.ItemsSource = items;
        CountText.Text = items.Count == 1 ? "1 saved" : $"{items.Count} saved";
        if (_current is not null) List.SelectedItem = items.FirstOrDefault(a => a.Id == _current.Id);
        _suppress = false;
    }

    private void OnSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress || List.SelectedItem is not Announcement a) return;
        _current = a;
        EditorHeading.Text = "Edit announcement";
        TitleBox.Text = a.Title;
        BodyBox.Text = a.Body;
        DeleteButton.Visibility = Visibility.Visible;
        Note.Text = "";
    }

    private void OnNew(object sender, RoutedEventArgs e)
    {
        _current = null;
        _suppress = true;
        List.SelectedItem = null;
        _suppress = false;
        EditorHeading.Text = "New announcement";
        TitleBox.Text = "";
        BodyBox.Text = "";
        DeleteButton.Visibility = Visibility.Collapsed;
        Note.Text = "";
        TitleBox.Focus();
    }

    private bool Save()
    {
        if (string.IsNullOrWhiteSpace(TitleBox.Text) && string.IsNullOrWhiteSpace(BodyBox.Text))
        {
            Note.Text = "Enter a title or message first.";
            return false;
        }
        _current = _s.Announcements.Save(_current?.Id, TitleBox.Text.Trim(), BodyBox.Text.TrimEnd());
        EditorHeading.Text = "Edit announcement";
        DeleteButton.Visibility = Visibility.Visible;
        Refresh();
        return true;
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (Save()) Note.Text = "Saved.";
    }

    private void OnProject(object sender, RoutedEventArgs e)
    {
        // Project exactly what's in the editor — saving is optional.
        if (string.IsNullOrWhiteSpace(TitleBox.Text) && string.IsNullOrWhiteSpace(BodyBox.Text)) { Note.Text = "Nothing to project."; return; }
        _s.Projection.ShowAnnouncement(TitleBox.Text.Trim(), BodyBox.Text.TrimEnd());
        Note.Text = "Projected.";
    }

    private void OnAddToService(object sender, RoutedEventArgs e)
    {
        Note.Text = _s.Plan.AddAnnouncement(TitleBox.Text, BodyBox.Text) is null ? "Enter a title or message first." : "Added to the service.";
    }

    private void OnDelete(object sender, RoutedEventArgs e)
    {
        if (_current is null) return;
        var ok = MessageBox.Show(Window.GetWindow(this), $"Delete \"{_current.Title}\"?", "Delete announcement",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (ok != MessageBoxResult.Yes) return;
        _s.Announcements.Delete(_current.Id);
        OnNew(sender, e);
        Refresh();
    }
}
