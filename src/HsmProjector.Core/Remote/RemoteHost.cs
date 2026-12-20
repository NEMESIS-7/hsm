using HsmProjector.Core.Bible;
using HsmProjector.Core.Projection;
using HsmProjector.Core.Services;

namespace HsmProjector.Core.Remote;

/// <summary>Owns the web server: starts/stops it from settings and pushes every slide change to connected display pages.</summary>
public sealed class RemoteHost : IDisposable
{
    private readonly ProjectionController _projection;
    private readonly SettingsService _settings;
    private readonly RemoteApi _api;
    private readonly MiniHttpServer _server = new();

    public RemoteHost(ProjectionController projection, BibleService bible, SongService songs, SettingsService settings,
        ServicePlanService? plan = null)
    {
        _projection = projection;
        _settings = settings;
        _api = new RemoteApi(projection, bible, songs, settings, plan);
        _server.Handler = _api.Handle;
        _server.InitialEvent = _api.StateJson;
        _projection.SlideChanged += _ => { if (_server.Running) _server.Broadcast(_api.StateJson()); };
        _settings.Changed += _ => { if (_server.Running) _server.Broadcast(_api.StateJson()); };   // theme / church name edits
    }

    public bool Running => _server.Running;
    public int Port => _server.Port;
    public string? LastError { get; private set; }

    /// <summary>Start, stop or restart to match the current settings. Returns an error message, or null.</summary>
    public string? Apply()
    {
        var n = _settings.Current.Network;
        LastError = null;
        if (!n.Enabled) { _server.Stop(); return null; }
        try
        {
            _api.Lan = n.AllowLan;
            if (_server.Running && _server.Port == n.Port && _server.Lan == n.AllowLan) return null;
            _server.Start(n.Port, n.AllowLan);
        }
        catch (Exception ex)
        {
            LastError = $"Couldn't start the network output on port {n.Port}: {ex.Message}";
            _server.Stop();
        }
        return LastError;
    }

    /// <summary>URLs to show the operator.</summary>
    public IReadOnlyList<string> Urls()
    {
        if (!_server.Running) return Array.Empty<string>();
        var urls = new List<string> { $"http://localhost:{_server.Port}/display" };
        if (_server.Lan)
            foreach (var ip in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                         .Where(i => i.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up &&
                                     i.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback)
                         .SelectMany(i => i.GetIPProperties().UnicastAddresses)
                         .Where(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                         .Select(a => a.Address.ToString()))
                urls.Add($"http://{ip}:{_server.Port}/display");
        return urls;
    }

    public void Dispose() => _server.Dispose();
}
