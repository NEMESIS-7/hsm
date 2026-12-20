using HsmProjector.Core.Services;

namespace HsmProjector.Core.Search;

public sealed record SongMatch(Song Song, double Score);

public sealed record SlideMatch(string SongId, string SongTitle, int SlideIndex, string Label, string Text, double Score);

/// <summary>
/// Fuzzy search over the song library: by title/author/artist, and by lyric text
/// (used by song-ID Tier 3 to match an STT transcript). Port of LyricSearchService.js.
/// </summary>
public sealed class LyricSearchService
{
    private const double SongThreshold = 0.35;
    private const double SlideThreshold = 0.4;

    private List<Song> _songs = new();
    private List<(Song Song, string Title, string Author, string Artist)> _songIndex = new();
    private List<(SlideMatch Slide, string Text, string Title)> _slideIndex = new();

    public bool Ready { get; private set; }

    /// <summary>
    /// Drop printed repeat marks — "(2X)", "3X", "(11X)", "x2" — that are never sung or said, so they don't count
    /// against a match.
    /// </summary>
    public static string CleanForSearch(string? text) =>
        System.Text.RegularExpressions.Regex.Replace(text ?? "", @"\(?\b\d+\s*[xX]\b\)?|\(?\b[xX]\s*\d+\b\)?", " ");

    public void RebuildIndex(IEnumerable<Song> songs)
    {
        _songs = songs.ToList();
        _songIndex = _songs.Select(s => (s, FuzzyMatcher.Normalize(s.Title),
            FuzzyMatcher.Normalize(s.Author), FuzzyMatcher.Normalize(s.Artist))).ToList();

        _slideIndex = new();
        foreach (var song in _songs)
            for (var i = 0; i < song.Slides.Count; i++)
                _slideIndex.Add((new SlideMatch(song.Id, song.Title, i, song.Slides[i].Label, song.Slides[i].Text, 0),
                    FuzzyMatcher.Normalize(CleanForSearch(song.Slides[i].Text)), FuzzyMatcher.Normalize(song.Title)));
        Ready = true;
    }

    /// <summary>Songs by title/author/artist. Score is 1 (perfect) → 0.</summary>
    public IReadOnlyList<SongMatch> SearchSongs(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return _songs.Take(40).Select(s => new SongMatch(s, 1)).ToList();

        if (int.TryParse(query.Trim().TrimStart('#'), out var num))
        {
            var byNumber = _songs.Where(s => s.Number == num).Select(s => new SongMatch(s, 1)).ToList();
            if (byNumber.Count > 0) return byNumber;
        }
        var q = FuzzyMatcher.Normalize(query);
        if (q.Length < 2) return Array.Empty<SongMatch>();

        return _songIndex
            .Select(e =>
            {
                // title weighs 0.6, author 0.2, artist 0.2 — a hit in any field counts
                var title = FuzzyMatcher.Score(q, e.Title);
                var author = e.Author.Length > 0 ? FuzzyMatcher.Score(q, e.Author) : 1;
                var artist = e.Artist.Length > 0 ? FuzzyMatcher.Score(q, e.Artist) : 1;
                var best = Math.Min(title, Math.Min(author + 0.1, artist + 0.1));
                return new SongMatch(e.Song, 1 - best);
            })
            .Where(m => 1 - m.Score <= SongThreshold)
            .OrderByDescending(m => m.Score)
            .Take(40)
            .ToList();
    }

    /// <summary>Match a live transcript fragment against slide text.</summary>
    public IReadOnlyList<SlideMatch> MatchSlides(string? transcript, int limit = 8)
    {
        var q = FuzzyMatcher.Normalize(transcript);
        if (q.Length < 3 || !Ready) return Array.Empty<SlideMatch>();

        return _slideIndex
            .Select(e => e.Slide with { Score = 1 - Math.Min(FuzzyMatcher.Score(q, e.Text), FuzzyMatcher.Score(q, e.Title) + 0.2) })
            .Where(m => 1 - m.Score <= SlideThreshold)
            .OrderByDescending(m => m.Score)
            .Take(limit)
            .ToList();
    }
}
