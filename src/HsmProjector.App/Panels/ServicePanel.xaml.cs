using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using HsmProjector.Core.Services;

namespace HsmProjector.App.Panels;

public sealed record PlanRow(PlanItem Item, string Title, string Detail, string Live)
{
    private bool Heading => Item.Kind == PlanItemKind.Heading;
    public string Glyph => Item.Kind switch
    {
        PlanItemKind.Song => "",
        PlanItemKind.Scripture => "",
        PlanItemKind.Announcement => "",
        PlanItemKind.Media => "",
        _ => "",
    };
    public FontWeight Weight => Heading ? FontWeights.Bold : FontWeights.SemiBold;
    public double Size => Heading ? 11 : 13;
    public Visibility DetailVisibility => Detail.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>
/// The service screen: today's running order on the left, the chosen item's slides on the right. Choosing an item never
/// changes the projector; choosing a slide does. → walks through the whole service: slide by slide, then on to the next
/// item, which is shown here first and goes on screen at the following press.
/// </summary>
public partial class ServicePanel : UserControl, IPanel
{
    private readonly AppServices _s;
    private bool _suppress;
    private bool _presenting;
    private string? _liveId;
    private HsmProjector.Core.Projection.ProjectionSlide? _liveSlide;     // what that item put on the screen

    public ServicePanel(AppServices services)
    {
        _s = services;
        InitializeComponent();
        _s.Plan.Changed += () => Dispatcher.BeginInvoke(() => Refresh());
        // The "LIVE" marker means "this item is on the screen": it goes while something else is shown (including a black
        // screen) and comes back if that slide is restored.
        _s.Projection.SlideChanged += _ =>
        {
            if (!_presenting) Dispatcher.BeginInvoke(() => { if (_liveId is not null) Refresh(); });
        };
        // Video controls follow the projector's player while this screen is showing.
        var clock = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        clock.Tick += (_, _) => ShowTransport();
        IsVisibleChanged += (_, _) => { if (IsVisible) clock.Start(); else clock.Stop(); };
        Refresh();
    }

    private void ShowTransport()
    {
        var player = _s.Player;
        var show = player is { HasVideo: true } && _s.Projection.Current is HsmProjector.Core.Projection.MediaSlide { IsVideo: true };
        Transport.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        static string Clock(TimeSpan t) => $"{(int)t.TotalMinutes}:{t.Seconds:00}";
        var at = player!.VideoPosition;
        TimeText.Text = player.VideoLength is { } length
            // whole seconds, so that the three numbers always add up
            ? $"{Clock(at)} / {Clock(length)}    {Clock(TimeSpan.FromSeconds(Math.Max(0, (int)length.TotalSeconds - (int)at.TotalSeconds)))} left"
            : Clock(at);
        PlayButton.Content = player.VideoPlaying ? "Pause" : "Play";
    }

    private void OnPlayPause(object sender, RoutedEventArgs e) { _s.Player?.ToggleVideo(); ShowTransport(); }
    private void OnRestart(object sender, RoutedEventArgs e) { _s.Player?.RestartVideo(); ShowTransport(); }

