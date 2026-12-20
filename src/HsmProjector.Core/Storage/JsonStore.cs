using System.Text.Json;
using System.Text.Json.Serialization;

namespace HsmProjector.Core.Storage;

/// <summary>Shared JSON options + a tiny atomic file store (replacement for electron-store).</summary>
public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };
}

/// <summary>
/// Persists a single object as a JSON file. Writes are atomic (temp file + replace)
/// so a crash mid-save cannot corrupt the library.
/// </summary>
public sealed class JsonStore<T> where T : class, new()
{
    private readonly string _path;
    private readonly object _lock = new();

    public JsonStore(string path) => _path = path;

    public T Load()
    {
        lock (_lock)
        {
            try
            {
                if (!File.Exists(_path)) return new T();
                using var stream = File.OpenRead(_path);
                return JsonSerializer.Deserialize<T>(stream, Json.Options) ?? new T();
            }
            catch (Exception ex) when (ex is JsonException or IOException)
            {
                // Corrupt file: keep a copy for recovery and start fresh.
                try { File.Move(_path, _path + ".corrupt-" + DateTime.Now.ToString("yyyyMMddHHmmss")); } catch { /* ignore */ }
                return new T();
            }
        }
    }

    public void Save(T value)
    {
        lock (_lock)
        {
            var dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(value, Json.Options));
            File.Move(tmp, _path, overwrite: true);
        }
    }
}

public static class AppPaths
{
    /// <summary>%APPDATA%\HsmProjector — settings, songs, announcements.</summary>
    public static string UserDataDir { get; set; } =
        // HSM_USER_DATA lets a copy of the app (a test run, a portable install) keep its own settings and songs.
        Environment.GetEnvironmentVariable("HSM_USER_DATA") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HsmProjector");

    /// <summary>Folder containing kjv.json, verse-phrases.json and the optional vosk-model folder.</summary>
    public static string ResolveDataDir()
    {
        var candidates = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "data"),
        };
        // Walk up from the exe (dev layout: <repo>/data)
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
            candidates.Add(Path.Combine(dir.FullName, "data"));

        return candidates.FirstOrDefault(c => File.Exists(Path.Combine(c, "kjv.json")))
               ?? candidates[0];
    }
}
