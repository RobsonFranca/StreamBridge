using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace StreamBridge.Desktop.Auth;

internal sealed record OAuthAccount(string Name, string? Avatar, string? Channel, string? ChannelId, string[] Scopes);

internal sealed class WorkerFailure(HttpStatusCode status, DateTimeOffset? retryAt = null)
    : HttpRequestException(status switch
    {
        HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized => "Parâmetros ou autorização inválidos. Reconecte a Kick.",
        HttpStatusCode.TooManyRequests => $"Limite de solicitações da Kick atingido. Tente após {retryAt?.LocalDateTime:T}.",
        HttpStatusCode.InternalServerError => "Erro de configuração do serviço de autenticação da Kick.",
        HttpStatusCode.BadGateway => "A comunicação com a Kick falhou ou a resposta foi inválida.",
        _ => "Serviço de autenticação da Kick temporariamente indisponível."
    }, null, status)
{
    internal DateTimeOffset? RetryAt => retryAt;
}

internal sealed class OAuthProvider(OAuthConfiguration config, HttpClient http)
{
    internal async Task<OAuthTokens> Exchange(string code, string verifier, CancellationToken token) =>
        await GetTokens(new()
        {
            ["grant_type"] = "authorization_code", ["code"] = code,
            ["code_verifier"] = verifier
        }, null, token).ConfigureAwait(false);

    internal async Task<OAuthTokens> Refresh(OAuthTokens previous, CancellationToken token) =>
        await GetTokens(new()
        {
            ["grant_type"] = "refresh_token", ["refresh_token"] = previous.RefreshToken!
        }, previous, token).ConfigureAwait(false);

    private async Task<OAuthTokens> GetTokens(Dictionary<string, string> fields, OAuthTokens? previous, CancellationToken token)
    {
        if (!config.IsKick)
        {
            fields["client_id"] = config.ClientId;
            if (previous is null) fields["redirect_uri"] = config.Redirect.OriginalString;
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, config.TokenUrl);
        request.Content = new FormUrlEncodedContent(fields);
        using var document = await Send(request, token, worker: config.IsKick).ConfigureAwait(false);
        var data = document.RootElement;
        var access = String(data, "access_token");
        var expiry = Field(data, "expires_in").ToString();
        var refresh = String(data, "refresh_token");
        if (string.IsNullOrWhiteSpace(access) || !int.TryParse(expiry, out var seconds) || seconds <= 0 ||
            (config.IsKick && !string.Equals(String(data, "token_type"), "bearer", StringComparison.OrdinalIgnoreCase)))
        {
            if (config.IsKick) throw new WorkerFailure(HttpStatusCode.BadGateway);
            throw new OAuthFailure("O provedor não retornou uma sessão utilizável.");
        }
        var scope = Field(data, "scope");
        var scopes = scope.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
            ? previous?.Scopes ?? [] : Scopes(scope);
        return new(config.ClientId, access, string.IsNullOrWhiteSpace(refresh) ? previous?.RefreshToken : refresh,
            DateTimeOffset.UtcNow.AddSeconds(seconds), scopes);
    }

    internal async Task<OAuthAccount> Validate(OAuthTokens session, CancellationToken token)
    {
        if (!config.IsKick)
        {
            using var validation = new HttpRequestMessage(HttpMethod.Get, config.Host + "/validate");
            validation.Headers.Authorization = new AuthenticationHeaderValue("OAuth", session.AccessToken);
            using var verified = await Send(validation, token).ConfigureAwait(false);
            var data = verified.RootElement;
            var login = String(data, "login");
            var id = String(data, "user_id");
            if (String(data, "client_id") != config.ClientId || login is null || id is null)
                throw new OAuthFailure("A sessão não corresponde ao aplicativo Twitch configurado.");
            using var user = await Get("https://api.twitch.tv/helix/users", session, token).ConfigureAwait(false);
            var row = First(user.RootElement);
            return new(String(row, "display_name") ?? login, Avatar(String(row, "profile_image_url")),
                login, id, Scopes(Field(data, "scopes")));
        }

        using var users = await Get("https://api.kick.com/public/v1/users", session, token).ConfigureAwait(false);
        var account = First(users.RootElement);
        var userId = Identifier(account, "user_id");
        if (userId is null) throw new OAuthFailure("A Kick não retornou a conta autenticada.");
        string? channel = null;
        if (session.Scopes.Contains("channel:read"))
        {
            using var channels = await Get("https://api.kick.com/public/v1/channels?broadcaster_user_id=" +
                Uri.EscapeDataString(userId), session, token).ConfigureAwait(false);
            var row = First(channels.RootElement);
            if (Identifier(row, "broadcaster_user_id") == userId) channel = String(row, "slug");
        }
        return new(String(account, "name") ?? String(account, "username") ?? "Conta Kick",
            Avatar(String(account, "profile_picture")), channel, channel is null ? null : userId, session.Scopes);
    }

