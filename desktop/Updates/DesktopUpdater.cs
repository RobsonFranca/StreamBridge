using System.Text.Json;
using StreamBridge.Desktop.Bridge;
using StreamBridge.Desktop.Diagnostics;
using Velopack;
using Velopack.Locators;

namespace StreamBridge.Desktop.Updates;

internal sealed class DesktopUpdater
{
    private readonly DesktopUpdateSource source;
    private readonly UpdateManager manager;
    private readonly string stateFile;
    private readonly bool enabled;
    private UpdateInfo? available;
    private VelopackAsset? pending;
    private bool busy;
    private string status = "Pronto para verificar o canal beta.";

    internal DesktopUpdater(string profile, string? publicKey, HttpClient http)
    {
        source = new DesktopUpdateSource(http, publicKey);
        manager = new UpdateManager(source);
        stateFile = Path.Combine(profile, "desktop-update.json");
        enabled = manager.IsInstalled && publicKey is not null &&
            VelopackLocator.Current.AppId == DesktopUpdateSource.PackageId &&
            VelopackLocator.Current.Channel == DesktopUpdateSource.Channel;
        if (!enabled)
        {
            status = "Atualizações Desktop estão disponíveis na instalação oficial com chave pública.";
            return;
        }

        try
        {
            if (File.Exists(stateFile) && new FileInfo(stateFile).Length < 100 * 1024)
            {
                var asset = ReadPending();
                if (asset.Version > manager.CurrentVersion && File.Exists(PackagePath(asset)))
                    pending = asset;
            }
        }
        catch (Exception error) when (UpdateError(error)) { status = "A atualização Desktop preparada é inválida."; }
    }

    internal VelopackAsset? ApplyOnExit { get; private set; }

    internal object View() => new
    {
        installed = AppInfoHandler.Version, available = available?.TargetFullRelease.Version.ToString(),
        notes = available?.TargetFullRelease.NotesMarkdown,
        status, enabled, busy, pending = pending is not null,
        canDownload = available is not null && pending is null && !busy
    };

    internal async Task Check()
    {
        EnsureIdle();
        busy = true;
        status = "Consultando as versões Desktop…";
        try
        {
            available = await manager.CheckForUpdatesAsync();
            DiagnosticLog.Record(DiagnosticEvent.DesktopUpdate_Checked);
            status = available is null ? "O Desktop está em dia." : "Atualização Desktop disponível.";
        }
        catch (Exception error) when (UpdateError(error))
        {
            DiagnosticLog.Record(DiagnosticEvent.DesktopUpdate_Failed, error);
            available = null;
            status = "Não foi possível consultar ou validar as versões Desktop.";
        }
        finally { busy = false; }
    }

    internal async Task Download(CancellationToken closing)
    {
        EnsureIdle();
        if (available is not { } update || source.SelectedFeed is not { } feed || pending is not null)
            throw new BridgeException("DESKTOP_UPDATE_UNAVAILABLE", "Verifique se há uma atualização Desktop disponível.");
        busy = true;
        status = "Baixando e validando a atualização Desktop…";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(closing);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        try
        {
            var asset = source.Authenticate(feed);
            await manager.DownloadUpdatesAsync(update, cancelToken: timeout.Token);
            var path = PackagePath(asset);
            try { await DesktopUpdateSource.VerifyLocal(path, asset, timeout.Token); }
            catch (InvalidDataException) { File.Delete(path); throw; }
            Directory.CreateDirectory(Path.GetDirectoryName(stateFile)!);
            var tmp = stateFile + ".tmp";
            await File.WriteAllBytesAsync(tmp, JsonSerializer.SerializeToUtf8Bytes(feed), timeout.Token);
            File.Move(tmp, stateFile, overwrite: true);
            pending = asset;
            DiagnosticLog.Record(DiagnosticEvent.DesktopUpdate_Staged);
            status = "Atualização Desktop pronta. Reinicie quando puder interromper o chat.";
        }
        catch (Exception error) when (UpdateError(error))
        {
            if (!closing.IsCancellationRequested) DiagnosticLog.Record(DiagnosticEvent.DesktopUpdate_Failed, error);
            status = "Não foi possível baixar ou validar a atualização Desktop.";
        }
        finally { busy = false; }
    }

    internal async Task PrepareApply(CancellationToken cancellation)
    {
        EnsureIdle();
        if (pending is null) throw new BridgeException("NO_DESKTOP_UPDATE", "Nenhuma atualização Desktop preparada.");
        busy = true;
        try
        {
            var asset = ReadPending();
            if (asset.Version <= manager.CurrentVersion)
                throw new InvalidDataException("Versão Desktop preparada inválida.");
            await DesktopUpdateSource.VerifyLocal(PackagePath(asset), asset, cancellation);
            ApplyOnExit = asset;
            DiagnosticLog.Record(DiagnosticEvent.DesktopUpdate_Applying);
        }
        catch (Exception error) when (UpdateError(error))
        {
            DiagnosticLog.Record(DiagnosticEvent.DesktopUpdate_Failed, error);
            File.Delete(stateFile);
            pending = null;
            status = "O pacote Desktop preparado é inválido. Baixe novamente.";
            throw new BridgeException("INVALID_DESKTOP_UPDATE", status);
        }
        finally { busy = false; }
    }

    internal void Register(BridgeMethodRegistry methods, Action close)
    {
        methods.Register("desktopUpdates.status", (parameters, _) =>
        {
            AppInfoHandler.RequireNoParameters(parameters);
            return ValueTask.FromResult<object?>(View());
        });
        methods.Register("desktopUpdates.check", async (parameters, _) =>
        {
            AppInfoHandler.RequireNoParameters(parameters);
            await Check();
            return View();
        });
        methods.Register("desktopUpdates.download", async (parameters, token) =>
        {
            AppInfoHandler.RequireNoParameters(parameters);
            await Download(token);
            return View();
        });
        methods.Register("desktopUpdates.restart", async (parameters, token) =>
        {
            AppInfoHandler.RequireNoParameters(parameters);
            await PrepareApply(token);
            close();
            return null;
        });
    }

    internal void LaunchApply(string[] args) =>
        manager.WaitExitThenApplyUpdates(ApplyOnExit!, silent: false, restart: true, restartArgs: args);

    private VelopackAsset ReadPending() => source.Authenticate(
        JsonSerializer.Deserialize<DesktopUpdateSource.SignedFeed>(File.ReadAllBytes(stateFile))
        ?? throw new InvalidDataException("Atualização Desktop preparada inválida."));

    private static string PackagePath(VelopackAsset asset) => Path.Combine(VelopackLocator.Current.PackagesDir!, asset.FileName);

    private void EnsureIdle()
    {
        if (!enabled || busy)
            throw new BridgeException("DESKTOP_UPDATE_UNAVAILABLE", "Atualizações Desktop indisponíveis no momento.");
    }

    private static bool UpdateError(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException or
        System.Security.Cryptography.CryptographicException or HttpRequestException or OperationCanceledException or
        FormatException or ArgumentException or InvalidOperationException or JsonException or Velopack.Exceptions.AcquireLockFailedException or Velopack.Exceptions.ChecksumFailedException or Velopack.Exceptions.NotInstalledException;
}
