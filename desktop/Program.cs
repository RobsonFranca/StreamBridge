using System.Diagnostics;
using StreamBridge.Desktop.Bridge;
using StreamBridge.Desktop.Overlays;
using StreamBridge.Desktop.Updates;
using Velopack;

namespace StreamBridge.Desktop;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        VelopackApp.Build().SetAutoApplyOnStartup(false).Run();
        ApplicationConfiguration.Initialize();
        var profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StreamBridge");
        using var http = new HttpClient();
        var publicKey = WebUpdateBridge.GetPublicKey();
        var desktopUpdater = new DesktopUpdater(profile, publicKey, http);
        using var updater = new WebUpdater(profile, Path.Combine(AppContext.BaseDirectory, "assets"),
            publicKey, AppInfoHandler.Version, AppInfoHandler.ProtocolVersion, http);
        updater.Start();
        var overlays = new OverlayServer(profile);
        using var window = new MainWindow(overlays, updater, desktopUpdater);
        try { Application.Run(window); }
        finally { overlays.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
        if (desktopUpdater.ApplyOnExit is not null)
        {
            updater.Dispose();
            desktopUpdater.LaunchApply(Environment.GetCommandLineArgs().Skip(1).ToArray());
            return;
        }
        if (!window.RestartRequested || Environment.ProcessPath is not { } executable) return;

        updater.Dispose();
        var start = new ProcessStartInfo(executable) { UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
        foreach (var argument in Environment.GetCommandLineArgs().Skip(1)) start.ArgumentList.Add(argument);
        Process.Start(start)?.Dispose();
    }
}
