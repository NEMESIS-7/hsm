using HsmProjector.Core.Projection;
using HsmProjector.Core.Storage;

namespace HsmProjector.Core.Services;

public enum MediaKind { None, BuiltIn, Image, Video }

/// <summary>A background the operator can choose: a built-in gradient, or a picture or video file they added.</summary>
public sealed record MediaItem(string Id, string Name, MediaKind Kind, string Path = "");

/// <summary>
/// Background pictures and videos. Files are copied into the app's own folder when added, so a removed USB stick or a tidied
/// Downloads folder can't leave a service without its background.
/// </summary>
public sealed class MediaLibrary
{
    private const string BuiltInPrefix = "builtin:";

    /// <summary>Gradients that need no files. The app draws them (see SlideHost); here they are just names.</summary>
    public static readonly IReadOnlyList<MediaItem> BuiltIns = new[]
    {
        new MediaItem("builtin:dusk", "Dusk", MediaKind.BuiltIn),
        new MediaItem("builtin:royal", "Royal", MediaKind.BuiltIn),
        new MediaItem("builtin:forest", "Forest", MediaKind.BuiltIn),
        new MediaItem("builtin:ember", "Ember", MediaKind.BuiltIn),
    };

    private static readonly string[] Images = { ".jpg", ".jpeg", ".png", ".bmp", ".gif" };
    private static readonly string[] Videos = { ".mp4", ".m4v", ".wmv", ".avi", ".mov" };

    private readonly string _folder;

    public event Action? Changed;

    public MediaLibrary(string? folder = null) => _folder = folder ?? System.IO.Path.Combine(AppPaths.UserDataDir, "media");

    public static MediaKind KindOf(string pathOrId)
    {
        if (string.IsNullOrEmpty(pathOrId)) return MediaKind.None;
        if (pathOrId.StartsWith(BuiltInPrefix, StringComparison.Ordinal)) return MediaKind.BuiltIn;
        var ext = System.IO.Path.GetExtension(pathOrId).ToLowerInvariant();
        return Images.Contains(ext) ? MediaKind.Image : Videos.Contains(ext) ? MediaKind.Video : MediaKind.None;
    }

    /// <summary>Built-ins first, then added files by name.</summary>
    public IReadOnlyList<MediaItem> Items()
    {
        var files = Directory.Exists(_folder)
            ? Directory.GetFiles(_folder).Where(f => KindOf(f) is MediaKind.Image or MediaKind.Video)
                .Select(f => new MediaItem(System.IO.Path.GetFileName(f), System.IO.Path.GetFileNameWithoutExtension(f), KindOf(f), f))
                .OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase)
            : Enumerable.Empty<MediaItem>();
        return BuiltIns.Concat(files).ToList();
    }

    /// <summary>The item with this id, or null (empty id, or a file that has since been deleted).</summary>
    public MediaItem? Find(string? id) => string.IsNullOrEmpty(id) ? null : Items().FirstOrDefault(m => m.Id == id);

    /// <summary>Copy a picture or video into the library. Null if it is not a supported kind or cannot be read.</summary>
    public MediaItem? Add(string sourcePath)
    {
        if (!File.Exists(sourcePath) || KindOf(sourcePath) is not (MediaKind.Image or MediaKind.Video)) return null;
        Directory.CreateDirectory(_folder);
        var name = System.IO.Path.GetFileNameWithoutExtension(sourcePath);
        var ext = System.IO.Path.GetExtension(sourcePath).ToLowerInvariant();
        var target = System.IO.Path.Combine(_folder, name + ext);
        for (var n = 2; File.Exists(target); n++) target = System.IO.Path.Combine(_folder, $"{name} ({n}){ext}");
        try { File.Copy(sourcePath, target); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        Changed?.Invoke();
        return Find(System.IO.Path.GetFileName(target));
    }

    /// <summary>Delete an added file. Built-ins cannot be deleted. False if it could not be removed (e.g. it is playing).</summary>
    public bool Delete(string id)
    {
        var item = Find(id);
        if (item is null || item.Kind == MediaKind.BuiltIn) return false;
        try { File.Delete(item.Path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        Changed?.Invoke();
        return true;
    }
}

/// <summary>Which background goes behind what.</summary>
public static class BackgroundRules
{
    /// <summary>An item can ask for no background even when its type has a default.</summary>
    public const string NoBackground = "none";

    /// <summary>
    /// The background id for what is on screen: the item's own choice if it has one, else the default for its type.
    /// Logo, standby and black screens never take a background. Empty means none.
    /// </summary>
    public static string For(ProjectionSlide slide, string itemChoice, BackgroundSettings defaults)
    {
        var byType = slide switch
        {
            ScriptureSlide => defaults.Scripture,
            LyricSlide => defaults.Songs,
            AnnouncementSlide => defaults.Announcements,
            _ => null,
        };
        if (byType is null) return "";
        var chosen = itemChoice.Length > 0 ? itemChoice : byType;
        return chosen == NoBackground ? "" : chosen;
    }
}
