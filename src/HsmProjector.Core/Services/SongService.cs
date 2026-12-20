using System.Text.RegularExpressions;
using HsmProjector.Core.Storage;

namespace HsmProjector.Core.Services;

/// <summary>
/// Song library CRUD + lyric-to-slides parser. Port of src/services/SongService.js.
///
/// Lyric format accepted by ParseLyrics:
///   [Verse 1]
///   Line one
///   Line two
///
///   [Chorus]
///   Hallelujah...
/// With no headers the text becomes "Verse" slides; blank lines split a section into slides.
/// </summary>
public sealed class SongService
{
    private sealed class SongFile { public List<Song> Songs { get; set; } = new(); }

    private readonly JsonStore<SongFile> _store;
    private readonly object _lock = new();
    private SongFile _file;

    public event Action? LibraryChanged;

    public SongService(string? path = null)
    {
        _store = new JsonStore<SongFile>(path ?? Path.Combine(AppPaths.UserDataDir, "songs.json"));
        _file = _store.Load();
    }

    public static List<Slide> ParseLyrics(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return new();

        var lines = raw.Replace("\r\n", "\n").Split('\n');
        var sections = new List<Slide>();
        var label = "Verse";
        var buffer = new List<string>();

        void Flush()
        {
            var text = string.Join("\n", buffer).Trim();
            if (text.Length > 0) sections.Add(new Slide { Label = label, Text = text });
            buffer.Clear();
        }

        foreach (var line in lines)
        {
            var m = Regex.Match(line, @"^\[(.+?)\]$");
            if (m.Success)
            {
                Flush();
                label = m.Groups[1].Value.Trim();
            }
            else buffer.Add(line);
        }
        Flush();

        // Sections containing blank-line separated paragraphs become several slides.
        var expanded = new List<Slide>();
        foreach (var slide in sections)
        {
            var paragraphs = Regex.Split(slide.Text, @"\n{2,}")
                .Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
            if (paragraphs.Count <= 1) expanded.Add(slide);
            else
                for (var i = 0; i < paragraphs.Count; i++)
                    expanded.Add(new Slide { Label = $"{slide.Label} ({i + 1})", Text = paragraphs[i] });
        }
        return expanded;
    }

    /// <summary>Inverse of ParseLyrics — used to edit an existing song as text.</summary>
    public static string ToRawLyrics(Song song) =>
        string.Join("\n\n", song.Slides.Select(s => $"[{s.Label}]\n{s.Text}"));

    public IReadOnlyList<Song> List()
    {
        lock (_lock)
            return _file.Songs.OrderBy(s => s.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public Song? GetById(string? id)
    {
        lock (_lock) return _file.Songs.FirstOrDefault(s => s.Id == id);
    }

    /// <summary>Case-insensitive substring search on title/author/artist; up to 40 results.</summary>
    public IReadOnlyList<Song> Search(string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return List();
        var q = query.Trim();
        // A bare number finds that hymnal number first ("12" → song #12), then anything else containing it.
        if (int.TryParse(q.TrimStart('#'), out var num))
        {
            var byNumber = List().Where(s => s.Number == num).ToList();
            if (byNumber.Count > 0) return byNumber;
        }
        bool Has(string? s) => s?.Contains(q, StringComparison.CurrentCultureIgnoreCase) == true;
        return List().Where(s => Has(s.Title) || Has(s.Author) || Has(s.Artist)).Take(40).ToList();
    }

    /// <summary>Create (id null/unknown) or update a song. rawLyrics, when given, replaces slides.</summary>
    public Song Save(string? id, string? title, string? author, string? artist, string? rawLyrics = null, List<Slide>? slides = null, int? number = null)
    {
        Song result;
        lock (_lock)
        {
            var newSlides = !string.IsNullOrWhiteSpace(rawLyrics) ? ParseLyrics(rawLyrics) : slides ?? new();
            var existing = id is null ? null : _file.Songs.FirstOrDefault(s => s.Id == id);

            if (existing is not null)
            {
                existing.Title = title ?? existing.Title;
                existing.Author = author ?? existing.Author;
                existing.Artist = artist ?? existing.Artist;
                existing.Number = number ?? existing.Number;
                existing.Slides = newSlides;
                existing.UpdatedAt = DateTime.UtcNow;
                result = existing;
            }
            else
            {
                result = new Song
                {
                    Title = string.IsNullOrWhiteSpace(title) ? "Untitled" : title,
                    Author = author ?? "",
                    Artist = artist ?? "",
                    Number = number,
                    Slides = newSlides,
                };
                _file.Songs.Add(result);
            }
            _store.Save(_file);
        }
        LibraryChanged?.Invoke();
        return result;
    }

    public bool Delete(string? id)
    {
        bool removed;
        lock (_lock)
        {
            removed = _file.Songs.RemoveAll(s => s.Id == id) > 0;
            if (removed) _store.Save(_file);
        }
        if (removed) LibraryChanged?.Invoke();
        return removed;
    }

    public int Count { get { lock (_lock) return _file.Songs.Count; } }
}
