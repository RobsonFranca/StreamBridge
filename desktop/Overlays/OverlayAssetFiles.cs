using System.Text.RegularExpressions;

namespace StreamBridge.Desktop.Overlays;

internal static class OverlayAssetFiles
{
    public const int MaxFiles = 24;
    public const int MaxFileSize = 2 * 1024 * 1024;
    public const int MaxTotalSize = 12 * 1024 * 1024;
    private static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase) {
        [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".webp"] = "image/webp",
        [".gif"] = "image/gif", [".woff"] = "font/woff", [".woff2"] = "font/woff2",
        [".ttf"] = "font/ttf", [".otf"] = "font/otf"
    };

    public static bool IsValidName(string name) => Regex.IsMatch(name, @"^[a-z0-9_-]{1,64}\.[a-z0-9]{3,5}$") &&
        ContentType(name) is not null && !Regex.IsMatch(Path.GetFileNameWithoutExtension(name), @"^(con|prn|aux|nul|com[0-9]|lpt[0-9])$");

    public static string? ContentType(string name) => Types.GetValueOrDefault(Path.GetExtension(name));

    public static void Validate(string name, byte[] data)
    {
        ReadOnlySpan<byte> bytes = data;
        var type = IsValidName(name) ? ContentType(name) : null;
        var valid = type switch {
            "image/png" => bytes.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }),
            "image/jpeg" => bytes.StartsWith(new byte[] { 255, 216, 255 }),
            "image/gif" => bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8),
            "image/webp" => bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8),
            "font/woff" => bytes.StartsWith("wOFF"u8),
            "font/woff2" => bytes.StartsWith("wOF2"u8),
            "font/ttf" => bytes.StartsWith(new byte[] { 0, 1, 0, 0 }),
            "font/otf" => bytes.StartsWith("OTTO"u8),
            _ => false
        };
        if (!valid || data.Length > MaxFileSize) throw OverlayJson.Invalid("Asset inválido ou acima de 2 MB.");
    }

    public static void ValidateAll(Dictionary<string, byte[]> assets)
    {
        if (assets.Count > MaxFiles || assets.Values.Sum(data => (long)data.Length) > MaxTotalSize)
            throw OverlayJson.Invalid("O overlay aceita até 24 assets e 12 MB no total.");
        foreach (var (name, data) in assets) Validate(name, data);
    }
}
