using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using StreamBridge.Desktop.Bridge;

namespace StreamBridge.Desktop.Overlays;

internal sealed record ChatOverrides(string? Platforms = null, int? Duration = null, int? MaxMessages = null,
    bool? ShowPlatform = null, bool? ShowBadges = null, bool? Transparent = null,
    string[]? Roles = null, bool? HideCommands = null, bool? HideBots = null, string[]? IgnoredUsers = null,
    MusicVisibility? Music = null)
{
    public OverlaySettings Apply(OverlaySettings global) => global with {
        Platforms = Platforms ?? global.Platforms, Duration = Duration ?? global.Duration,
        MaxMessages = MaxMessages ?? global.MaxMessages, ShowPlatform = ShowPlatform ?? global.ShowPlatform,
        ShowBadges = ShowBadges ?? global.ShowBadges, Transparent = Transparent ?? global.Transparent,
        Roles = Roles ?? global.Roles, HideCommands = HideCommands ?? global.HideCommands,
        HideBots = HideBots ?? global.HideBots, IgnoredUsers = IgnoredUsers ?? global.IgnoredUsers
    };
}

internal sealed record ChatTemplate(string Layout, string Message, string Css);
internal sealed record OverlayMetadata(Guid Id, string Name, string Type, int TemplateVersion,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, ChatOverrides Overrides);
internal sealed record OverlayProject(OverlayMetadata Metadata, ChatTemplate Template, Dictionary<string, byte[]> Assets);

internal static partial class ChatTemplates
{
    public static readonly ChatTemplate Default = new(
        """<div class="chat-container"><div id="messages"></div></div>""",
        """<div class="message {{platform}}">{{reply}}{{platformIcon}}{{badges}}<strong class="author {{platform}}">{{username}}</strong>: {{message}}</div>""",
        """
        .chat-container { position: fixed; inset: 0; padding: 8px; display: flex; align-items: end; }
        #messages { width: 100%; display: grid; gap: 5px; }
        .message { font: 24px/1.3 "Segoe UI", sans-serif; color: white; overflow-wrap: anywhere; text-shadow: 0 1px 3px black; }
        .author.twitch { color: #bd94ff; }
        .author.kick { color: #53fc18; }
        """);
    private static readonly HashSet<string> Elements = [
        "div", "section", "article", "header", "footer", "main", "aside", "span", "p", "strong", "b", "em", "i",
        "small", "h1", "h2", "h3", "ul", "ol", "li", "br", "hr", "img", "time", "figure", "figcaption", "mark"
    ];
    private static readonly HashSet<string> Variables = [
        "username", "userId", "userColor", "message", "messageText", "messageId", "platform", "platformIcon", "badges",
        "timestamp", "isBroadcaster", "isModerator", "isSubscriber", "isVip", "isFounder", "isOg", "roles", "reply"
    ];
    private static readonly HashSet<string> Fragments = ["message", "platformIcon", "badges", "reply"];
    private static readonly HashSet<string> AttributeVariables = ["platform", "userColor", "roles"];

    public static void Validate(ChatTemplate template, ChatOverrides overrides, bool music = false)
    {
        if (!overrides.Apply(new()).IsValid || template.Layout is null || template.Message is null ||
            template.Css is null || template.Layout.Length + template.Message.Length + template.Css.Length > 24000)
            throw OverlayJson.Invalid("Configuração inválida ou template acima de 24 mil caracteres.");
        if (music && (template.Message.Length != 0 || overrides.Music?.IsValid == false))
            throw OverlayJson.Invalid("Template ou configurações de música inválidos.");
        ValidateSection("LAYOUT", "Layout HTML", () => ValidateHtml(template.Layout, layout: !music, music));
        if (!music) ValidateSection("MESSAGE", "Mensagem HTML", () => ValidateHtml(template.Message, layout: false));
        ValidateSection("CSS", "CSS", () => ValidateCss(template.Css));
    }

    private static void ValidateSection(string code, string label, Action validate)
    {
        try { validate(); }
        catch (BridgeException error)
        {
            throw new BridgeException("INVALID_TEMPLATE_" + code, $"{label}: {error.Message}");
        }
    }

    private static void ValidateCss(string source)
    {
        var css = Regex.Replace(source, @"/\*[\s\S]*?\*/", "");
        if (css.Contains('\\') || UnsafeCss().IsMatch(css))
            throw OverlayJson.Invalid("Use somente CSS local, sem @import, escapes ou recursos externos.");
        var remaining = CssUrl().Replace(css, match =>
        {
            var url = match.Groups[1].Value.Trim().Trim('\'', '"');
            if (!url.StartsWith("./assets/", StringComparison.Ordinal) || !OverlayAssetFiles.IsValidName(url[9..]))
                throw OverlayJson.Invalid("URLs no CSS devem apontar para ./assets/nome.ext.");
            return "";
        });
        if (Regex.IsMatch(remaining, @"\burl\s*\(", RegexOptions.IgnoreCase))
            throw OverlayJson.Invalid("URL inválida no CSS.");
    }

