using StreamBridge.Desktop.Overlays;

namespace StreamBridge.Desktop;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        var profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StreamBridge");
        var overlays = new OverlayServer(profile);
        try { Application.Run(new MainWindow(overlays)); }
        finally { overlays.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }
}
