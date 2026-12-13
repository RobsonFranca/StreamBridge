using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StreamBridge.Desktop.Updates;

internal sealed record WebRelease(string Version, string MinimumDesktopVersion, int ProtocolVersion,
    string PackageUrl, string Sha256, long SizeBytes, string Notes);

internal static class WebUpdatePackage
{
    internal const string ReleaseRoot = "https://github.com/RobsonFranca/StreamBridge/releases/download/";
    internal const int MaxArchive = 16 * 1024 * 1024;
    internal const int MaxExpanded = 32 * 1024 * 1024;
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Regex SemVer = new(
        @"\A(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\z");
    private static readonly Regex AssetPath = new(
        @"\A(?:web|shared)/(?:[A-Za-z0-9_-]+/)*[A-Za-z0-9_.-]+\.(?:css|html|js|json)\z");

    internal static bool IsBeta(string version) => version.Length <= 128 &&
        SemVer.Match(version).Groups[4].Value.Split('.')[0] == "beta" &&
        !version.Contains('+') && Compare(version, version) == 0;

    internal static int Compare(string left, string right)
    {
        static string[] Parts(string value)
        {
            var match = value.Length <= 128 ? SemVer.Match(value) : Match.Empty;
            if (!match.Success) throw new InvalidDataException("Versão SemVer inválida.");
            var pre = match.Groups[4].Success ? match.Groups[4].Value.Split('.') : [];
            if (pre.Any(p => Numeric(p) && p.Length > 1 && p[0] == '0'))
                throw new InvalidDataException("Identificador SemVer inválido.");
            return [match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value, .. pre];
        }

        static bool Numeric(string value) => value.All(char.IsAsciiDigit);
        static int Number(string a, string b) =>
            a.Length != b.Length ? a.Length.CompareTo(b.Length) : string.CompareOrdinal(a, b);

        var x = Parts(left);
        var y = Parts(right);
        for (var i = 0; i < 3; i++)
        {
            var order = Number(x[i], y[i]);
            if (order != 0) return order;
        }
        if (x.Length == 3 || y.Length == 3) return (x.Length == 3).CompareTo(y.Length == 3);
        for (var i = 3; i < Math.Min(x.Length, y.Length); i++)
        {
            var a = x[i];
            var b = y[i];
            var order = Numeric(a) && Numeric(b) ? Number(a, b) :
                Numeric(a) != Numeric(b) ? Numeric(b).CompareTo(Numeric(a)) : string.CompareOrdinal(a, b);
            if (order != 0) return order;
        }
        return x.Length.CompareTo(y.Length);
    }

    internal static void VerifySignature(byte[] bytes, byte[] signature, string publicKey)
    {
        using var rsa = RSA.Create();
        rsa.ImportFromPem(publicKey);
        Require(rsa.KeySize >= 2048 && rsa.VerifyData(bytes, signature, HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1), "Assinatura do manifesto inválida.");
    }

    internal static WebRelease ReadManifest(byte[] bytes, byte[] signature, string publicKey, string? tag = null)
    {
        VerifySignature(bytes, signature, publicKey);
        using var document = JsonDocument.Parse(bytes);
        var fields = document.RootElement;
        Require(fields.EnumerateObject().Select(field => field.Name).Distinct().Count() == 12 &&
            fields.EnumerateObject().Count() == 12 &&
            fields.GetProperty("schemaVersion").GetInt32() == 1 &&
            fields.GetProperty("product").GetString() == "StreamBridge" &&
            fields.GetProperty("component").GetString() == "web" &&
            fields.GetProperty("channel").GetString() == "beta" &&
            fields.GetProperty("publishedAt").TryGetDateTimeOffset(out var date) && date.Offset == TimeSpan.Zero,
            "Formato do manifesto inválido.");
        var release = fields.Deserialize<WebRelease>(Json) ?? throw new InvalidDataException("Manifesto vazio.");
        var expectedTag = $"web-{release.Version}";
        Require(release.Version is not null && IsBeta(release.Version) &&
            (tag is null || expectedTag == tag) &&
            release.PackageUrl == $"{ReleaseRoot}{expectedTag}/{expectedTag}.zip" &&
            release.ProtocolVersion > 0 && release.SizeBytes is > 0 and <= MaxArchive &&
            release.Sha256 is not null && Regex.IsMatch(release.Sha256, @"\A[0-9a-f]{64}\z") &&
            release.Notes is not null && release.Notes.Length <= 8192 && !string.IsNullOrWhiteSpace(release.Notes) &&
            release.MinimumDesktopVersion is not null, "Campos do manifesto inválidos.");
        Compare(release.MinimumDesktopVersion!, release.MinimumDesktopVersion!);
        return release;
    }

