using System.Text.RegularExpressions;
using AngleSharp.Dom;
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
    private static readonly HashSet<string> Variables = [
        "username", "userId", "userColor", "message", "messageText", "messageId", "platform", "platformIcon", "badges",
        "timestamp", "isBroadcaster", "isModerator", "isSubscriber", "isVip", "isFounder", "isOg", "roles", "reply"
    ];
    private static readonly HashSet<string> Fragments = ["message", "platformIcon", "badges", "reply"];
    private static readonly HashSet<string> AttributeVariables = ["platform", "userColor", "roles"];

    internal const int MaxTemplateLength = 512 * 1024;

    public static void Validate(ChatTemplate template, ChatOverrides overrides, bool music = false,
        IReadOnlyDictionary<string, byte[]>? assets = null, List<string>? warnings = null)
    {
        if (!overrides.Apply(new()).IsValid || template.Layout is null || template.Message is null ||
            template.Css is null || template.Layout.Length + template.Message.Length + template.Css.Length > MaxTemplateLength)
            throw OverlayJson.Invalid("Configuração inválida ou template acima de 512 mil caracteres.");
        if (music && (template.Message.Length != 0 || overrides.Music?.IsValid == false))
            throw OverlayJson.Invalid("Template ou configurações de música inválidos.");
        void Reference(string name, string file, int index)
        {
            if (assets is null || assets.ContainsKey(name) || warnings is not { Count: < 20 }) return;
            var code = file switch
            {
                "layout.html" => template.Layout,
                "message.html" => template.Message,
                "style.css" => template.Css,
                _ => OverlayAssetFiles.Utf8.GetString(assets[file[7..]])
            };
            var message = $"{OverlayMarkup.Location(file, code, index)} — Recurso ausente: assets/{name}.";
            if (!warnings.Contains(message)) warnings.Add(message);
        }
        ValidateSection("LAYOUT", () => ValidateHtml(template.Layout, "layout.html", !music, music, Reference));
        if (!music) ValidateSection("MESSAGE", () => ValidateHtml(template.Message, "message.html", false, false, Reference));
        ValidateSection("CSS", () => OverlayCss.Validate(template.Css, "style.css", Reference));
        if (assets is not null && warnings is not null)
            foreach (var (name, data) in assets) OverlayAssetFiles.Validate(name, data, reference: Reference);
    }

    private static void ValidateSection(string code, Action validate)
    {
        try { validate(); }
        catch (BridgeException error)
        {
            throw new BridgeException("INVALID_TEMPLATE_" + code, error.Message);
        }
    }

    private static void ValidateHtml(string source, string file, bool layout, bool music,
        Action<string, string, int> reference)
    {
        var roots = OverlayMarkup.Parse(source);
        var containers = 0;
        var conditions = new Stack<INode>();
        void Tokens(string value, INode owner, string? attribute = null)
        {
            var position = (owner as IElement)?.SourceReference?.Position.Index ?? 0;
            try
            {
                if (layout && value.Contains("{{"))
                    throw OverlayJson.Invalid("Variáveis são permitidas no template de mensagem.");
                ValidateTokens(value, attribute is null ? conditions : new Stack<INode>(), owner, attribute, music);
            }
            catch (BridgeException error) { throw OverlayMarkup.Error(file, source, position, error.Message); }
        }
        OverlayMarkup.Walk(roots, element =>
        {
            OverlayMarkup.CheckElement(element, file, source, reference, music);
            if (element.Id == "messages")
            {
                if (element.NamespaceUri != OverlayMarkup.Html || OverlayMarkup.VoidTags.Contains(element.LocalName) ||
                    element.LocalName == "style")
                    throw OverlayMarkup.Error(file, source, element.SourceReference?.Position.Index ?? 0,
                        "O container #messages precisa aceitar elementos filhos do HTML.");
                containers++;
            }
            foreach (var attribute in element.Attributes)
                Tokens(attribute.Value, element, attribute.Name);
        }, text => Tokens(text.Data, text.Parent ?? text));
        if (conditions.Count > 0)
            throw OverlayMarkup.Error(file, source, source.Length, "Há uma condição de template sem fechamento.");
        if (layout ? containers != 1 : containers != 0)
            throw OverlayMarkup.Error(file, source, 0, "Apenas o layout de chat deve conter exatamente um #messages.");
        if (!layout && !roots.OfType<IElement>().Any())
            throw OverlayMarkup.Error(file, source, 0, "O template precisa conter um elemento HTML.");
    }

    private static void ValidateTokens(string source, Stack<INode> stack, INode owner, string? attribute = null, bool music = false)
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
                    null or "title" or "alt" => false,
                    _ => !(attribute.StartsWith("data-") || attribute.StartsWith("aria-"))
                }
                : attribute == "style" ? token != "userColor" : attribute is not null && !AttributeVariables.Contains(token) &&
                    !((attribute.StartsWith("data-") || attribute.StartsWith("aria-")) && !Fragments.Contains(token))))
                throw OverlayJson.Invalid($"Variável ou condição inválida: {token}");
            return "";
        });
        if (remainder.Contains("{{") || remainder.Contains("}}") || (attribute is not null && stack.Count > 0))
            throw OverlayJson.Invalid("Sintaxe de template inválida. Use {{variavel}} e {{#if variavel}}…{{/if}}.");
    }

    [GeneratedRegex(@"\{\{([^{}]+)\}\}")] private static partial Regex Token();
}
