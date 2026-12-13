using System.Text.RegularExpressions;

namespace StreamBridge.Desktop.Auth;

internal sealed record OAuthConfiguration(string Platform, string ClientId, string? ClientSecret, Uri Redirect,
    string[] Scopes)
{
    private static readonly string[] TwitchDesktopScopes =
    [
        "channel:read:redemptions",
        "channel:read:subscriptions",
        "moderator:read:followers",
        "bits:read",
        "channel:read:hype_train"
    ];

    internal bool IsKick => Platform == "kick";
    internal string Host => IsKick ? "https://id.kick.com/oauth" : "https://id.twitch.tv/oauth2";

    internal static Dictionary<string, string> Load()
    {
        // Only load a developer .env adjacent to the source tree, never beside an installed binary.
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (!File.Exists(Path.Combine(directory.FullName, "desktop", "StreamBridge.Desktop.csproj")) ||
                !File.Exists(Path.Combine(directory.FullName, "web", "index.html"))) continue;
            return ReadFile(Path.Combine(directory.FullName, ".env"));
        }
        return new(StringComparer.Ordinal);
    }

    internal static Dictionary<string, string> ReadFile(string path)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 64 * 1024) return values;
            foreach (var line in File.ReadLines(path))
            {
                var index = line.IndexOf('=');
                if (index <= 0) continue;
                var key = line[..index].Trim();
                if (key is not ("TWITCH_CLIENT_ID" or "TWITCH_REDIRECT_URI" or "KICK_CLIENT_ID" or
                    "KICK_CLIENT_SECRET" or "KICK_REDIRECT_URI")) continue;
                var value = line[(index + 1)..].Trim();
                if (value.Length > 1 && value[0] is '"' or '\'' && value[0] == value[^1])
                    value = value[1..^1];
                values[key] = value;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { values.Clear(); }
        return values;
    }

    internal static OAuthConfiguration? From(string platform, IReadOnlyDictionary<string, string> values)
    {
        var kick = platform == "kick";
        var prefix = kick ? "KICK_" : "TWITCH_";
        string? Get(string name) => values.GetValueOrDefault(prefix + name) ??
            (kick ? null : Environment.GetEnvironmentVariable(prefix + name));
        var client = Get("CLIENT_ID");
        var secret = kick ? Get("CLIENT_SECRET") : null;
        if (string.IsNullOrWhiteSpace(client) || (kick && string.IsNullOrWhiteSpace(secret)) ||
            !Uri.TryCreate(Get("REDIRECT_URI"), UriKind.Absolute, out var redirect) ||
            redirect.Scheme != "http" || redirect.Host is not ("localhost" or "127.0.0.1") ||
            redirect.Port is < 1024 or > 65535 || redirect.UserInfo.Length != 0 ||
            redirect.Fragment.Length != 0 || redirect.Query.Length != 0 ||
            !Regex.IsMatch(redirect.AbsolutePath, @"\A/[a-zA-Z0-9/_-]+\z"))
            return null;
        return new(platform, client, secret, redirect, kick
            ? ["user:read", "channel:read", "channel:rewards:read", "events:subscribe"]
            : TwitchDesktopScopes);
    }
}
