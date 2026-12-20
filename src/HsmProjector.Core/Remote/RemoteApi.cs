using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HsmProjector.Core.Bible;
using HsmProjector.Core.Projection;
using HsmProjector.Core.Services;

namespace HsmProjector.Core.Remote;

/// <summary>
/// Routes for the display page and the remote-control API. Pure request → response logic (no sockets), so it is testable.
///
///   GET  /display?transparent=1&amp;mode=lowerthird    the live display page (browser source for OBS/vMix)
///   GET  /api/state                                 what is on screen now
///   GET  /api/songs?q=text                          song library search            (token if on LAN)
///   *    /api/blank | /api/logo | /api/clear        black screen / logo / standby
///   *    /api/next | /api/prev                      next/previous slide or verse page
///   *    /api/project?ref=John 3:16                 project a verse
///   *    /api/song/{id}/slide/{n}                   project slide n (1-based) of a song
///   GET  /api/service                                 today's running order
///   *    /api/service/play/{n}                        first slide of the nth item
///   *    /api/setlist, /api/setlist/play/{n}          the songs of the running order only
///
/// Control routes accept GET or POST so a plain URL works from Stream Deck / Companion / a bookmark.
/// When the server listens on the LAN they require the access token (?token=… or an X-Token header).
/// </summary>
public sealed class RemoteApi
{
    private readonly ProjectionController _projection;
    private readonly BibleService _bible;
    private readonly SongService _songs;
    private readonly SettingsService _settings;

    private readonly ServicePlanService? _plan;

    public RemoteApi(ProjectionController projection, BibleService bible, SongService songs, SettingsService settings,
        ServicePlanService? plan = null)
    {
        _projection = projection;
        _bible = bible;
        _songs = songs;
        _settings = settings;
        _plan = plan;
    }

    /// <summary>True when the server is reachable from other machines (set by the host).</summary>
    public bool Lan { get; set; }

    // ── State ───────────────────────────────────────────────────────────────────

    public string StateJson()
    {
        var s = _settings.Current;
        var theme = Themes.Get(s.Theme);
        var state = new Dictionary<string, object?>
        {
            ["church"] = s.Church.Name,
            ["theme"] = new
            {
                name = theme.Name, bg = Css(theme.Bg), text = Css(theme.Text), accent = Css(theme.Accent),
                dim = Css(theme.Dim), font = theme.FontFamily, italic = theme.Italic,
            },
        };
        switch (_projection.Current)
        {
            case ScriptureSlide sc:
                state["type"] = "scripture"; state["reference"] = sc.Reference;
                state["text"] = _projection.CurrentPageText ?? sc.Text; state["translation"] = sc.Translation;
                state["page"] = _projection.Page; state["pageCount"] = _projection.PageCount;
                break;
            case LyricSlide ly:
                state["type"] = "lyric"; state["title"] = ly.Title; state["artist"] = ly.Artist;
                state["section"] = ly.Section; state["text"] = ly.Text; state["index"] = ly.Index; state["total"] = ly.Total;
                break;
            case AnnouncementSlide an:
                state["type"] = "announcement"; state["title"] = an.Title; state["body"] = an.Body;
                break;
            case MediaSlide me: state["type"] = "media"; state["title"] = me.Name; break;
            case LogoSlide: state["type"] = "logo"; break;
            case BlankSlide: state["type"] = "blank"; break;
            default: state["type"] = "standby"; break;
        }
        return JsonSerializer.Serialize(state);
    }

    /// <summary>"#AARRGGBB" (WPF) or "#RRGGBB" → CSS colour.</summary>
    public static string Css(string c)
    {
        if (c.Length == 9 && c[0] == '#')
        {
            var a = int.Parse(c[1..3], NumberStyles.HexNumber);
            var r = int.Parse(c[3..5], NumberStyles.HexNumber);
            var g = int.Parse(c[5..7], NumberStyles.HexNumber);
            var b = int.Parse(c[7..9], NumberStyles.HexNumber);
            return $"rgba({r},{g},{b},{(a / 255.0).ToString("0.###", CultureInfo.InvariantCulture)})";
        }
        return c;
    }

    // ── Routing ─────────────────────────────────────────────────────────────────

    public HttpResponse Handle(HttpRequest req)
    {
        var path = req.Path.TrimEnd('/');
        if (path.Length == 0) return HttpResponse.Html(Index(req));
        if (path == "/display") return HttpResponse.Html(DisplayPage.Html);
        if (path == "/api/state") return HttpResponse.Json(StateJson());

        if (!path.StartsWith("/api/", StringComparison.Ordinal)) return Error("not found", 404);
        if (req.Method is not ("GET" or "POST")) return Error("method not allowed", 405);
        if (!Authorized(req)) return Error("access token required (add ?token=… to the URL)", 401);

        if (path == "/api/songs") return Songs(req);
        if (path == "/api/setlist") return Setlist();
        if (path == "/api/service") return Service();

        switch (path)
        {
            case "/api/blank": _projection.ToggleBlank(); return Ok();
            case "/api/logo": _projection.ToggleLogo(); return Ok();
            case "/api/clear": _projection.Clear(); return Ok();
            case "/api/next": return Step(+1);
            case "/api/prev": return Step(-1);
            case "/api/project": return ProjectRef(req);
        }

        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);   // api, song, {id}, slide, {n}
        if (parts.Length == 5 && parts[1] == "song" && parts[3] == "slide" && int.TryParse(parts[4], out var n))
            return ProjectSlide(parts[2], n - 1);
        if (parts.Length == 4 && parts[1] == "setlist" && parts[2] == "play" && int.TryParse(parts[3], out var pos))
        {
            var songs = PlannedSongs();
            if (pos < 1 || pos > songs.Count) return Error($"the set list has {songs.Count} songs", 404);
            return ProjectSlide(songs[pos - 1].Id, 0);                        // first slide of the nth song
        }
        if (parts.Length == 4 && parts[1] == "service" && parts[2] == "play" && int.TryParse(parts[3], out var at))
        {
            var items = _plan?.Items ?? Array.Empty<PlanItem>();
            if (at < 1 || at > items.Count) return Error($"the service has {items.Count} items", 404);
            return _plan!.Present(items[at - 1], 0, _projection) ? Ok() : Error("that item has nothing to show", 404);
        }

