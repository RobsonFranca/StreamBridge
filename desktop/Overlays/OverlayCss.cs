using System.Globalization;
using System.Text;

namespace StreamBridge.Desktop.Overlays;

// Scan CSS Syntax tokens that can carry resource URLs without interpreting declarations or selectors.
internal static class OverlayCss
{
    private static readonly HashSet<string> Images =
        ["image/png", "image/jpeg", "image/gif", "image/webp", "image/avif", "image/svg+xml"];
    private static readonly HashSet<string> Fonts =
        ["font/woff", "font/woff2", "font/ttf", "font/otf", "application/font-woff", "application/vnd.ms-opentype"];

    internal static void Validate(string css, string file, Action<string, string, int>? reference = null,
        string? original = null, int offset = 0, bool allowResources = true)
    {
        var lexer = new Lexer(css);
        var functions = new Stack<string>();
        var import = false;
        while (lexer.Next() is { } token)
        {
            var (kind, value, index) = token;
            var target = original ?? css;
            var position = index + offset;
            if (kind == '@')
            {
                import = value.Equals("import", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (kind == '(')
            {
                if (value is "url" or "src")
                {
                    var url = lexer.ReadUrl();
                    Resource(url, file, target, position, reference, stylesheet: import, allowResources: allowResources);
                    import = false;
                    continue;
                }
                functions.Push(value);
            }
            else if (kind == ')')
            {
                if (functions.Count != 0) functions.Pop();
            }
            else if (kind == '"' && (import || (functions.TryPeek(out var parent) &&
                parent is "image-set" or "-webkit-image-set" or "image")))
                Resource(value, file, target, position, reference, stylesheet: import, allowResources: allowResources);
            import = false;
        }
    }

    internal static void Resource(string url, string file, string source, int index,
        Action<string, string, int>? reference, bool imageOnly = false, bool stylesheet = false, bool allowResources = true)
    {
        url = url.Trim();
        if (url.StartsWith('#') && !stylesheet) return;
        if (!allowResources) throw OverlayMarkup.Error(file, source, index, "SVG incorporado aceita apenas referências internas.");
        if (url.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && !stylesheet)
        {
            var comma = url.IndexOf(',');
            if (comma < 0) throw OverlayMarkup.Error(file, source, index, "Data URI sem conteúdo.");
            var pieces = url[5..comma].Split(';');
            var mime = pieces[0].ToLowerInvariant();
            if (!Images.Contains(mime) && (imageOnly || !Fonts.Contains(mime)))
                throw OverlayMarkup.Error(file, source, index, $"Data URI de tipo não aceito: {mime}.");
            var base64 = pieces[^1].Equals("base64", StringComparison.OrdinalIgnoreCase);
            if (base64 || mime == "image/svg+xml")
            {
                try
                {
                    var payload = Uri.UnescapeDataString(url[(comma + 1)..]);
                    var bytes = base64 ? Convert.FromBase64String(payload) : Encoding.UTF8.GetBytes(payload);
                    if (bytes.Length > OverlayAssetFiles.MaxFileSize) throw new FormatException();
                    if (mime == "image/svg+xml") OverlayAssetFiles.Validate("inline.svg", bytes, allowResources: false);
                }
                catch (Exception error) when (error is FormatException or DecoderFallbackException or Bridge.BridgeException)
                { throw OverlayMarkup.Error(file, source, index, "Conteúdo Base64 ou SVG inválido ou não permitido."); }
            }
            return;
        }

        var filePart = url.Split('#', 2)[0];
        if (filePart.Length == 0 || filePart.StartsWith('/') || filePart.Any(c => char.IsControl(c) ||
            c is '%' or '\\' or ':' or '?' or '"' or '\'' or '<' or '>'))
            throw OverlayMarkup.Error(file, source, index, "Use um recurso local da pasta assets ou uma Data URI permitida.");
        var directory = file.StartsWith("assets/", StringComparison.Ordinal)
            ? file.Split('/')[..^1].ToList() : new List<string>();
        foreach (var segment in filePart.Split('/'))
        {
            if (segment == ".") continue;
            if (segment == ".." && directory.Count > 1) directory.RemoveAt(directory.Count - 1);
            else if (segment is ".." or "") throw OverlayMarkup.Error(file, source, index, "O caminho sai da pasta de assets.");
            else directory.Add(segment);
        }
        var path = string.Join('/', directory);
        var type = path.StartsWith("assets/", StringComparison.Ordinal) && OverlayAssetFiles.IsValidName(path[7..])
            ? OverlayAssetFiles.ContentType(path) : null;
        if (type is null || (stylesheet && type != "text/css") ||
            (imageOnly && !type.StartsWith("image/", StringComparison.Ordinal)))
            throw OverlayMarkup.Error(file, source, index, "O recurso deve apontar para um arquivo permitido em assets/.");
        reference?.Invoke(path[7..], file, index);
    }

    private sealed class Lexer(string source)
    {
        private int i;
        private char Current => i < source.Length ? source[i] : '\0';
        private bool Comment => Current == '/' && i + 1 < source.Length && source[i + 1] == '*';

        private void Skip()
        {
            while (i < source.Length)
            {
                if (char.IsWhiteSpace(Current)) { i++; continue; }
                if (!Comment) break;
                var end = source.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? source.Length : end + 2;
            }
        }

        internal (char Kind, string Value, int Index)? Next()
        {
            Skip();
            if (i == source.Length) return null;
            var start = i;
            var c = Current;
            if (c is '"' or '\'') return ('"', ReadString(), start);
            if (c == '@')
            {
                i++;
                return ('@', Identifier(), start);
            }
            if (Name(c))
            {
                var name = Identifier().ToLowerInvariant();
                if (Current == '(') { i++; return ('(', name, start); }
                return ('i', name, start);
            }
            i++;
            return (c, "", start);
        }

        internal string ReadUrl()
        {
            Skip();
            string value;
            if (Current is '"' or '\'') value = ReadString();
            else
            {
                var content = new StringBuilder();
                while (i < source.Length && Current != ')' && !char.IsWhiteSpace(Current))
                {
                    if (Current is '"' or '\'' or '(' || char.IsControl(Current) || Comment) return "";
                    if (Current == '\\') Escape(content);
                    else content.Append(source[i++]);
                }
                value = content.ToString();
            }
            Skip();
            if (Current != ')') return "";
            i++;
            return value;
        }

        private string ReadString()
        {
            var end = source[i++];
            var text = new StringBuilder();
            while (i < source.Length && Current != end)
            {
                if (Current is '\n' or '\r' or '\f') return "";
                if (Current == '\\') Escape(text);
                else text.Append(source[i++]);
            }
            if (i == source.Length) return "";
            i++;
            return text.ToString();
        }

        private static bool Name(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '\\' || c >= 128;

        private string Identifier()
        {
            var name = new StringBuilder();
            while (i < source.Length && Name(Current))
            {
                if (Current == '\\') Escape(name);
                else name.Append(source[i++]);
            }
            return name.ToString();
        }

        private void Escape(StringBuilder text)
        {
            i++;
            if (i == source.Length) return;
            var start = i;
            while (i < source.Length && i - start < 6 && Uri.IsHexDigit(Current)) i++;
            if (i > start)
            {
                var value = int.Parse(source.AsSpan(start, i - start), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                if (Current is ' ' or '\t' or '\n' or '\r' or '\f') ConsumeSpace();
                text.Append(value != 0 && Rune.IsValid(value) ? char.ConvertFromUtf32(value) : "\uFFFD");
            }
            else if (Current is '\n' or '\r' or '\f') ConsumeSpace();
            else text.Append(source[i++]);
        }

        private void ConsumeSpace()
        {
            if (source[i++] == '\r' && Current == '\n') i++;
        }
    }
}
