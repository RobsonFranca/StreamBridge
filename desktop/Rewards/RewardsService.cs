using System.Text.Json;
using System.Text.RegularExpressions;
using StreamBridge.Desktop.Bridge;

namespace StreamBridge.Desktop.Rewards;

internal sealed class RewardsService(string profile)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const int MaxCache = 2 * RewardSources.MaxResponse;
    private readonly Dictionary<string, SemaphoreSlim> gates = new(StringComparer.Ordinal)
    {
        ["twitch"] = new(1, 1),
        ["kick"] = new(1, 1)
    };

    internal void Register(BridgeMethodRegistry methods) =>
        methods.Register("rewards.list", async (input, cancellation) =>
        {
            if (input.EnumerateObject().Count() != 3 ||
                !input.TryGetProperty("platform", out var platformValue) || platformValue.ValueKind != JsonValueKind.String ||
                !input.TryGetProperty("channel", out var channelValue) || channelValue.ValueKind != JsonValueKind.String ||
                !input.TryGetProperty("refresh", out var refresh) || refresh.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new BridgeException("INVALID_PARAMS", "Informe a plataforma, o canal e o tipo de consulta.");

            var platform = platformValue.GetString()!;
            var channel = channelValue.GetString()!;
            if (!gates.TryGetValue(platform, out var gate) || channel.Length > 64 ||
                !Regex.IsMatch(channel, platform == "twitch" ? @"\A[a-z0-9_]{1,25}\z" : @"\A[a-z0-9_-]{1,64}\z"))
                throw new BridgeException("INVALID_PARAMS", "Nome de canal inválido para a plataforma.");
            var file = Path.Combine(profile, "rewards", platform + ".json");
            await gate.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                var cached = ReadCache(file, platform, channel);
                if (!refresh.GetBoolean())
                    return Reply(cached, cached is null ? null : "cache");

                try
                {
                    var snapshot = await RewardSources.Fetch(platform, channel, cancellation).ConfigureAwait(false);
                    cancellation.ThrowIfCancellationRequested();
                    WriteCache(file, snapshot);
                    return Reply(snapshot, "network");
                }
                catch (InvalidDataException error)
                {
                    return Reply(cached, cached is null ? null : "cache", error.Message);
                }
                catch (Exception error) when (!cancellation.IsCancellationRequested &&
                    error is HttpRequestException or IOException or JsonException or OperationCanceledException)
                {
                    var message = error is HttpRequestException { StatusCode: { } status }
                        ? $"A plataforma respondeu HTTP {(int)status}."
                        : "Não foi possível consultar a plataforma agora.";
                    return Reply(cached, cached is null ? null : "cache", message);
                }
            }
            finally { gate.Release(); }
        });

    internal async Task<Reward?> ResolveKickTitle(string channel, string title, CancellationToken cancellation)
    {
        var file = Path.Combine(profile, "rewards", "kick.json");
        var gate = gates["kick"];
        await gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            var snapshot = ReadCache(file, "kick", channel);
            if (snapshot is null || DateTimeOffset.UtcNow - snapshot.UpdatedAt > TimeSpan.FromMinutes(2))
            {
                snapshot = await RewardSources.Fetch("kick", channel, cancellation).ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
                WriteCache(file, snapshot);
            }

            var matches = snapshot.Rewards.Where(reward => reward.Title == title).Take(2).ToArray();
            return matches is [{ Id.Length: > 0 } match] ? match : null;
        }
        catch (Exception error) when (!cancellation.IsCancellationRequested &&
            error is HttpRequestException or IOException or InvalidDataException or JsonException or OperationCanceledException)
        {
            return null;
        }
        finally { gate.Release(); }
    }


    private static JsonElement Reply(RewardSnapshot? snapshot, string? source, string? error = null) =>
        JsonSerializer.SerializeToElement(new { snapshot, source, error }, Json);

    private static RewardSnapshot? ReadCache(string file, string platform, string channel)
    {
        try
        {
            var info = new FileInfo(file);
            if (!info.Exists || info.Length > MaxCache) return null;
            using var stream = info.OpenRead();
            var snapshot = JsonSerializer.Deserialize<RewardSnapshot>(stream, Json);
            return snapshot is { Rewards: not null } && snapshot.Platform == platform && snapshot.Channel == channel
                ? snapshot : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        { return null; }
    }

    private static void WriteCache(string file, RewardSnapshot snapshot)
    {
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(snapshot, Json);
            if (bytes.Length > MaxCache) return;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, file, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}
