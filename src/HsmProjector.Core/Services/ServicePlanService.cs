using HsmProjector.Core.Bible;
using HsmProjector.Core.Projection;
using HsmProjector.Core.Storage;

namespace HsmProjector.Core.Services;

public enum PlanItemKind { Heading, Song, Scripture, Announcement, Media }

/// <summary>One entry in the running order of a service.</summary>
public sealed class PlanItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public PlanItemKind Kind { get; set; }
    /// <summary>Song title, verse reference, announcement title or heading text.</summary>
    public string Title { get; set; } = "";
    public string SongId { get; set; } = "";
    public string Translation { get; set; } = "";
    /// <summary>Announcement text (a copy, so later edits to saved announcements don't change a planned service).</summary>
    public string Body { get; set; } = "";
    /// <summary>For a picture or video item: its id in the media library.</summary>
    public string MediaId { get; set; } = "";
    /// <summary>This item's own background id; "" = the default for its type, "none" = none.</summary>
    public string Background { get; set; } = "";
}

/// <summary>One thing that can be put on the screen from a plan item.</summary>
public sealed record PlanSlide(string Label, string Text);

/// <summary>
/// The service schedule: songs, Bible readings, announcements and headings in the order they happen. The service being
/// worked on is saved after every change, so it survives a restart; named copies can be saved and reopened.
/// </summary>
public sealed class ServicePlanService
{
    private sealed class PlanFile
    {
        public string Name { get; set; } = "";
        public List<PlanItem> Items { get; set; } = new();
    }

    public const string DefaultName = "Sunday service";

    private readonly SongService _songs;
    private readonly BibleService _bible;
    private readonly MediaLibrary? _media;
    private readonly string _folder;
    private readonly JsonStore<PlanFile> _current;
    private readonly object _lock = new();
    private PlanFile _plan;

    public event Action? Changed;

    public ServicePlanService(SongService songs, BibleService bible, string? folder = null, MediaLibrary? media = null)
    {
        _media = media;
        _songs = songs;
        _bible = bible;
        _folder = folder ?? AppPaths.UserDataDir;
        var path = Path.Combine(_folder, "service.json");
        var existed = File.Exists(path);
        _current = new JsonStore<PlanFile>(path);
        _plan = _current.Load();
        if (_plan.Name.Length == 0) _plan.Name = DefaultName;
        if (!existed) ImportOldSetlist();
        _songs.LibraryChanged += () => Changed?.Invoke();
        if (_media is not null) _media.Changed += () => Changed?.Invoke();
    }

    public string Name { get { lock (_lock) return _plan.Name; } }

    public IReadOnlyList<PlanItem> Items { get { lock (_lock) return _plan.Items.ToList(); } }

    // ── Building the plan ───────────────────────────────────────────────────────

    /// <summary>Add a song after the item <paramref name="afterId"/> (or at the end). Null if there is no such song.</summary>
    public PlanItem? AddSong(string songId, string? afterId = null)
    {
        var song = _songs.GetById(songId);
        return song is null ? null : Insert(new PlanItem { Kind = PlanItemKind.Song, Title = song.Title, SongId = song.Id }, afterId);
    }

    /// <summary>Add a reading such as "John 3:16" or "Psalm 23:1-6". Null if the Bible has no such passage.</summary>
    public PlanItem? AddScripture(string reference, string? translation = null, string? afterId = null)
    {
        var verse = _bible.Lookup(reference, translation);
        return verse is null ? null
            : Insert(new PlanItem { Kind = PlanItemKind.Scripture, Title = verse.Reference, Translation = verse.Translation }, afterId);
    }

    public PlanItem? AddAnnouncement(string title, string body, string? afterId = null) =>
        string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(body) ? null
            : Insert(new PlanItem { Kind = PlanItemKind.Announcement, Title = title.Trim(), Body = body.TrimEnd() }, afterId);

    /// <summary>Add a picture or video from the media library as its own item. Null for built-in gradients or unknown ids.</summary>
    public PlanItem? AddMedia(string mediaId, string? afterId = null)
    {
        var media = _media?.Find(mediaId);
        return media is { Kind: MediaKind.Image or MediaKind.Video }
            ? Insert(new PlanItem { Kind = PlanItemKind.Media, Title = media.Name, MediaId = media.Id }, afterId)
            : null;
    }

