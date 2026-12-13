using System.Diagnostics;
using StreamBridge.Desktop.Bridge;
using StreamBridge.Desktop.Overlays;
using StreamBridge.Desktop.Updates;

namespace StreamBridge.Desktop;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        var profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StreamBridge");
        using var http = new HttpClient();
        using var updater = new WebUpdater(profile, Path.Combine(AppContext.BaseDirectory, "assets"),
            WebUpdateBridge.GetPublicKey(), AppInfoHandler.Version, AppInfoHandler.ProtocolVersion, http);
        updater.Start();
        var overlays = new OverlayServer(profile);
        using var window = new MainWindow(overlays, updater);
        try { Application.Run(window); }
        finally { overlays.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
        if (!window.RestartRequested || Environment.ProcessPath is not { } executable) return;

        updater.Dispose();
        var start = new ProcessStartInfo(executable) { UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
        foreach (var argument in Environment.GetCommandLineArgs().Skip(1)) start.ArgumentList.Add(argument);
        Process.Start(start)?.Dispose();
    }
}
