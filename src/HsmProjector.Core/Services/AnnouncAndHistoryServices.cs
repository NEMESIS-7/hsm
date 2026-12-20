using HsmProjector.Core.Storage;

namespace HsmProjector.Core.Services;

/// <summary>Announcement library (persisted). Port of AnnouncService.js.</summary>
public sealed class AnnouncService
{
    private sealed class AnnouncFile { public List<Announcement> Items { get; set; } = new(); }

    private readonly JsonStore<AnnouncFile> _store;
    private readonly object _lock = new();
    private readonly AnnouncFile _file;

    public AnnouncService(string? path = null)
    {
        _store = new JsonStore<AnnouncFile>(path ?? Path.Combine(AppPaths.UserDataDir, "announcements.json"));
        _file = _store.Load();
    }

    /// <summary>All announcements, newest first.</summary>
    public IReadOnlyList<Announcement> List()
    {
        lock (_lock) return _file.Items.OrderByDescending(a => a.CreatedAt).ToList();
    }

    public Announcement? GetById(string? id)
    {
        lock (_lock) return _file.Items.FirstOrDefault(a => a.Id == id);
    }

    public Announcement Save(string? id, string? title, string? body)
    {
        lock (_lock)
        {
            var existing = id is null ? null : _file.Items.FirstOrDefault(a => a.Id == id);
            Announcement result;
            if (existing is not null)
            {
                existing.Title = title ?? existing.Title;
                existing.Body = body ?? existing.Body;
                existing.UpdatedAt = DateTime.UtcNow;
                result = existing;
            }
            else
            {
                result = new Announcement { Title = title ?? "", Body = body ?? "" };
                _file.Items.Insert(0, result);
            }
            _store.Save(_file);
            return result;
        }
    }

    public bool Delete(string? id)
    {
        lock (_lock)
        {
            if (_file.Items.RemoveAll(a => a.Id == id) == 0) return false;
            _store.Save(_file);
            return true;
        }
    }
}

/// <summary>In-memory session history, never persisted. Port of HistoryService.js.</summary>
public sealed class HistoryService
{
    private const int MaxItems = 100;
    private readonly List<HistoryItem> _items = new(); // newest first
    private readonly object _lock = new();

    public event Action<HistoryItem>? Added;
    public event Action? Cleared;

    /// <summary>Adds an item; an item identical (type + reference) to the newest one is not duplicated.</summary>
    public HistoryItem Add(HistoryType type, string reference, string text, string method = Methods.Manual)
    {
        HistoryItem item;
        lock (_lock)
        {
            if (_items.Count > 0 && _items[0].Reference == reference && _items[0].Type == type)
                return _items[0];

            item = new HistoryItem { Type = type, Reference = reference, Text = text, Method = method };
            _items.Insert(0, item);
            if (_items.Count > MaxItems) _items.RemoveAt(_items.Count - 1);
        }
        Added?.Invoke(item);
        return item;
    }

    public IReadOnlyList<HistoryItem> List()
    {
        lock (_lock) return _items.ToList();
    }

    public IReadOnlyList<HistoryItem> Scriptures()
    {
        lock (_lock) return _items.Where(i => i.Type == HistoryType.Scripture).ToList();
    }

    public void Clear()
    {
        lock (_lock) _items.Clear();
        Cleared?.Invoke();
    }

    public int Count { get { lock (_lock) return _items.Count; } }
}
