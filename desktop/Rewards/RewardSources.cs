using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;

namespace StreamBridge.Desktop.Rewards;

internal sealed record Reward(string Id, string? Title, string? Description, long? Cost, string? Image,
    string? Color, string Availability, string? Type = null);
internal sealed record RewardSnapshot(string Platform, string Channel, string? ChannelId, string? ChannelName,
    DateTimeOffset UpdatedAt, Reward[] Rewards);

internal static class RewardSources
{
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
    internal const int MaxResponse = 1024 * 1024;
    private const string TwitchUrl = "https://gql.twitch.tv/gql";
    private const string TwitchClientId = "kimne78kx3ncx6brgo4mv6wki5h1ko";

    internal static async Task<RewardSnapshot> Fetch(string platform, string channel, CancellationToken cancellation)
    {
        var twitch = platform == "twitch";
        using var request = twitch
            ? new HttpRequestMessage(HttpMethod.Post, TwitchUrl)
            : new HttpRequestMessage(HttpMethod.Get, $"https://kick.com/api/v2/channels/{Uri.EscapeDataString(channel)}/rewards?is_enabled=true");
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.UserAgent.ParseAdd("StreamBridge");
        if (twitch)
        {
            // Public client ID supplied for the persisted query. No account access token or cookies.
            request.Headers.Add("Client-ID", TwitchClientId);
            var payload = new[] { new
            {
                operationName = "ChannelPointsContext",
                variables = new { channelLogin = channel, includeGoalTypes = new[] { "CREATOR", "BOOST" } },
                extensions = new { persistedQuery = new
                {
                    version = 1,
                    sha256Hash = "33884dcfeab64eb44c2d61255145643cf69ea993e0c6c2ecb0fa46238586a111"
                } }
            } };
            var body = JsonSerializer.Serialize(payload);
            var curl = Path.Combine(Environment.SystemDirectory, "curl.exe");
            if (OperatingSystem.IsWindows() && File.Exists(curl))
                return await FetchTwitchOnWindows(curl, body, channel, cancellation).ConfigureAwait(false);
            request.Content = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(body));
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        using var json = JsonDocument.Parse(await ReadBytes(stream, timeout.Token).ConfigureAwait(false));
        return twitch ? Twitch(json.RootElement, channel) : Kick(json.RootElement, channel);
    }

