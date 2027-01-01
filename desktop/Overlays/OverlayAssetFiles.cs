using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using AngleSharp.Dom;

namespace StreamBridge.Desktop.Overlays;

internal static class OverlayAssetFiles
{
    public const int MaxFiles = 64;
    public const int MaxFileSize = 2 * 1024 * 1024;
    public const int MaxTotalSize = 12 * 1024 * 1024;
    internal static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    private static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase) {
        [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".webp"] = "image/webp",
        [".gif"] = "image/gif", [".avif"] = "image/avif", [".svg"] = "image/svg+xml",
        [".woff"] = "font/woff", [".woff2"] = "font/woff2", [".ttf"] = "font/ttf", [".otf"] = "font/otf",
        [".css"] = "text/css"
    };

    internal static bool IsValidDirectory(string name) => name.Length <= 180 &&
        name.Split('/').All(part => Regex.IsMatch(part, @"\A[a-zA-Z0-9_-]{1,64}\z") && !Reserved(part));

    public static bool IsValidName(string name)
    {
        var segments = name.Split('/');
        var leaf = segments[^1];
        return name.Length <= 180 && segments.Length <= 8 &&
            (segments.Length == 1 || IsValidDirectory(string.Join('/', segments[..^1]))) &&
            Regex.IsMatch(leaf, @"\A[a-zA-Z0-9_-]{1,64}\.[a-zA-Z0-9]{3,5}\z") &&
            ContentType(leaf) is not null && !Reserved(Path.GetFileNameWithoutExtension(leaf));
    }

    private static bool Reserved(string value) =>
        Regex.IsMatch(value, @"\A(?:con|prn|aux|nul|com[0-9]|lpt[0-9])\z", RegexOptions.IgnoreCase);

    public static string? ContentType(string name) => Types.GetValueOrDefault(Path.GetExtension(name));

    public static void Validate(string name, byte[] data, bool allowResources = true,
        Action<string, string, int>? reference = null)
    {
        if (data.Length > MaxFileSize) throw OverlayJson.Invalid($"assets/{name} — Arquivo acima de 2 MB.");
        ReadOnlySpan<byte> bytes = data;
        var type = IsValidName(name) ? ContentType(name) : null;
        var file = "assets/" + name;
        string Text()
        {
            try { return Utf8.GetString(data).TrimStart('\uFEFF'); }
            catch (DecoderFallbackException) { throw OverlayMarkup.Error(file, "", 0, "O arquivo deve ser UTF-8."); }
        }

        if (type == "text/css")
        {
            OverlayCss.Validate(Text(), file, reference);
            return;
        }
        if (type == "image/svg+xml")
        {
            var source = Text();
            try
            {
                using var reader = XmlReader.Create(new StringReader(source), new XmlReaderSettings
                    { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
                while (reader.Read())
                    if (reader.NodeType == XmlNodeType.ProcessingInstruction)
                        throw OverlayMarkup.Error(file, source, 0, "Instruções de processamento não são permitidas em SVG.");
            }
            catch (XmlException error)
            { throw OverlayJson.Invalid($"{file}:{error.LineNumber}:{error.LinePosition} — SVG inválido."); }
            var nodes = OverlayMarkup.Parse(source);
            if (nodes.OfType<IElement>().ToArray() is not [var svg] ||
                svg.NamespaceUri != OverlayMarkup.Svg || svg.LocalName != "svg")
                throw OverlayMarkup.Error(file, source, 0, "O arquivo precisa conter um elemento SVG raiz.");
            OverlayMarkup.Walk(nodes, element =>
                OverlayMarkup.CheckElement(element, file, source, reference, allowResources: allowResources));
            return;
        }
        var valid = type switch {
            "image/png" => bytes.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }),
            "image/jpeg" => bytes.StartsWith(new byte[] { 255, 216, 255 }),
            "image/gif" => bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8),
            "image/webp" => bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8),
            "image/avif" => bytes.Length >= 16 && bytes[4..].StartsWith("ftyp"u8) &&
                (bytes[8..].StartsWith("avif"u8) || bytes[8..].StartsWith("avis"u8)),
            "font/woff" => bytes.StartsWith("wOFF"u8),
            "font/woff2" => bytes.StartsWith("wOF2"u8),
            "font/ttf" => bytes.StartsWith(new byte[] { 0, 1, 0, 0 }),
            "font/otf" => bytes.StartsWith("OTTO"u8),
            _ => false
        };
        if (!valid) throw OverlayMarkup.Error(file, "", 0, "Formato de recurso inválido.");
    }

    public static void ValidateAll(Dictionary<string, byte[]> assets)
    {
        if (assets.Count > MaxFiles || assets.Values.Sum(data => (long)data.Length) > MaxTotalSize)
            throw OverlayJson.Invalid($"O overlay aceita até {MaxFiles} arquivos e 12 MB no total.");
        foreach (var (name, data) in assets) Validate(name, data);
    }
}
