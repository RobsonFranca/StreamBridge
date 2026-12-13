using System.Diagnostics;
using System.Text.Json;
using StreamBridge.Desktop.Bridge;
using StreamBridge.Desktop.Overlays;
using StreamBridge.Desktop.Updates;

namespace StreamBridge.Desktop.Diagnostics;

internal sealed class DiagnosticBridge(DiagnosticLog log, Control owner, WebUpdater updater, OverlayServer overlays,
    string browserVersion)
{
    private readonly Stopwatch uptime = Stopwatch.StartNew();
    private string twitch = "idle";
    private string kick = "idle";

    internal void Register(BridgeMethodRegistry methods)
    {
        methods.Register("diagnostics.status", (parameters, _) =>
        {
            AppInfoHandler.RequireNoParameters(parameters);
            return ValueTask.FromResult<object?>(Snapshot());
        });
        methods.Register("diagnostics.report", (parameters, _) =>
        {
            Report(parameters);
            return ValueTask.FromResult<object?>(null);
        });
        methods.Register("diagnostics.openLogs", (parameters, _) =>
        {
            AppInfoHandler.RequireNoParameters(parameters);
            Directory.CreateDirectory(log.Folder);
            Process.Start(new ProcessStartInfo(log.Folder) { UseShellExecute = true })?.Dispose();
            return ValueTask.FromResult<object?>(null);
        });
        methods.Register("diagnostics.export", async (parameters, token) =>
        {
            AppInfoHandler.RequireNoParameters(parameters);
            using var dialog = new SaveFileDialog
            {
                Title = "Exportar diagnóstico do StreamBridge",
                Filter = "Arquivo ZIP (*.zip)|*.zip",
                DefaultExt = "zip",
                AddExtension = true,
                FileName = $"streambridge-diagnostico-{DateTime.Now:yyyy-MM-dd}.zip"
            };
            if (dialog.ShowDialog(owner) != DialogResult.OK) return new { exported = false };
            var info = JsonSerializer.Serialize(Snapshot(), new JsonSerializerOptions { WriteIndented = true });
            var destination = dialog.FileName;
            // Keep the rotating logs separate from exports, even if the user browsed into the log folder.
            if (Path.GetDirectoryName(destination)?.Equals(log.Folder, StringComparison.OrdinalIgnoreCase) == true)
                throw new BridgeException("INVALID_EXPORT_LOCATION", "Salve o ZIP fora da pasta de logs.");
            await Task.Run(() => log.Export(destination, info), token);
            return new { exported = true };
        });
    }

    private object Snapshot()
    {
        var (running, clients) = overlays.DiagnosticStatus();
        return new
        {
            desktop = ValidVersion(AppInfoHandler.Version),
            web = ValidVersion(updater.InstalledVersion),
            protocol = AppInfoHandler.ProtocolVersion,
            windows = Environment.OSVersion.Version.ToString(),
            webView2 = Version.TryParse(browserVersion.Split(' ')[0], out var browser) ? browser.ToString() : "indisponível",
            uptimeSeconds = (long)uptime.Elapsed.TotalSeconds,
            memoryMiB = Environment.WorkingSet / (1024 * 1024),
            twitch, kick,
            overlays = new { running, clients }
        };
    }

    private static string ValidVersion(string value)
    {
        try { WebUpdatePackage.Compare(value, value); return value; }
        catch (InvalidDataException) { return "indisponível"; }
    }

    private void Report(JsonElement parameters)
    {
        if (parameters.EnumerateObject().Count() != 1 || !parameters.TryGetProperty("event", out var code) ||
            code.ValueKind != JsonValueKind.String)
            throw InvalidEvent();

        switch (code.GetString())
        {
            case "js-error": log.Write(DiagnosticEvent.JavaScript_Error); break;
            case "js-rejection": log.Write(DiagnosticEvent.JavaScript_Rejection); break;
            case "js-resource": log.Write(DiagnosticEvent.JavaScript_ResourceFailed); break;
            case "bridge-initialize": log.Write(DiagnosticEvent.Bridge_HandshakeFailed); break;
            case "twitch-connecting": Chat(ref twitch, "connecting"); break;
            case "twitch-connected": Chat(ref twitch, "connected", DiagnosticEvent.Twitch_Connected); break;
            case "twitch-idle": Chat(ref twitch, "idle", DiagnosticEvent.Twitch_Disconnected); break;
            case "twitch-error": Chat(ref twitch, "error", DiagnosticEvent.Twitch_Failed); break;
            case "kick-connecting": Chat(ref kick, "connecting"); break;
            case "kick-connected": Chat(ref kick, "connected", DiagnosticEvent.Kick_Connected); break;
            case "kick-idle": Chat(ref kick, "idle", DiagnosticEvent.Kick_Disconnected); break;
            case "kick-error": Chat(ref kick, "error", DiagnosticEvent.Kick_Failed); break;
            default: throw InvalidEvent();
        }
    }

    private void Chat(ref string previous, string state, DiagnosticEvent? update = null)
    {
        if (previous == state) return;
        previous = state;
        if (update is { } code) log.Write(code);
    }

    private static BridgeException InvalidEvent() =>
        new("INVALID_DIAGNOSTIC_EVENT", "Evento de diagnóstico inválido.");
}