        return Error("unknown command", 404);
    }

    private bool Authorized(HttpRequest req)
    {
        var token = _settings.Current.Network.AccessToken;
        if (!Lan) return true;                                       // this PC only: nothing outside can reach it
        if (string.IsNullOrEmpty(token)) return false;               // on the LAN, no token = no control
        var given = req.Query.GetValueOrDefault("token") ?? req.Headers.GetValueOrDefault("X-Token") ?? "";
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(token));
    }

    private HttpResponse Ok() => HttpResponse.Json($"{{\"ok\":true,\"state\":{StateJson()}}}");
    private static HttpResponse Error(string message, int status) =>
        HttpResponse.Json(JsonSerializer.Serialize(new { ok = false, error = message }), status);

    private HttpResponse Step(int delta)
    {
        switch (_projection.Current)
        {
            case ScriptureSlide:
                if (delta > 0) _projection.NextPage(); else _projection.PrevPage();
                return Ok();
            case LyricSlide ly:
                var song = _songs.List().FirstOrDefault(s => s.Title == ly.Title && s.Artist == ly.Artist);
                if (song is null) return Error("that song is no longer in the library", 404);
                var next = Math.Clamp(ly.Index + delta, 0, song.Slides.Count - 1);
                var sl = song.Slides[next];
                _projection.ShowLyric(song.Title, song.Artist, sl.Label, sl.Text, next, song.Slides.Count, _projection.ItemBackground);
                return Ok();
            default:
                return Error("nothing to step through on the current screen", 400);
        }
    }

    private HttpResponse ProjectRef(HttpRequest req)
    {
        var q = req.Query.GetValueOrDefault("ref");
        if (string.IsNullOrWhiteSpace(q)) return Error("give a reference, e.g. /api/project?ref=John 3:16", 400);
        var verse = _bible.Lookup(q);
        if (verse is null) return Error($"couldn't find \"{q}\"", 404);
        _projection.ShowScripture(verse.Reference, verse.Text, verse.Translation, Methods.Manual);
        return Ok();
    }

    private HttpResponse ProjectSlide(string songId, int index)
    {
        var song = _songs.GetById(songId);
        if (song is null) return Error("no such song", 404);
        if (index < 0 || index >= song.Slides.Count) return Error($"the song has {song.Slides.Count} slides", 404);
        var sl = song.Slides[index];
        _projection.ShowLyric(song.Title, song.Artist, sl.Label, sl.Text, index, song.Slides.Count);
        return Ok();
    }

    private HttpResponse Songs(HttpRequest req)
    {
        var list = _songs.Search(req.Query.GetValueOrDefault("q")).Select(s => new
        {
            id = s.Id, title = s.Title, artist = s.Artist, slides = s.Slides.Count,
        });
        return HttpResponse.Json(JsonSerializer.Serialize(list));
    }

    private IReadOnlyList<Song> PlannedSongs() =>
        (_plan?.Items ?? Array.Empty<PlanItem>()).Where(i => i.Kind == PlanItemKind.Song)
            .Select(i => _songs.GetById(i.SongId)).Where(x => x is not null).Select(x => x!).ToList();

    private HttpResponse Setlist() =>
        HttpResponse.Json(JsonSerializer.Serialize(PlannedSongs().Select((s, i) => new
        {
            position = i + 1, id = s.Id, title = s.Title, artist = s.Artist, slides = s.Slides.Count,
        })));

    private HttpResponse Service() =>
        HttpResponse.Json(JsonSerializer.Serialize(new
        {
            name = _plan?.Name ?? "",
            items = (_plan?.Items ?? Array.Empty<PlanItem>()).Select((item, i) => new
            {
                position = i + 1, kind = item.Kind.ToString().ToLowerInvariant(), title = _plan!.Describe(item).Title,
                slides = _plan.Slides(item).Count,
            }),
        }));

    private string Index(HttpRequest req)
    {
        var host = req.Headers.GetValueOrDefault("Host") ?? "localhost";
        var e = System.Net.WebUtility.HtmlEncode(host);
        return $"""
            <!doctype html><meta charset="utf-8"><title>HSM Projector</title>
            <body style="font-family:Segoe UI,sans-serif;max-width:46em;margin:2em auto;line-height:1.6">
            <h2>HSM Projector — network output</h2>
            <p><b>Browser source for OBS / vMix:</b> <a href="/display">http://{e}/display</a><br>
            Transparent: <code>/display?transparent=1</code> · Lower third: <code>/display?transparent=1&amp;mode=lowerthird</code></p>
            <p><b>State:</b> <a href="/api/state">/api/state</a></p>
            <p><b>Remote control</b> (GET or POST; add <code>?token=…</code> when on the LAN):<br>
            <code>/api/next</code> · <code>/api/prev</code> · <code>/api/blank</code> · <code>/api/logo</code> · <code>/api/clear</code><br>
            <code>/api/project?ref=John 3:16</code> · <code>/api/songs?q=grace</code> · <code>/api/song/&lt;id&gt;/slide/1</code><br>
            Service: <code>/api/service</code> · <code>/api/service/play/1</code> · songs only: <code>/api/setlist</code> · <code>/api/setlist/play/1</code></p>
            """;
    }
}