    private static async Task<RewardSnapshot> FetchTwitchOnWindows(string curl, string payload,
        string channel, CancellationToken cancellation)
    {
        // The Twitch endpoint currently returns an empty GraphQL result with HttpClient on Windows.
        // Use the same anonymous request through the Windows HTTP client that returns the public list.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        timeout.Token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(curl)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
        };
        foreach (var arg in new[] {
            "--disable", "--silent", "--fail", "--max-time", "10", "--proto", "=https",
            "--max-filesize", MaxResponse.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-H", $"Client-ID: {TwitchClientId}", "-H", "Content-Type: application/json",
            "--data-binary", payload, TwitchUrl
        }) start.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = start };
        try
        {
            if (!process.Start()) throw new HttpRequestException("Não foi possível iniciar a consulta da Twitch.");
        }
        catch (System.ComponentModel.Win32Exception error)
        { throw new HttpRequestException("Não foi possível iniciar a consulta da Twitch.", error); }

        try
        {
            var buffer = await ReadBytes(process.StandardOutput.BaseStream, timeout.Token).ConfigureAwait(false);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            if (process.ExitCode != 0) throw new HttpRequestException("A consulta da Twitch falhou.");
            using var json = JsonDocument.Parse(buffer);
            return Twitch(json.RootElement, channel);
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(); }
                catch (InvalidOperationException) { }
            }
        }
    }

    private static async Task<ReadOnlyMemory<byte>> ReadBytes(Stream stream, CancellationToken cancellation)
    {
        var buffer = new byte[MaxResponse + 1];
        var length = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, cancellation)
            .ConfigureAwait(false);
        if (length > MaxResponse) throw new InvalidDataException("Resposta de resgates acima do limite.");
        return buffer.AsMemory(0, length);
    }

    internal static RewardSnapshot Twitch(JsonElement root, string channel)
    {
        if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() == 1) root = root[0];
        if (Field(root, "errors") is { ValueKind: JsonValueKind.Array } errors && errors.GetArrayLength() > 0)
            throw MissingTwitch();
        var community = Field(Field(root, "data"), "community");
        var twitchChannel = Field(community, "channel");
        var points = Field(twitchChannel, "communityPointsSettings");
        var custom = Field(points, "customRewards");
        var automatic = Field(points, "automaticRewards");
        if (custom.ValueKind != JsonValueKind.Array && automatic.ValueKind != JsonValueKind.Array)
            throw MissingTwitch();

        var rewards = new List<Reward>();
        void Collect(JsonElement items, bool isAutomatic)
        {
            if (items.ValueKind != JsonValueKind.Array) return;
            foreach (var item in items.EnumerateArray())
            {
                var cost = Cost(item, "cost") ?? (isAutomatic ? Cost(item, "defaultCost") : null);
                if (isAutomatic && (String(item, "pricingType") is { } pricing && pricing != "POINTS" || cost is null)) continue;
                if (String(item, "id") is not { Length: > 0 } id) throw MissingTwitch();
                var image = String(Field(item, "image"), "url") ?? String(Field(item, "defaultImage"), "url");
                rewards.Add(new(id, String(item, "title"), String(item, "prompt"), cost,
                    PlatformImage("twitch", image), String(item, "backgroundColor") ?? String(item, "defaultBackgroundColor"),
                    Availability(Bool(item, "isEnabled"), Bool(item, "isPaused"), Bool(item, "isInStock")), String(item, "type")));
            }
        }

        Collect(custom, false);
        Collect(automatic, true);
        return new("twitch", channel, String(twitchChannel, "id") ?? String(community, "id"),
            String(community, "displayName"), DateTimeOffset.UtcNow, rewards.ToArray());
    }

    internal static RewardSnapshot Kick(JsonElement root, string channel)
    {
        var items = Field(root, "data");
        if (items.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("A Kick não retornou a lista de recompensas.");
        var rewards = new List<Reward>();
        foreach (var item in items.EnumerateArray())
        {
            if (String(item, "id") is not { Length: > 0 } id)
                throw new InvalidDataException("A Kick retornou uma recompensa sem identificador.");
            rewards.Add(new(id, String(item, "title"), String(item, "description"), Cost(item, "cost"), null,
                String(item, "background_color"), Availability(Bool(item, "is_enabled"), Bool(item, "is_paused"))));
        }
        // This response only supplies reward IDs. The request slug is kept separately from a channel ID/name.
        return new("kick", channel, null, null, DateTimeOffset.UtcNow, rewards.ToArray());
    }

    internal static string? PlatformImage(string platform, string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
        uri.IsDefaultPort && uri.UserInfo.Length == 0 && (platform switch
        {
            "twitch" => uri.IdnHost == "static-cdn.jtvnw.net",
            "kick" => uri.IdnHost is "files.kick.com" or "cdn.kick.com" or "images.kick.com" or "ext.cdn.kick.com",
            _ => false
        }) ? uri.AbsoluteUri : null;

    private static InvalidDataException MissingTwitch() =>
        new("A Twitch não disponibilizou a lista de recompensas nesta consulta pública.");
    private static JsonElement Field(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var field) ? field : default;
    private static string? String(JsonElement value, string name) =>
        Field(value, name) is { ValueKind: JsonValueKind.String } field ? field.GetString() : null;
    private static long? Cost(JsonElement value, string name) =>
        Field(value, name) is { ValueKind: JsonValueKind.Number } field && field.TryGetInt64(out var cost) && cost >= 0 ? cost : null;
    private static bool? Bool(JsonElement value, string name) => Field(value, name).ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null
    };

    private static string Availability(bool? enabled, bool? paused, bool? inStock = null) =>
        enabled == false ? "disabled" : paused == true ? "paused" : inStock == false ? "outOfStock" :
        enabled == true ? "available" : "unknown";
}