    public PlanItem? AddHeading(string title, string? afterId = null) =>
        string.IsNullOrWhiteSpace(title) ? null : Insert(new PlanItem { Kind = PlanItemKind.Heading, Title = title.Trim() }, afterId);

    /// <summary>
    /// Add whatever was typed: a Bible reference if it is one, otherwise the library song that best matches the words.
    /// </summary>
    public PlanItem? AddFromText(string text, string? translation = null, string? afterId = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim();
        // A song title can look like a reference ("John 3 16"-style titles are rare; hymn numbers are not): an exact
        // title wins, then a reference, then a partial title.
        var exact = _songs.List().FirstOrDefault(s => s.Title.Equals(t, StringComparison.CurrentCultureIgnoreCase));
        if (exact is not null) return AddSong(exact.Id, afterId);
        if (t.Any(char.IsDigit) && AddScripture(t, translation, afterId) is { } verse) return verse;
        var found = _songs.Search(t).FirstOrDefault();
        return found is not null ? AddSong(found.Id, afterId) : AddScripture(t, translation, afterId);
    }

    private PlanItem Insert(PlanItem item, string? afterId)
    {
        lock (_lock)
        {
            var i = afterId is null ? -1 : _plan.Items.FindIndex(x => x.Id == afterId);
            if (i < 0) _plan.Items.Add(item); else _plan.Items.Insert(i + 1, item);
            _current.Save(_plan);
        }
        Changed?.Invoke();
        return item;
    }

    /// <summary>Give one item its own background ("" = back to the default for its type).</summary>
    public bool SetBackground(string id, string background) => Edit(items =>
    {
        var item = items.FirstOrDefault(x => x.Id == id);
        if (item is null) return false;
        item.Background = background ?? "";
        return true;
    });

    public bool Remove(string id) => Edit(items => items.RemoveAll(x => x.Id == id) > 0);

    /// <summary>Move an item up (−1) or down (+1) one place.</summary>
    public bool Move(string id, int delta) => Edit(items =>
    {
        var i = items.FindIndex(x => x.Id == id);
        var j = i + delta;
        if (i < 0 || j < 0 || j >= items.Count) return false;
        (items[i], items[j]) = (items[j], items[i]);
        return true;
    });

    private bool Edit(Func<List<PlanItem>, bool> change)
    {
        lock (_lock)
        {
            if (!change(_plan.Items)) return false;
            _current.Save(_plan);
        }
        Changed?.Invoke();
        return true;
    }

    // ── Whole services ──────────────────────────────────────────────────────────

    public void New(string? name = null)
    {
        lock (_lock)
        {
            _plan = new PlanFile { Name = string.IsNullOrWhiteSpace(name) ? DefaultName : name.Trim() };
            _current.Save(_plan);
        }
        Changed?.Invoke();
    }

    private string SavedFolder => Path.Combine(_folder, "services");

