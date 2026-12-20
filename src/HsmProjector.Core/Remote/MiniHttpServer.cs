using System.Net;
using System.Net.Sockets;
using System.Text;

namespace HsmProjector.Core.Remote;

public sealed record HttpRequest(string Method, string Path, IReadOnlyDictionary<string, string> Query,
    IReadOnlyDictionary<string, string> Headers);

public sealed record HttpResponse(int Status, string ContentType, byte[] Body)
{
    public static HttpResponse Text(string body, string contentType = "text/plain; charset=utf-8", int status = 200) =>
        new(status, contentType, Encoding.UTF8.GetBytes(body));
    public static HttpResponse Html(string body, int status = 200) => Text(body, "text/html; charset=utf-8", status);
    public static HttpResponse Json(string body, int status = 200) => Text(body, "application/json; charset=utf-8", status);
}

/// <summary>
/// A deliberately small HTTP/1.1 server (no ASP.NET, no admin rights, no URL reservations) for the live display page,
/// a server-sent-events stream at <c>/events</c>, and the remote-control API. One request per connection
/// (<c>Connection: close</c>) except the event stream. Binds to this PC only unless <c>lan</c> is true.
/// </summary>
public sealed class MiniHttpServer : IDisposable
{
    private const int MaxHeaderBytes = 16 * 1024;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private readonly List<StreamWriter> _events = new();
    private readonly object _eventsLock = new();

    public Func<HttpRequest, HttpResponse> Handler { get; set; } = _ => HttpResponse.Text("not found", status: 404);
    /// <summary>Sent to every new event-stream client so a freshly opened page shows the current slide at once.</summary>
    public Func<string>? InitialEvent { get; set; }

    public bool Running => _listener is not null;
    public int Port { get; private set; }
    public bool Lan { get; private set; }
    public int EventClients { get { lock (_eventsLock) return _events.Count; } }

    public void Start(int port, bool lan)
    {
        if (Running) Stop();
        _listener = new TcpListener(lan ? IPAddress.Any : IPAddress.Loopback, port);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        Lan = lan;
        _cts = new CancellationTokenSource();
        _ = Task.Run(() => AcceptLoop(_listener, _cts.Token));
    }

    public void Stop()
    {
        _cts?.Cancel();
        try { _listener?.Stop(); } catch { /* already closed */ }
        _listener = null;
        lock (_eventsLock)
        {
            foreach (var w in _events) { try { w.Dispose(); } catch { } }
            _events.Clear();
        }
    }

    public void Dispose() => Stop();

    private async Task AcceptLoop(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(ct); }
            catch { return; }
            _ = Task.Run(() => Serve(client, ct), ct);
        }
    }

    private async Task Serve(TcpClient client, CancellationToken ct)
    {
        using var _ = client;
        try
        {
            client.ReceiveTimeout = 5000;
            var stream = client.GetStream();
            var req = await ReadRequest(stream, ct);
            if (req is null) return;

            if (req.Path == "/events") { await ServeEvents(stream, ct); return; }

            HttpResponse resp;
            try { resp = Handler(req); }
            catch (Exception ex) { resp = HttpResponse.Json($"{{\"error\":\"{ex.GetType().Name}\"}}", 500); }

            var head = $"HTTP/1.1 {resp.Status} {Reason(resp.Status)}\r\nContent-Type: {resp.ContentType}\r\n" +
                       $"Content-Length: {resp.Body.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head), ct);
            await stream.WriteAsync(resp.Body, ct);
            await stream.FlushAsync(ct);
        }
        catch { /* client went away */ }
    }

    private static async Task<HttpRequest?> ReadRequest(NetworkStream stream, CancellationToken ct)
    {
        var buf = new byte[MaxHeaderBytes];
        var len = 0;
        while (len < buf.Length)
        {
            var n = await stream.ReadAsync(buf.AsMemory(len, buf.Length - len), ct);
            if (n == 0) return null;
            len += n;
            if (Encoding.ASCII.GetString(buf, 0, len).Contains("\r\n\r\n")) break;
        }
        var text = Encoding.ASCII.GetString(buf, 0, len);
        var lines = text[..text.IndexOf("\r\n\r\n", StringComparison.Ordinal)].Split("\r\n");
        var first = lines[0].Split(' ');
        if (first.Length < 2) return null;

        var target = first[1];
        var q = target.IndexOf('?');
        var path = Uri.UnescapeDataString(q < 0 ? target : target[..q]);
        var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (q >= 0)
            foreach (var pair in target[(q + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = pair.Split('=', 2);
                query[Uri.UnescapeDataString(kv[0].Replace('+', ' '))] = kv.Length > 1 ? Uri.UnescapeDataString(kv[1].Replace('+', ' ')) : "";
            }
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            var c = line.IndexOf(':');
            if (c > 0) headers[line[..c].Trim()] = line[(c + 1)..].Trim();
        }
        return new HttpRequest(first[0].ToUpperInvariant(), path, query, headers);
    }

    private async Task ServeEvents(NetworkStream stream, CancellationToken ct)
    {
        var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        await writer.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nCache-Control: no-store\r\nConnection: keep-alive\r\n\r\n");
        var initial = InitialEvent?.Invoke();
        if (initial is not null) await writer.WriteAsync($"data: {initial}\n\n");
        lock (_eventsLock) _events.Add(writer);
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(15000, ct);
                lock (writer) writer.Write(": ping\n\n");     // keeps proxies open and notices dead clients
            }
        }
        catch { /* disconnected or stopping */ }
        finally { lock (_eventsLock) _events.Remove(writer); }
    }

    /// <summary>Push one event (a JSON line) to every connected display page.</summary>
    public void Broadcast(string json)
    {
        List<StreamWriter> snapshot;
        lock (_eventsLock) snapshot = _events.ToList();
        foreach (var w in snapshot)
        {
            try { lock (w) w.Write($"data: {json}\n\n"); }
            catch { lock (_eventsLock) _events.Remove(w); }
        }
    }

    private static string Reason(int status) => status switch
    {
        200 => "OK", 400 => "Bad Request", 401 => "Unauthorized", 403 => "Forbidden", 404 => "Not Found", 405 => "Method Not Allowed",
        _ => "Error",
    };
}
