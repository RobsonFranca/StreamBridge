using System.Text;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace StreamBridge.Desktop.Overlays;

internal static class OverlayMarkup
{
    internal const string Html = "http://www.w3.org/1999/xhtml";
    internal const string Svg = "http://www.w3.org/2000/svg";
    private static readonly HashSet<string> HtmlTags = Words(
        "div section article header footer main aside nav span p strong b em i small big h1 h2 h3 h4 h5 h6 " +
        "ul ol li dl dt dd br hr img time figure figcaption mark blockquote q cite abbr address " +
        "code pre samp kbd var sub sup s u ins del bdi bdo wbr ruby rt rp table caption colgroup col " +
        "thead tbody tfoot tr th td details summary meter progress style");
    private static readonly HashSet<string> SvgTags = Words(
        "svg g defs symbol use title desc path rect circle ellipse line polyline polygon text tspan textpath " +
        "clippath mask pattern marker lineargradient radialgradient stop filter image style " +
        "feblend fecolormatrix fecomponenttransfer fecomposite feconvolvematrix fediffuselighting " +
        "fedisplacementmap fedistantlight fedropshadow feflood fefunca fefuncb fefuncg fefuncr fegaussianblur " +
        "femerge femergenode femorphology feoffset fepointlight fespecularlighting fespotlight fetile feturbulence");
    private static readonly HashSet<string> BlockedAttributes = Words(
        "action background cite codebase data formaction href longdesc manifest ping poster profile srcdoc srcset target usemap xlink:href");
    internal static readonly HashSet<string> VoidTags = Words("br hr img wbr col");

    private static HashSet<string> Words(string list) => list.Split(' ').ToHashSet(StringComparer.Ordinal);

    internal static INodeList Parse(string source)
    {
        var parser = new HtmlParser(new HtmlParserOptions { IsKeepingSourceReferences = true });
        var document = parser.ParseDocument("");
        return parser.ParseFragment(source, document.CreateElement("template"));
    }

    internal static void Walk(IEnumerable<INode> nodes, Action<IElement> elementAction, Action<IText>? textAction = null)
    {
        foreach (var node in nodes)
        {
            if (node is IElement element)
            {
                elementAction(element);
                if (!element.LocalName.Equals("style", StringComparison.OrdinalIgnoreCase))
                    Walk(element.ChildNodes, elementAction, textAction);
            }
            else if (node is IText text) textAction?.Invoke(text);
        }
    }

    internal static void CheckElement(IElement element, string file, string source, Action<string, string, int>? reference,
        bool music = false, bool allowResources = true)
    {
        var tag = element.LocalName.ToLowerInvariant();
        var svg = element.NamespaceUri == Svg;
        var position = element.SourceReference?.Position.Index ?? 0;
        void Fail(string reason) => throw Error(file, source, position, reason);
        if (!(svg ? SvgTags.Contains(tag) : element.NamespaceUri == Html && HtmlTags.Contains(tag)))
            Fail($"Elemento <{element.LocalName}> não permitido no overlay.");
        if (tag == "style") OverlayCss.Validate(element.TextContent, file, reference, source,
            Math.Max(0, source.IndexOf('>', Math.Min(position, Math.Max(0, source.Length - 1))) + 1), allowResources);
        foreach (var attribute in element.Attributes)
        {
            var name = attribute.Name.ToLowerInvariant();
            var value = attribute.Value;
            if (name.StartsWith("on") || name is "is" or "autofocus" ||
                (name.Contains(':') && name is not ("xlink:href" or "xmlns:xlink" or "xml:space")))
                Fail($"Atributo {attribute.Name} não permitido.");
            if (name == "style") OverlayCss.Validate(value, file, reference, source, position, allowResources);
            else if (name == "src" && !svg && tag == "img")
            {
                if (!(music && value is "{{artworkUrl}}" or "{{nextArtworkUrl}}"))
                    OverlayCss.Resource(value, file, source, position, reference, imageOnly: true, allowResources: allowResources);
            }
            else if (svg && name is "href" or "xlink:href" && tag is "image" or "use" or "textpath" or
                     "lineargradient" or "radialgradient" or "pattern")
            {
                if (tag != "image" && !value.StartsWith('#')) Fail("A referência SVG deve apontar para um ID no próprio documento.");
                OverlayCss.Resource(value, file, source, position, reference, imageOnly: true, allowResources: allowResources);
            }
            else if (BlockedAttributes.Contains(name) || name == "src")
                Fail($"O atributo {attribute.Name} pode carregar conteúdo não autorizado.");
            else if (svg && name is "fill" or "stroke" or "filter" or "mask" or "clip-path" or
                     "marker" or "marker-start" or "marker-mid" or "marker-end" or "cursor")
                OverlayCss.Validate(value, file, reference, source, position, allowResources);
        }
    }

    internal static string Location(string file, string source, int index)
    {
        index = Math.Clamp(index, 0, source.Length);
        var line = 1;
        var column = 1;
        for (var i = 0; i < index; i++)
        {
            if (source[i] == '\n') { line++; column = 1; }
            else if (source[i] != '\r') column++;
        }
        return $"{file}:{line}:{column}";
    }

    internal static Exception Error(string file, string source, int index, string reason) =>
        OverlayJson.Invalid($"{Location(file, source, index)} — {reason}");
}
