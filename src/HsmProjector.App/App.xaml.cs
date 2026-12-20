using System.Windows;
using System.Windows.Threading;

namespace HsmProjector.App;

public partial class App : Application
{
    /// <summary>Set by the control window as it closes, so the display window may close too.</summary>
    public static bool IsShuttingDown { get; set; }
    private DisplayWindow? _display;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;

        var services = AppServices.Create();

        // The display window is created first so the control panel can preview it.
        _display = new DisplayWindow(services);
        services.Player = _display.Player;
        var main = new MainWindow(services, _display);
        MainWindow = main;
        _display.Show();
        _display.PlaceOnProjector();
        main.Show();
        main.Activate();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        IsShuttingDown = true;
        try { AppServices.Current?.Remote.Dispose(); } catch { /* closing */ }
        base.OnExit(e);
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // A render/handler bug must never take the projector down mid-service.
        System.Diagnostics.Debug.WriteLine(e.Exception);
        MessageBox.Show(e.Exception.Message, "HSM Projector — unexpected error", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }
}