    internal static bool Compatible(WebRelease release, string desktopVersion, int protocol) =>
        release.ProtocolVersion == protocol && Compare(desktopVersion, release.MinimumDesktopVersion) >= 0;

    internal static string ReadVersion(byte[] bytes, WebRelease? release = null)
    {
        using var document = JsonDocument.Parse(bytes.AsMemory(bytes.AsSpan().StartsWith(new byte[] { 239, 187, 191 }) ? 3 : 0));
        var fields = document.RootElement;
        var version = fields.GetProperty("version").GetString() ?? "";
        var minimum = fields.GetProperty("minimumDesktopVersion").GetString() ?? "";
        var protocol = fields.GetProperty("protocolVersion").GetInt32();
        Compare(version, minimum);
        Require(protocol > 0 && (release is null || (version, minimum, protocol) ==
            (release.Version, release.MinimumDesktopVersion, release.ProtocolVersion)), "Metadados do ZIP divergentes.");
        return version;
    }

    // The staging directory is new and private to this attempt. Verification of an existing slot
    // compares every served file with the authenticated archive and rejects additional content.
    internal static void ValidateZip(byte[] bytes, WebRelease release, string destination, bool extract)
    {
        Require(bytes.LongLength == release.SizeBytes &&
            Convert.ToHexStringLower(SHA256.HashData(bytes)) == release.Sha256, "Integridade do ZIP inválida.");
        using var archive = new ZipArchive(new MemoryStream(bytes, writable: false), ZipArchiveMode.Read);
        Require(archive.Entries.Count is > 0 and <= 256, "Quantidade de arquivos inválida.");
        var entries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long expanded = 0;
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName;
            Require(name.Length <= 220 && AssetPath.IsMatch(name) && entries.Add(name) &&
                !name.Split('/').Any(segment => segment.StartsWith('.') || segment.EndsWith('.') ||
                    Regex.IsMatch(segment.Split('.')[0], @"\A(?:CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])\z", RegexOptions.IgnoreCase)) &&
                (entry.ExternalAttributes >> 16 & 0xf000) == 0x8000 &&
                (entry.ExternalAttributes & 0x0400) == 0, "Caminho ou tipo de arquivo inválido no ZIP.");
            expanded += entry.Length;
            Require(expanded <= MaxExpanded, "Limite de extração excedido.");
            var path = Path.GetFullPath(Path.Combine(destination, name));
            Require(path.StartsWith(Path.GetFullPath(destination) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase), "Arquivo fora do diretório de atualização.");
            using var input = entry.Open();
            using var payload = new MemoryStream();
            var buffer = new byte[8192];
            int count;
            while ((count = input.Read(buffer)) > 0)
            {
                Require(payload.Length + count <= entry.Length, "Tamanho extraído inválido.");
                payload.Write(buffer, 0, count);
            }
            Require(payload.Length == entry.Length, "Arquivo incompleto no ZIP.");
            var content = payload.ToArray();
            if (name == "web/version.json") ReadVersion(content, release);
            if (extract)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var output = new FileStream(path, FileMode.CreateNew);
                output.Write(content);
            }
            else
            {
                for (var current = path; current != destination; current = Path.GetDirectoryName(current)!)
                    Require((File.GetAttributes(current) & FileAttributes.ReparsePoint) == 0, "Caminho local inválido.");
                Require(new FileInfo(path).Length == content.Length && File.ReadAllBytes(path).AsSpan().SequenceEqual(content),
                    "Arquivo instalado divergente.");
            }
        }
        Require(archive.GetEntry("web/index.html") is not null && archive.GetEntry("web/version.json") is not null &&
            new[] { "events", "twitch", "kick" }.All(script => archive.GetEntry($"shared/{script}.js") is not null),
            "Arquivos essenciais ausentes no ZIP.");
        if (!extract) CheckTree(destination, destination, entries);
    }

    private static void CheckTree(string root, string folder, HashSet<string> entries)
    {
        foreach (var path in Directory.EnumerateFileSystemEntries(folder))
        {
            var attributes = File.GetAttributes(path);
            Require((attributes & FileAttributes.ReparsePoint) == 0, "Caminho local inválido.");
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            if ((attributes & FileAttributes.Directory) != 0)
            {
                Require(entries.Any(entry => entry.StartsWith(relative + "/", StringComparison.OrdinalIgnoreCase)),
                    "Pasta instalada inesperada.");
                CheckTree(root, path, entries);
            }
            else Require(entries.Contains(relative), "Arquivo instalado inesperado.");
        }
    }

    internal static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }
}
