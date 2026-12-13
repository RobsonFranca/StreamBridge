using System.Text.Json;
using System.Text.RegularExpressions;
using StreamBridge.Desktop.Bridge;

namespace StreamBridge.Desktop.Overlays;

internal sealed record OverlaySettings(int Port = 8765, string Platforms = "both", int FontSize = 24,
    bool ShowPlatform = true, bool ShowBadges = true, bool Transparent = true, int Duration = 25, int MaxMessages = 12,
    string[]? Roles = null, bool HideCommands = false, bool HideBots = false, string[]? IgnoredUsers = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsValid => Port is >= 1024 and <= 65535 && Platforms is "both" or "twitch" or "kick" &&
        FontSize is >= 12 and <= 72 && Duration is >= 0 and <= 600 && MaxMessages is >= 1 and <= 100 &&
        (Roles is null || Roles.Length <= 7 && Roles.All(ChatFilters.Roles.Contains)) &&
        (IgnoredUsers is null || IgnoredUsers.Length <= 100 && IgnoredUsers.All(ChatFilters.ValidIgnoredUser));
}

internal sealed record OverlayPart(string? Type, string? Value, string? Url, string? Alt, string? Fallback);
internal sealed record OverlayBadge(string? Name, string? Version, string? Url);
internal sealed record OverlayReply(string? Id, string? Name, string? Text);
internal sealed record OverlayMessage(string? Id, string Platform, string Channel, string? UserId, string Name,
    string? Color, string Text, DateTimeOffset Timestamp, OverlayPart[] Parts, OverlayBadge[] Badges, OverlayReply? Reply,
    string? Login = null, string[]? Roles = null, bool IsCommand = false, bool IsBot = false)
{
    public void Validate()
    {
        if (Platform is not ("twitch" or "kick") || !Fits(Channel, 64, true) || !Fits(Name, 100, true) ||
            !Fits(Id, 128) || !Fits(UserId, 128) || !Fits(Login, 100) || !Fits(Text, 2400, true) || Timestamp == default ||
            (Roles is not null && (Roles.Length > 6 || Roles.Any(role => role is null || role == "other" || !ChatFilters.Roles.Contains(role)))) ||
            (Color is not null && !Regex.IsMatch(Color, "^#[a-fA-F0-9]{6}$")) ||
            Parts is null || Parts.Length > 64 || Badges is null || Badges.Length > 24 ||
            Parts.Any(part => part is null || !ValidPart(part)) ||
            Badges.Any(badge => badge is null || !Fits(badge.Name, 64, true) || !Fits(badge.Version, 32) ||
                (badge.Url is not null && !AllowedImage(badge.Url, Platform))) ||
            (Reply is not null && (!Fits(Reply.Id, 128) || !Fits(Reply.Name, 100) || !Fits(Reply.Text, 600))))
            throw OverlayJson.Invalid("Mensagem de chat inválida.");
    }

    private bool ValidPart(OverlayPart part) => part.Type switch
    {
        "text" => Fits(part.Value, 2400, true) && part.Url is null,
        "emote" => AllowedImage(part.Url, Platform) && Fits(part.Alt, 100) && Fits(part.Fallback, 160),
        _ => false
    };

    private static bool Fits(string? value, int maximum, bool required = false) =>
        value is null ? !required : value.Length <= maximum && (!required || value.Length > 0);

    private static bool AllowedImage(string? value, string platform)
    {
        if (value is null || value.Length > 512 || !Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo.Length != 0) return false;
        return platform == "twitch"
            ? uri.IdnHost is "static-cdn.jtvnw.net" or "cdn.betterttv.net"
            : uri.IdnHost is "files.kick.com" or "cdn.kick.com" or "images.kick.com" or "static.kick.com" or "ext.cdn.kick.com";
    }
}

internal static class ChatFilters
{
    public static readonly HashSet<string> Roles = ["broadcaster", "moderator", "vip", "subscriber", "founder", "og", "other"];

    public static bool ValidIgnoredUser(string? value) => value is not null &&
        Regex.IsMatch(value, @"^(twitch|kick):[a-zA-Z0-9_-]{1,100}$", RegexOptions.CultureInvariant);

    public static bool Allows(OverlaySettings settings, OverlayMessage message)
    {
        if ((settings.Platforms != "both" && settings.Platforms != message.Platform) ||
            (settings.HideCommands && message.IsCommand) || (settings.HideBots && message.IsBot)) return false;
        if (settings.IgnoredUsers?.Any(user => user.Equals(message.Platform + ":" + message.UserId, StringComparison.OrdinalIgnoreCase) ||
            user.Equals(message.Platform + ":" + (message.Login ?? message.Name), StringComparison.OrdinalIgnoreCase)) == true) return false;
        return settings.Roles is null || (message.Roles is { Length: > 0 } roles
            ? roles.Any(settings.Roles.Contains) : settings.Roles.Contains("other"));
    }

    public static object PublicSettings(OverlaySettings settings) => new
    {
        settings.Platforms, settings.FontSize, settings.ShowPlatform, settings.ShowBadges,
        settings.Transparent, settings.Duration, settings.MaxMessages
    };
}

internal static class OverlayJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    public static BridgeException Invalid(string message) => new("INVALID_PARAMS", message);
}