    private static string FileName(string name) =>
        string.Concat(name.Trim().Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '-' : c)).Trim('.', ' ');

    /// <summary>Keep a named copy of the current service. Saving under an existing name replaces it.</summary>
    public bool SaveAs(string name)
    {
        var file = FileName(name ?? "");
        if (file.Length == 0) return false;
        lock (_lock)
        {
            _plan.Name = name!.Trim();
            _current.Save(_plan);
            new JsonStore<PlanFile>(Path.Combine(SavedFolder, file + ".json")).Save(_plan);
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>Names of saved services, most recently saved first.</summary>
    public IReadOnlyList<string> Saved() =>
        Directory.Exists(SavedFolder)
            ? new DirectoryInfo(SavedFolder).GetFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc)
                .Select(f => Path.GetFileNameWithoutExtension(f.Name)).ToList()
            : Array.Empty<string>();

    /// <summary>Replace the current service with a saved one.</summary>
    public bool Open(string name)
    {
        var path = Path.Combine(SavedFolder, FileName(name) + ".json");
        if (!File.Exists(path)) return false;
        lock (_lock)
        {
            var loaded = new JsonStore<PlanFile>(path).Load();
            if (loaded.Name.Length == 0) loaded.Name = name;
            _plan = loaded;
            _current.Save(_plan);
        }
        Changed?.Invoke();
        return true;
    }

    // ── Showing items ───────────────────────────────────────────────────────────

    /// <summary>Current title of an item, a short description, and whether its content can no longer be found.</summary>
    public (string Title, string Detail, bool Missing) Describe(PlanItem item)
    {
        switch (item.Kind)
        {
            case PlanItemKind.Song:
                var song = _songs.GetById(item.SongId);
                return song is null ? (item.Title, "Song no longer in the library", true)
                    : (song.Number is { } n ? $"{n}. {song.Title}" : song.Title, song.Slides.Count == 1 ? "Song · 1 slide" : $"Song · {song.Slides.Count} slides", false);
            case PlanItemKind.Scripture:
                return Passage(item) is null ? (item.Title, "Passage not found in this translation", true)
                    : (item.Title, $"Bible · {item.Translation.ToUpperInvariant()}", false);
            case PlanItemKind.Media:
                return _media?.Find(item.MediaId) is { } m
                    ? (item.Title, m.Kind == MediaKind.Video ? "Video · plays with sound" : "Picture", false)
                    : (item.Title, "File no longer in the media library", true);
            case PlanItemKind.Announcement:
                return (item.Title.Length > 0 ? item.Title : "Announcement", "Announcement", false);
            default:
                return (item.Title, "", false);
        }
    }

    private VerseRangeResult? Passage(PlanItem item) =>
        _bible.Lookup(item.Title, _bible.HasTranslation(item.Translation) ? item.Translation : null);

    public IReadOnlyList<PlanSlide> Slides(PlanItem item)
    {
        switch (item.Kind)
        {
            case PlanItemKind.Song:
                return _songs.GetById(item.SongId)?.Slides.Select(s => new PlanSlide(s.Label, s.Text)).ToList()
                       ?? (IReadOnlyList<PlanSlide>)Array.Empty<PlanSlide>();
            case PlanItemKind.Scripture:
                if (Passage(item) is not { } verse) return Array.Empty<PlanSlide>();
                var pages = VerseSplitter.Split(verse.Text);
                return pages.Select((p, i) => new PlanSlide(pages.Count == 1 ? verse.Reference : $"{verse.Reference}  ({i + 1}/{pages.Count})", p)).ToList();
            case PlanItemKind.Media:
                return _media?.Find(item.MediaId) is { } m
                    ? new[] { new PlanSlide(m.Kind == MediaKind.Video ? "▶ Play video" : "Show picture", m.Name) }
                    : Array.Empty<PlanSlide>();
            case PlanItemKind.Announcement:
                return new[] { new PlanSlide(item.Title.Length > 0 ? item.Title : "Announcement", item.Body) };
            default:
                return Array.Empty<PlanSlide>();
        }
    }

    /// <summary>Put slide <paramref name="index"/> of an item on the screen. False if there is no such slide.</summary>
    public bool Present(PlanItem item, int index, ProjectionController projection)
    {
        var slides = Slides(item);
        if (index < 0 || index >= slides.Count) return false;
        switch (item.Kind)
        {
            case PlanItemKind.Song:
                var song = _songs.GetById(item.SongId)!;
                projection.ShowLyric(song.Title, song.Artist, slides[index].Label, slides[index].Text, index, slides.Count, item.Background);
                return true;
            case PlanItemKind.Scripture:
                var verse = Passage(item)!;
                projection.ShowScripture(verse.Reference, verse.Text, verse.Translation, Methods.Manual, index, item.Background);
                return true;
            case PlanItemKind.Media:
                var media = _media!.Find(item.MediaId)!;
                projection.ShowMedia(media.Id, item.Title, media.Kind == MediaKind.Video);
                return true;
            case PlanItemKind.Announcement:
                projection.ShowAnnouncement(item.Title, item.Body, item.Background);
                return true;
            default:
                return false;
        }
    }

    // ── Migration ───────────────────────────────────────────────────────────────

    private sealed class OldSetlist { public List<string> SongIds { get; set; } = new(); }

    /// <summary>The earlier "set list" (songs only) becomes the start of the first service plan.</summary>
    private void ImportOldSetlist()
    {
        var path = Path.Combine(_folder, "setlist.json");
        if (!File.Exists(path)) return;
        foreach (var id in new JsonStore<OldSetlist>(path).Load().SongIds)
            if (_songs.GetById(id) is { } song)
                _plan.Items.Add(new PlanItem { Kind = PlanItemKind.Song, Title = song.Title, SongId = song.Id });
        if (_plan.Items.Count > 0) _current.Save(_plan);
    }
}
