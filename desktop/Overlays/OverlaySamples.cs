namespace StreamBridge.Desktop.Overlays;

internal static class OverlaySamples
{
    public static OverlayMessage[] Messages() =>
    [
        Sample("twitch", "Luna", "Moderando por aqui! Kappa", ["moderator"], "#bf94ff",
            [new("text", "Moderando por aqui! ", null, null, null),
             new("emote", null, "https://static-cdn.jtvnw.net/emoticons/v2/25/default/dark/2.0", "Kappa", "Kappa")]),
        Sample("kick", "Kai", "Cheguei! Olá, chat & boas-vindas 💚", ["subscriber", "og"], "#53fc18"),
        Sample("twitch", "Sol", "<Olá>! Estes caracteres aparecem como texto: & \" '", ["vip"], "#ffc94d"),
        Sample("kick", "Nina", "Uma mensagem longa para conferir como o overlay quebra linhas e se adapta a uma fonte de navegador estreita.", [], "#85d5ff"),
        Sample("twitch", "Streamer", "Bem-vindos à live!", ["broadcaster"], "#bf94ff"),
        Sample("kick", "Bot de teste", "Comando de teste.", [], "#95a3b3") with { IsBot = true, IsCommand = true }
    ];

    private static OverlayMessage Sample(string platform, string name, string text, string[] roles, string color,
        OverlayPart[]? parts = null) => new(Guid.NewGuid().ToString("N"), platform, "teste", null, name, color, text,
        DateTimeOffset.UtcNow, parts ?? [new("text", text, null, null, null)], roles.Select(role =>
            new OverlayBadge(role, null, null)).ToArray(), null, name.ToLowerInvariant(), roles);
}
