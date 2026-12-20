namespace HsmProjector.Core.Services;

public sealed class Slide
{
    public string Label { get; set; } = "";
    public string Text { get; set; } = "";
}

public sealed class Song
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Title { get; set; } = "Untitled";
    /// <summary>Position in a numbered hymnal (e.g. 12). Lets the operator type "12" to find a song.</summary>
    public int? Number { get; set; }
    public string Author { get; set; } = "";
    public string Artist { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public List<Slide> Slides { get; set; } = new();
}

public sealed class Announcement
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
}

public enum HistoryType { Scripture, Lyric, Announcement }

/// <summary>How a slide came to be projected: manual | explicit | semantic-ai | semantic-local.</summary>
public static class Methods
{
    public const string Manual = "manual";
    public const string Explicit = "explicit";
    public const string SemanticAi = "semantic-ai";
    public const string SemanticLocal = "semantic-local";
}

public sealed class HistoryItem
{
    public string Id { get; init; } = Guid.NewGuid().ToString();
    public DateTime Timestamp { get; init; } = DateTime.Now;
    public HistoryType Type { get; init; } = HistoryType.Scripture;
    public string Reference { get; init; } = "";
    public string Text { get; init; } = "";
    public string Method { get; init; } = Methods.Manual;
}
