namespace StreamBridge.Desktop.Auth;

internal sealed record OAuthConfiguration(string Platform, string ClientId, Uri Redirect,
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

    internal string TokenUrl => IsKick
        ? "https://streambridge-auth.robsonfmachado8.workers.dev/token"
        : Host + "/token";

    internal static readonly OAuthConfiguration Twitch = new("twitch", "ccolmfmrdk84cha2xkkx80fbar2iii",
        new("http://localhost:8766/auth/twitch/callback"), TwitchDesktopScopes);

    internal static readonly OAuthConfiguration Kick = new("kick", "01M9RBEBQNBEKQ5N7D9VGC7X55",
        new("http://localhost:8766/auth/kick/callback"), ["user:read", "channel:read", "channel:rewards:read"]);
}