    internal async Task<bool> RevokeTwitch(OAuthTokens session, CancellationToken token)
    {
        if (config.IsKick) throw new InvalidOperationException();
        var complete = true;
        foreach (var value in new[] { session.RefreshToken, session.AccessToken })
        {
            if (string.IsNullOrEmpty(value)) continue;
            using var request = new HttpRequestMessage(HttpMethod.Post, config.Host + "/revoke");
            request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
                { ["client_id"] = config.ClientId, ["token"] = value });
            using var response = await http.SendAsync(request, token).ConfigureAwait(false);
            complete &= response.IsSuccessStatusCode ||
                response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized;
        }
        return complete;
    }

    internal async Task<JsonElement> GetKickRedemptions(OAuthTokens session, string status, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        using var response = await Get("https://api.kick.com/public/v1/channels/rewards/redemptions?status=" +
            Uri.EscapeDataString(status), session, timeout.Token).ConfigureAwait(false);
        // Never let a response echo credentials from the current OAuth session into WebView2.
        var json = response.RootElement.GetRawText();
        foreach (var secret in new[] { session.AccessToken, session.RefreshToken })
        {
            if (!string.IsNullOrEmpty(secret))
                json = json.Replace(JsonSerializer.Serialize(secret)[1..^1], "[oculto]", StringComparison.Ordinal)
                    .Replace(secret, "[oculto]", StringComparison.Ordinal);
        }
        using var sanitized = JsonDocument.Parse(json);
        return sanitized.RootElement.Clone();
    }

    private async Task<JsonDocument> Get(string url, OAuthTokens session, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        if (!config.IsKick) request.Headers.Add("Client-ID", config.ClientId);
        return await Send(request, token).ConfigureAwait(false);
    }

    private async Task<JsonDocument> Send(HttpRequestMessage request, CancellationToken token, bool worker = false)
    {
        // ResponseHeadersRead otherwise leaves the body outside HttpClient.Timeout.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        token = deadline.Token;
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode && worker)
        {
            var retry = response.Headers.RetryAfter;
            var now = DateTimeOffset.UtcNow;
            var delta = retry?.Delta ?? TimeSpan.Zero;
            var until = retry?.Date ?? (delta > DateTimeOffset.MaxValue - now ? DateTimeOffset.MaxValue : now.Add(delta));
            if (response.StatusCode == HttpStatusCode.TooManyRequests && until <= now)
                until = now.AddMinutes(1);
            throw new WorkerFailure(response.StatusCode, until > now ? until : null);
        }
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException("O provedor rejeitou a solicitação OAuth.", null, response.StatusCode);
        await using var content = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var buffer = new byte[256 * 1024 + 1];
        var length = await content.ReadAtLeastAsync(buffer, buffer.Length, false, token).ConfigureAwait(false);
        if (length == buffer.Length) throw new OAuthFailure("Resposta OAuth acima do limite.");
        try { return JsonDocument.Parse(buffer.AsMemory(0, length)); }
        catch (JsonException) when (worker) { throw new WorkerFailure(HttpStatusCode.BadGateway); }
    }

    private static string? Avatar(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var url) && url.Scheme == "https" &&
        url.IsDefaultPort && url.UserInfo.Length == 0 ? url.AbsoluteUri : null;

    private static JsonElement Field(JsonElement data, string key) =>
        data.ValueKind == JsonValueKind.Object && data.TryGetProperty(key, out var value) ? value : default;

    private static JsonElement First(JsonElement data) =>
        Field(data, "data") is { ValueKind: JsonValueKind.Array } rows && rows.GetArrayLength() > 0 ? rows[0] : default;

    private static string? String(JsonElement data, string key) =>
        Field(data, key) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static string? Identifier(JsonElement data, string key) =>
        String(data, key) ?? (Field(data, key) is { ValueKind: JsonValueKind.Number } value ? value.GetRawText() : null);

    private static string[] Scopes(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString()!.Split(' ', StringSplitOptions.RemoveEmptyEntries),
        JsonValueKind.Array => value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String)
            .Select(item => item.GetString()!).ToArray(),
        _ => []
    };
}
