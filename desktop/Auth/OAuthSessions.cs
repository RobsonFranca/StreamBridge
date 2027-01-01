using System.ComponentModel;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using StreamBridge.Desktop.Bridge;

namespace StreamBridge.Desktop.Auth;

internal sealed class OAuthSessions
{
    private sealed record View(string State, string Message, OAuthAccount? Account = null, string[]? MissingScopes = null);
    private sealed class Slot(OAuthConfiguration? config, OAuthVault vault, HttpClient http, string label)
    {
        internal OAuthConfiguration? Config { get; } = config;
        internal OAuthProvider? Provider { get; } = config is null ? null : new(config, http);
        internal OAuthVault Vault { get; } = vault;
        internal SemaphoreSlim Gate { get; } = new(1, 1);
        internal OAuthTokens? Tokens;
        internal bool PendingWrite;
        internal View Status = config is null ? new("unconfigured", $"Configure o OAuth de {label} para conectar.")
            : new("disconnected", "Conta desconectada.");
        internal DateTimeOffset CheckAfter;
        internal DateTimeOffset RetryAfter;
    }

    private static readonly HttpClient DefaultHttp = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false
    }) { Timeout = TimeSpan.FromSeconds(12) };
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly Dictionary<string, Slot> slots;
    private readonly object loginLock = new();
    private readonly Action<Uri>? open;
    private (string Name, CancellationTokenSource Cancel)? login;

    internal OAuthSessions(string profile, HttpClient? http = null, Action<Uri>? open = null)
    {
        http ??= DefaultHttp;
        this.open = open;
        slots = new(StringComparer.Ordinal)
        {
            ["twitch"] = new(OAuthConfiguration.Twitch, new(profile, "twitch"), http, "Twitch"),
            ["kick"] = new(OAuthConfiguration.Kick, new(profile, "kick"), http, "Kick")
        };
    }

    internal void Register(BridgeMethodRegistry methods)
    {
        string Name(JsonElement request)
        {
            if (request.EnumerateObject().Count() != 1 || !request.TryGetProperty("platform", out var value) ||
                value.ValueKind != JsonValueKind.String || value.GetString() is not { } name || name is not ("twitch" or "kick"))
                throw new BridgeException("INVALID_PARAMS", "Selecione Twitch ou Kick.");
            return name;
        }

        methods.Register("auth.status", (p, _) =>
        {
            AppInfoHandler.RequireNoParameters(p);
            return ValueTask.FromResult<object?>(JsonSerializer.SerializeToElement(new
            {
                twitch = slots["twitch"].Status, kick = slots["kick"].Status
            }, Json));
        });
        methods.Register("auth.connect", async (p, token) => JsonSerializer.SerializeToElement(await Connect(Name(p), token), Json));
        methods.Register("auth.disconnect", async (p, token) => JsonSerializer.SerializeToElement(await Disconnect(Name(p), token), Json));
        methods.Register("rewards.kick.inspectRedemptions", async (p, cancellation) =>
        {
            if (p.EnumerateObject().Count() != 1 || !p.TryGetProperty("status", out var value) ||
                value.ValueKind != JsonValueKind.String || value.GetString() is not ("pending" or "accepted" or "rejected"))
                throw new BridgeException("INVALID_PARAMS", "Selecione um estado de resgate válido.");

            var slot = slots["kick"];
            await Maintain(slot, cancellation).ConfigureAwait(false);
            if (slot.Provider is not { } provider || slot.Tokens is not { } session ||
                slot.Status.State is not ("connected" or "limited") || slot.Status.Account is not { } account)
                throw new BridgeException("KICK_AUTH_REQUIRED", "Conecte a conta da Kick em Conexões.");
            if (!account.Scopes.Contains("channel:rewards:read", StringComparer.Ordinal))
                throw new BridgeException("KICK_SCOPE_REQUIRED", "Reautorize a Kick com a permissão de leitura de recompensas.");

            try
            {
                return await provider.GetKickRedemptions(session, value.GetString()!, cancellation).ConfigureAwait(false);
            }
            catch (HttpRequestException error) when (error.StatusCode is { } status)
            {
                throw new BridgeException("KICK_API_HTTP", $"A API oficial da Kick respondeu HTTP {(int)status}.");
            }
            catch (Exception error) when (!cancellation.IsCancellationRequested &&
                (IsExpected(error) || error is OperationCanceledException))
            {
                throw new BridgeException("KICK_API_UNAVAILABLE", "Não foi possível ler a resposta da API oficial da Kick.");
            }
        });
        methods.Register("auth.cancel", (p, _) =>
        {
            var name = Name(p);
            lock (loginLock) { if (login is { } pending && pending.Name == name) pending.Cancel.Cancel(); }
            return ValueTask.FromResult<object?>(null);
        });
    }

    internal async Task Run(CancellationToken cancellation)
    {
        try
        {
            await Task.WhenAll(slots.Values.Select(slot => Restore(slot, cancellation))).ConfigureAwait(false);
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
            while (await timer.WaitForNextTickAsync(cancellation).ConfigureAwait(false))
                await Task.WhenAll(slots.Values.Select(slot => Maintain(slot, cancellation))).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
    }

    private async Task Restore(Slot slot, CancellationToken cancellation)
    {
        if (slot.Config is null) return;
        await slot.Gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            slot.Tokens = slot.Vault.Read();
            if (slot.Tokens is { } session && session.ClientId == slot.Config.ClientId)
                await Update(slot, cancellation).ConfigureAwait(false);
            else if (slot.Tokens is not null) Expire(slot, "A configuração OAuth mudou. Reconecte a conta.");
        }
        catch (Exception error) when (IsStorageError(error))
        { slot.Status = new("expired", "Não foi possível abrir a sessão salva. Reconecte a conta."); }
        finally { slot.Gate.Release(); }
    }

    private async Task Maintain(Slot slot, CancellationToken cancellation)
    {
        if (!await slot.Gate.WaitAsync(0, cancellation).ConfigureAwait(false)) return;
        try
        {
            if (DateTimeOffset.UtcNow >= slot.RetryAfter && slot.Tokens is { } session &&
                (DateTimeOffset.UtcNow >= slot.CheckAfter ||
                session.ExpiresAt <= DateTimeOffset.UtcNow.AddMinutes(2)))
                await Update(slot, cancellation).ConfigureAwait(false);
        }
        finally { slot.Gate.Release(); }
    }

    // Future native consumers can use a validated token without passing it through WebView2.
    internal async Task<string?> TokenFor(string platform, CancellationToken cancellation)
    {
        if (!slots.TryGetValue(platform, out var slot)) return null;
        await Maintain(slot, cancellation).ConfigureAwait(false);
        return slot.Status.State == "connected" ? slot.Tokens?.AccessToken : null;
    }

    private async Task<View> Connect(string platform, CancellationToken closing)
    {
        var slot = slots[platform];
        if (slot.Config is not { } config || slot.Provider is null) return slot.Status;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(closing);
        using var userCancel = new CancellationTokenSource();
        using var registration = userCancel.Token.Register(timeout.Cancel);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        lock (loginLock)
        {
            if (login is not null) throw new BridgeException("AUTH_BUSY", "Conclua ou cancele a autorização em andamento.");
            login = (platform, userCancel);
        }

        try
        {
            await slot.Gate.WaitAsync(timeout.Token).ConfigureAwait(false);
            try
            {
                if (DateTimeOffset.UtcNow < slot.RetryAfter)
                    return slot.Status with { Message = $"Aguarde até {slot.RetryAfter.LocalDateTime:T} para tentar novamente." };
                var previous = slot.Status;
                slot.Status = new("connecting", "Aguardando autorização no navegador.");
                try
                {
                    var (code, verifier) = await OAuthLoopback.Authorize(config, timeout.Token, open,
                        reauthorize: previous.State == "limited").ConfigureAwait(false);
                    var tokens = await slot.Provider.Exchange(code, verifier, timeout.Token).ConfigureAwait(false);
                    var account = await slot.Provider.Validate(tokens, timeout.Token).ConfigureAwait(false);
                    timeout.Token.ThrowIfCancellationRequested();
                    Store(slot, tokens);
                    Connected(slot, account);
                }
                catch (Exception error) when (IsExpected(error))
                {
                    if (error is WorkerFailure { RetryAt: { } until }) slot.RetryAfter = until;
                    slot.Status = new(previous.Account is null ? "error" : previous.State, ConnectMessage(config, error, userCancel),
                        previous.Account, previous.MissingScopes);
                }
                return slot.Status;
            }
            finally { slot.Gate.Release(); }
        }
        finally { lock (loginLock) login = null; }
    }

    private async Task<View> Disconnect(string platform, CancellationToken cancellation)
    {
        var slot = slots[platform];
        lock (loginLock)
            if (login is { } pending && pending.Name == platform) pending.Cancel.Cancel();
        // Finish local logout even if the bridge caller times out while refresh owns the gate.
        await slot.Gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            try { slot.Vault.Remove(); }
            catch (Exception error) when (IsStorageError(error))
            { throw new BridgeException("AUTH_LOCAL_DELETE", "Não foi possível remover a sessão local."); }
            var tokens = slot.Tokens;
            slot.Tokens = null;
            slot.PendingWrite = false;
            if (slot.Config is null) return slot.Status;
            var revoked = true;
            if (slot.Config.IsKick) return slot.Status = new("disconnected", "Conta Kick desconectada neste computador.");
            if (tokens is not null && slot.Provider is not null)
            {
                try { revoked = await slot.Provider.RevokeTwitch(tokens, cancellation).ConfigureAwait(false); }
                catch (Exception error) when (IsExpected(error)) { revoked = false; }
            }
            return slot.Status = new("disconnected", revoked ? "Conta desconectada."
                : "Sessão local removida. O provedor não confirmou a revogação.");
        }
        finally { slot.Gate.Release(); }
    }

    private async Task Update(Slot slot, CancellationToken cancellation)
    {
        var tokens = slot.Tokens!;
        var provider = slot.Provider!;
        try
        {
            if (slot.PendingWrite) Store(slot, tokens);
            var renew = tokens.ExpiresAt <= DateTimeOffset.UtcNow.AddMinutes(2) && tokens.RefreshToken is not null;
            if (renew)
                tokens = await Refresh(slot, provider, tokens, cancellation).ConfigureAwait(false);
            OAuthAccount account;
            try { account = await provider.Validate(tokens, cancellation).ConfigureAwait(false); }
            catch (HttpRequestException error) when (!renew && error.StatusCode == HttpStatusCode.Unauthorized && tokens.RefreshToken is not null)
            {
                tokens = await Refresh(slot, provider, tokens, cancellation).ConfigureAwait(false);
                account = await provider.Validate(tokens, cancellation).ConfigureAwait(false);
            }
            if (tokens.ExpiresAt <= DateTimeOffset.UtcNow) Expire(slot, "Sessão expirada. Reconecte a conta.");
            else Connected(slot, account);
        }
        catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.Unauthorized ||
            (error.StatusCode == HttpStatusCode.BadRequest && (error is WorkerFailure || !slot.Config!.IsKick)))
        { Expire(slot, "Sessão expirada ou revogada. Reconecte a conta."); }
        catch (Exception error) when (!cancellation.IsCancellationRequested && IsExpected(error))
        {
            var worker = error as WorkerFailure;
            slot.RetryAfter = worker?.RetryAt ?? DateTimeOffset.UtcNow.AddMinutes(1);
            slot.CheckAfter = slot.RetryAfter;
            slot.Status = new("unavailable", worker?.Message ?? "Não foi possível validar a sessão agora. Tentaremos novamente.", slot.Status.Account);
        }
    }

    private static async Task<OAuthTokens> Refresh(Slot slot, OAuthProvider provider, OAuthTokens tokens, CancellationToken cancellation)
    {
        var refreshed = await provider.Refresh(tokens, cancellation).ConfigureAwait(false);
        // Keep the rotated credential in memory even if the disk is temporarily unavailable.
        slot.Tokens = refreshed;
        slot.PendingWrite = true;
        Store(slot, refreshed);
        return refreshed;
    }

    private static void Store(Slot slot, OAuthTokens tokens)
    {
        slot.Vault.Write(tokens);
        slot.PendingWrite = false;
        slot.Tokens = tokens;
    }

    private static void Connected(Slot slot, OAuthAccount account)
    {
        slot.CheckAfter = DateTimeOffset.UtcNow.AddMinutes(45);
        var config = slot.Config!;
        var missing = config.Scopes.Except(account.Scopes, StringComparer.Ordinal).ToArray();
        var complete = missing.Length == 0;
        var message = complete ? "Conta conectada." : config.IsKick
            ? "Conta conectada com permissões faltantes. Reconecte para revisar a autorização."
            : "Conta conectada com permissões faltantes. Reautorize a conta para concedê-las.";
        slot.Status = new(complete ? "connected" : "limited", message, account, missing);
    }

    private static void Expire(Slot slot, string message)
    {
        slot.Tokens = null;
        slot.PendingWrite = false;
        try { slot.Vault.Remove(); }
        catch (Exception error) when (IsStorageError(error)) { }
        slot.Status = new("expired", message);
    }

    private static string ConnectMessage(OAuthConfiguration config, Exception error, CancellationTokenSource userCancel) => error switch
    {
        OperationCanceledException => userCancel.IsCancellationRequested ? "Autorização cancelada." : "Tempo de autorização esgotado.",
        WorkerFailure worker => worker.Message,
        OAuthFailure failure => failure.Message,
        HttpRequestException { StatusCode: HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized } when !config.IsKick =>
            "A Twitch rejeitou a autorização. Confira se o aplicativo é Público e se a URL de retorno coincide com o cadastro.",
        HttpRequestException { StatusCode: HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized } =>
            "A Kick rejeitou a autorização. Confira o aplicativo, as credenciais e a URL de retorno cadastrada.",
        _ when IsStorageError(error) => "Não foi possível gravar ou abrir a sessão protegida.",
        _ => "Não foi possível concluir a conexão com o provedor."
    };

    private static bool IsStorageError(Exception error) =>
        error is IOException or UnauthorizedAccessException or CryptographicException or JsonException;

    private static bool IsExpected(Exception error) => IsStorageError(error) ||
        error is HttpRequestException or OAuthFailure or OperationCanceledException or Win32Exception;
}