    /// <summary>Pick a picture or video already in the library, or bring in a new file, and add it after the selected item.</summary>
    private void OnAddMedia(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = AddMediaButton };
        var browse = new MenuItem { Header = "Choose a file…" };
        browse.Click += (_, _) =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Add a video or picture to the service",
                Filter = "Pictures and videos|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.mp4;*.m4v;*.wmv;*.avi;*.mov|All files|*.*",
            };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            if (_s.Media.Add(dialog.FileName) is { } added) AddMediaItem(added.Id);
            else Note.Text = "That file couldn't be added.";
        };
        menu.Items.Add(browse);
        var existing = _s.Media.Items().Where(m => m.Kind != MediaKind.BuiltIn).ToList();
        if (existing.Count > 0) menu.Items.Add(new Separator());
        foreach (var media in existing)
        {
            var entry = new MenuItem { Header = (media.Name + (media.Kind == MediaKind.Video ? "  (video)" : "")).Replace("_", "__") };
            entry.Click += (_, _) => AddMediaItem(media.Id);
            menu.Items.Add(entry);
        }
        menu.IsOpen = true;
    }

    private void AddMediaItem(string mediaId)
    {
        if (_s.Plan.AddMedia(mediaId, Selected?.Id) is not { } item) return;
        Note.Text = $"Added {item.Title}.";
        Refresh(item.Id);
        ItemList.ScrollIntoView(ItemList.SelectedItem);
    }

    public void OnActivated() => Refresh();

    public bool HandleKey(Key key, ModifierKeys modifiers, bool inTextInput)
    {
        if (inTextInput || modifiers != ModifierKeys.None) return false;
        switch (key)
        {
            case Key.Right or Key.PageDown: Next(); return true;
            case Key.Left or Key.PageUp: Previous(); return true;
            case Key.Enter when SlideList.SelectedIndex >= 0: Present(SlideList.SelectedIndex); return true;
        }
        return false;
    }

    private PlanItem? Selected => (ItemList.SelectedItem as PlanRow)?.Item;

    // ── Lists ───────────────────────────────────────────────────────────────────

    /// <summary>Rebuild both lists, keeping the selection. Never projects.</summary>
    private void Refresh(string? select = null)
    {
        var keepItem = select ?? Selected?.Id;
        var keepSlide = select is null ? SlideList.SelectedIndex : -1;
        _suppress = true;
        var rows = _s.Plan.Items.Select(i =>
        {
            var (title, detail, missing) = _s.Plan.Describe(i);
            if (i.Kind == PlanItemKind.Heading) title = title.ToUpperInvariant();
            return new PlanRow(i, title, missing ? "⚠ " + detail : detail, i.Id == _liveId && Equals(_s.Projection.Current, _liveSlide) ? "● LIVE" : "");
        }).ToList();
        ItemList.ItemsSource = rows;
        ItemList.SelectedItem = rows.FirstOrDefault(r => r.Item.Id == keepItem);
        NameText.Text = _s.Plan.Name;
        CountText.Text = rows.Count == 1 ? "1 item" : $"{rows.Count} items";
        EmptyHint.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowSlides();
        if (keepSlide >= 0 && keepSlide < SlideList.Items.Count) SlideList.SelectedIndex = keepSlide;
        _suppress = false;
    }

    private void ShowSlides()
    {
        var item = Selected;
        BackgroundButton.IsEnabled = item is { Kind: not PlanItemKind.Heading and not PlanItemKind.Media };
        if (item is null)
        {
            ItemTitle.Text = "Run the service";
            ItemDetail.Text = "Choose an item on the left.";
            SlideList.ItemsSource = null;
            return;
        }
        var (title, detail, _) = _s.Plan.Describe(item);
        ItemTitle.Text = title;
        var background = item.Background == BackgroundRules.NoBackground ? "no background" : _s.Media.Find(item.Background)?.Name;
        ItemDetail.Text = background is null ? detail : $"{detail} · {(item.Background == BackgroundRules.NoBackground ? background : "background: " + background)}";
        SlideList.ItemsSource = _s.Plan.Slides(item);
    }

    private void OnItemSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress) return;
        _suppress = true;
        ShowSlides();
        _suppress = false;
    }

    // ── Running ─────────────────────────────────────────────────────────────────

    private void OnSlideSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress || SlideList.SelectedIndex < 0) return;
        Present(SlideList.SelectedIndex);
    }

    private void Present(int index)
    {
        if (Selected is not { } item) return;
        _presenting = true;
        var shown = _s.Plan.Present(item, index, _s.Projection);
        _presenting = false;
        if (shown) Note.Text = "";
        if (!shown) return;
        var changedItem = _liveId != item.Id;
        _liveId = item.Id;
        _liveSlide = _s.Projection.Current;
        if (changedItem || (ItemList.SelectedItem as PlanRow)?.Live.Length == 0) Refresh();
    }

    private void Next()
    {
        if (SlideList.SelectedIndex < SlideList.Items.Count - 1)
        {
            SlideList.SelectedIndex++;                       // projects
            SlideList.ScrollIntoView(SlideList.SelectedItem);
        }
        else MoveItem(+1);
    }

    private void Previous()
    {
        if (SlideList.SelectedIndex > 0)
        {
            SlideList.SelectedIndex--;
            SlideList.ScrollIntoView(SlideList.SelectedItem);
        }
        else MoveItem(-1);
    }

    /// <summary>Select the neighbouring item that has something to show (headings are skipped). Projects nothing.</summary>
    private void MoveItem(int step)
    {
        var rows = ItemList.Items.OfType<PlanRow>().ToList();
        for (var i = ItemList.SelectedIndex + step; i >= 0 && i < rows.Count; i += step)
        {
            if (_s.Plan.Slides(rows[i].Item).Count == 0) continue;
            ItemList.SelectedIndex = i;
            ItemList.ScrollIntoView(ItemList.SelectedItem);
            Note.Text = "Press → again to put it on the screen.";
            return;
        }
        Note.Text = step > 0 ? "End of the service." : "Start of the service.";
    }

    /// <summary>Give the selected item its own background. If it is on the screen, the change shows at once.</summary>
    private void OnBackground(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } item) return;
        var menu = new ContextMenu { PlacementTarget = BackgroundButton };
        void Choice(string label, string id)
        {
            var entry = new MenuItem { Header = label.Replace("_", "__"), IsChecked = item.Background == id };
            entry.Click += (_, _) =>
            {
                var live = _liveId == item.Id;
                var slide = SlideList.SelectedIndex;
                _s.Plan.SetBackground(item.Id, id);
                Refresh(item.Id);
                if (slide >= 0 && slide < SlideList.Items.Count)
                {
                    _suppress = true;
                    SlideList.SelectedIndex = slide;
                    _suppress = false;
                    if (live) Present(slide);
                }
            };
            menu.Items.Add(entry);
        }
        Choice("Same as other " + (item.Kind switch { PlanItemKind.Song => "songs", PlanItemKind.Scripture => "Bible readings", _ => "announcements" }), "");
        Choice("No background", BackgroundRules.NoBackground);
        menu.Items.Add(new Separator());
        foreach (var media in _s.Media.Items()) Choice(media.Name + (media.Kind == MediaKind.Video ? "  (video)" : ""), media.Id);
        menu.IsOpen = true;
    }

    private void OnNext(object sender, RoutedEventArgs e) => Next();
    private void OnPrev(object sender, RoutedEventArgs e) => Previous();

    // ── Building the plan ───────────────────────────────────────────────────────

    private void OnAddTextChanged(object sender, TextChangedEventArgs e) =>
        AddHint.Visibility = AddBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void OnAddKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        OnAdd(sender, e);
    }

    private void OnAdd(object sender, RoutedEventArgs e)
    {
        var text = AddBox.Text.Trim();
        if (text.Length == 0) { Note.Text = "Type a verse or a song title first."; return; }
        var item = _s.Plan.AddFromText(text, _s.Settings.Current.Translations.Default, Selected?.Id);
        if (item is null) { Note.Text = $"Nothing found for “{text}” in the Bible or your songs."; return; }
        AddBox.Clear();
        Note.Text = $"Added {item.Title}.";
        Refresh(item.Id);
        ItemList.ScrollIntoView(ItemList.SelectedItem);
    }

    private void OnAddHeading(object sender, RoutedEventArgs e)
    {
        var item = _s.Plan.AddHeading(AddBox.Text, Selected?.Id);
        if (item is null) { Note.Text = "Type the heading's words first, for example “Worship”."; return; }
        AddBox.Clear();
        Note.Text = "";
        Refresh(item.Id);
    }

    private void OnUp(object sender, RoutedEventArgs e) { if (Selected is { } i) _s.Plan.Move(i.Id, -1); }
    private void OnDown(object sender, RoutedEventArgs e) { if (Selected is { } i) _s.Plan.Move(i.Id, +1); }

    private void OnRemove(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } item) return;
        var index = ItemList.SelectedIndex;
        _s.Plan.Remove(item.Id);
        var rest = _s.Plan.Items;
        Refresh(rest.Count == 0 ? null : rest[Math.Min(index, rest.Count - 1)].Id);
    }

    // ── Whole services ──────────────────────────────────────────────────────────

    private bool Confirm(string question) =>
        _s.Plan.Items.Count == 0 ||
        MessageBox.Show(Window.GetWindow(this), question, "Service", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    private void OnNew(object sender, RoutedEventArgs e)
    {
        if (!Confirm("Start an empty service? The current one is only kept if you saved it with “Save as”.")) return;
        _s.Plan.New();
        Note.Text = "";
    }

    private void OnOpen(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = OpenButton };
        foreach (var name in _s.Plan.Saved())
        {
            var item = new MenuItem { Header = name.Replace("_", "__") };    // "_" would otherwise mark a shortcut letter
            item.Click += (_, _) =>
            {
                if (Confirm($"Open “{name}”? It replaces what is in the service now.")) _s.Plan.Open(name);
            };
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "Nothing saved yet", IsEnabled = false });
        menu.IsOpen = true;
    }

    private void OnSaveAs(object sender, RoutedEventArgs e)
    {
        SaveRow.Visibility = Visibility.Visible;
        SaveName.Text = _s.Plan.Name;
        SaveName.Focus();
        SaveName.SelectAll();
    }

    private void OnSaveNameKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; OnSaveConfirm(sender, e); }
        else if (e.Key == Key.Escape) { e.Handled = true; OnSaveCancel(sender, e); }
    }

    private void OnSaveConfirm(object sender, RoutedEventArgs e)
    {
        if (!_s.Plan.SaveAs(SaveName.Text)) { Note.Text = "Give the service a name."; return; }
        SaveRow.Visibility = Visibility.Collapsed;
        Note.Text = $"Saved as “{_s.Plan.Name}”.";
    }

    private void OnSaveCancel(object sender, RoutedEventArgs e) => SaveRow.Visibility = Visibility.Collapsed;
}
