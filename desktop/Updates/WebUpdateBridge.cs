using System.Reflection;
using System.Text.Json;
using System.Security.Cryptography;
using StreamBridge.Desktop.Bridge;

namespace StreamBridge.Desktop.Updates;

internal static class WebUpdateBridge
{
    internal static string? GetPublicKey()
    {
        using var stream = Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("StreamBridge.WebUpdatePublicKey.pem");
        if (stream is null) return null;
        using var reader = new StreamReader(stream);
        var key = reader.ReadToEnd();
        if (!key.Contains("-----BEGIN PUBLIC KEY-----", StringComparison.Ordinal) ||
            key.Contains("PRIVATE KEY", StringComparison.Ordinal)) return null;
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportFromPem(key);
            return rsa.KeySize >= 2048 ? key : null;
        }
        catch (ArgumentException) { return null; }
        catch (CryptographicException) { return null; }
    }

    internal static void Register(BridgeMethodRegistry methods, WebUpdater updater, Action confirmed, Action restart)
    {
        methods.Register("updates.status", (parameters, _) =>
        {
            AppInfoHandler.RequireNoParameters(parameters);
            return ValueTask.FromResult<object?>(updater.View());
        });
        methods.Register("updates.check", async (parameters, cancellation) =>
        {
            AppInfoHandler.RequireNoParameters(parameters);
            await updater.CheckAsync(cancellation);
            return updater.View();
        });
        methods.Register("updates.download", async (parameters, cancellation) =>
        {
            AppInfoHandler.RequireNoParameters(parameters);
            await updater.DownloadAsync(cancellation);
            return updater.View();
        });
        methods.Register("updates.automatic", (parameters, _) =>
        {
            var value = ReadSingle(parameters, "enabled");
            if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw InvalidParameters();
            updater.SetAutomatic(value.GetBoolean());
            return ValueTask.FromResult<object?>(updater.View());
        });
        methods.Register("updates.restore", (parameters, _) =>
        {
            AppInfoHandler.RequireNoParameters(parameters);
            updater.Restore();
            return ValueTask.FromResult<object?>(updater.View());
        });
        methods.Register("updates.confirmStartup", (parameters, _) =>
        {
            var value = ReadSingle(parameters, "version");
            if (value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: <= 128 } version)
                throw InvalidParameters();
            if (updater.Confirm(version)) confirmed();
            return ValueTask.FromResult<object?>(new { view = updater.View(), check = updater.TakeAutomaticCheck() });
        });
        methods.Register("updates.restart", (parameters, _) =>
        {
            AppInfoHandler.RequireNoParameters(parameters);
            if (!updater.HasPending) throw new BridgeException("NO_PENDING_UPDATE", "Nenhuma mudança preparada.");
            restart();
            return ValueTask.FromResult<object?>(null);
        });
    }

    private static JsonElement ReadSingle(JsonElement parameters, string property)
    {
        if (parameters.EnumerateObject().Count() != 1 || !parameters.TryGetProperty(property, out var value))
            throw InvalidParameters();
        return value;
    }

    private static BridgeException InvalidParameters() =>
        new("INVALID_PARAMS", "Parâmetros inválidos para a atualização Web.");
}