    private static void ValidateHtml(string source, bool layout, bool music = false)
    {
        XElement root;
        try
        {
            using var reader = XmlReader.Create(new StringReader("<root>" + source + "</root>"),
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            root = XElement.Load(reader, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException error)
        {
            throw OverlayJson.Invalid($"HTML inválido na linha {error.LineNumber}. Feche todas as tags; use <img /> e <br />.");
        }

        if (root.DescendantNodes().Any(node => node is not (XElement or XText or XComment) || node is XCData))
            throw OverlayJson.Invalid("O template contém um elemento não permitido.");
        var containers = 0;
        var conditions = new Stack<XElement>();
        foreach (var node in root.DescendantNodes())
        {
            if (node is XElement element)
            {
                if (element.Name.Namespace != XNamespace.None || !Elements.Contains(element.Name.LocalName))
                    throw OverlayJson.Invalid($"A tag <{element.Name.LocalName}> não é permitida.");
                foreach (var attribute in element.Attributes())
                {
                    var name = attribute.Name.LocalName;
                    if (attribute.Name.Namespace != XNamespace.None || attribute.IsNamespaceDeclaration ||
                        name is not ("id" or "class" or "title" or "aria-label" or "alt" or "src" or "style"))
                        throw OverlayJson.Invalid($"O atributo {name} não é permitido.");
                    if (name == "id" && attribute.Value == "messages")
                    {
                        if (element.Name.LocalName is "img" or "br" or "hr")
                            throw OverlayJson.Invalid("O container #messages precisa aceitar elementos filhos.");
                        containers++;
                    }
                    if (name == "src" && !(music && element.Name.LocalName == "img" &&
                        attribute.Value is "{{artworkUrl}}" or "{{nextArtworkUrl}}") && (element.Name.LocalName != "img" ||
                        !attribute.Value.StartsWith("./assets/", StringComparison.Ordinal) ||
                        !OverlayAssetFiles.IsValidName(attribute.Value[9..]) ||
                        OverlayAssetFiles.ContentType(attribute.Value[9..])?.StartsWith("image/") != true))
                        throw OverlayJson.Invalid("Imagens do template devem apontar para ./assets/nome.ext.");
                    if (layout && attribute.Value.Contains("{{"))
                        throw OverlayJson.Invalid("Variáveis são permitidas no template de mensagem.");
                    ValidateTokens(attribute.Value, new Stack<XElement>(), element, attribute: name, music);
                    if (name == "style") ValidateCss(Token().Replace(attribute.Value, ""));
                }
            }
            else if (node is XText text)
            {
                if (layout && text.Value.Contains("{{"))
                    throw OverlayJson.Invalid("Variáveis são permitidas no template de mensagem.");
                ValidateTokens(text.Value, conditions, text.Parent!, music: music);
            }
        }
        if (conditions.Count > 0 || (layout ? containers != 1 : containers != 0))
            throw OverlayJson.Invalid("O layout precisa de exatamente um #messages, e todas as condições precisam ser fechadas.");
        if (!layout && !root.Elements().Any()) throw OverlayJson.Invalid("A mensagem precisa de um elemento HTML.");
    }

    private static void ValidateTokens(string source, Stack<XElement> stack, XElement owner, string? attribute = null, bool music = false)
    {
        var variables = music ? MusicTemplates.Variables : Variables;
        var remainder = Token().Replace(source, match =>
        {
            var token = match.Groups[1].Value.Trim();
            if (attribute != "style" && token.StartsWith("#if ", StringComparison.Ordinal) &&
                variables.Contains(token[4..]) && !Fragments.Contains(token[4..]))
                stack.Push(owner);
            else if (token == "/if" && stack.Count > 0 && stack.Peek() == owner) stack.Pop();
            else if (!variables.Contains(token) || (music
                ? attribute switch {
                    "style" => token != "progress", "src" => token is not ("artworkUrl" or "nextArtworkUrl"),
                    "class" => token is not ("provider" or "requestedPlatform" or "nextRequestedPlatform"),
                    null or "title" or "alt" or "aria-label" => false, _ => true
                }
                : attribute == "style" ? token != "userColor" : attribute is not null && !AttributeVariables.Contains(token)))
                throw OverlayJson.Invalid($"Variável ou condição inválida: {token}");
            return "";
        });
        if (remainder.Contains("{{") || remainder.Contains("}}") || (attribute is not null && stack.Count > 0))
            throw OverlayJson.Invalid("Sintaxe de template inválida. Use {{variavel}} e {{#if variavel}}…{{/if}}.");
    }

    [GeneratedRegex(@"\{\{([^{}]+)\}\}")] private static partial Regex Token();
    [GeneratedRegex(@"\burl\s*\(([^)]*)\)", RegexOptions.IgnoreCase)] private static partial Regex CssUrl();
    [GeneratedRegex(@"@\s*import|image-set\s*\(|(?:https?|data|javascript|file|blob)\s*:|/\*", RegexOptions.IgnoreCase)]
    private static partial Regex UnsafeCss();
}
