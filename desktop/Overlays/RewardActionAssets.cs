using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StreamBridge.Desktop.Overlays;

internal sealed partial class RewardActions
{
    private const int AssetLimit = 32 * 1024 * 1024;
    private const int TotalLimit = 64 * 1024 * 1024;
    private const int CountLimit = 24;
    private static readonly Dictionary<string, string> MediaTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".mp4"] = "video/mp4", [".webm"] = "video/webm", [".mp3"] = "audio/mpeg",
        [".wav"] = "audio/wav", [".ogg"] = "audio/ogg", [".m4a"] = "audio/mp4"
    };

    private static string? Mime(string name) =>
        Regex.IsMatch(name, @"\A[a-z0-9_-]{1,64}\.[a-z0-9]{3,5}\z") &&
        Regex.IsMatch(Path.GetFileNameWithoutExtension(name), @"\A(?:con|prn|aux|nul|com[0-9]|lpt[0-9])\z") == false
            ? MediaTypes.GetValueOrDefault(Path.GetExtension(name)) ??
                (OverlayAssetFiles.IsValidName(name) ? OverlayAssetFiles.ContentType(name) : null)
            : null;

    private static bool LinkPath(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    internal string[] Assets(Guid id)
    {
        lock (gate)
        {
            Get(id);
            var folder = AssetsPath(id);
            if (!Directory.Exists(folder)) return [];
            if (LinkPath(root) || LinkPath(folder)) throw OverlayJson.Invalid("Pasta de mídia inválida.");
            return Directory.EnumerateFiles(folder).Where(file => !LinkPath(file))
                .Select(Path.GetFileName).OfType<string>().Where(name => Mime(name) is not null).Order().ToArray();
        }
    }

    private void CheckMedia(Guid id, RewardEffect effect)
    {
        var names = Assets(id);
        CheckMedia(effect, names);
    }

    private static void CheckMedia(RewardEffect effect, ICollection<string> names)
    {
        var visual = effect.Visual;
        var audio = effect.Audio;
        if (visual is not null && (!names.Contains(visual) || Mime(visual) is not { } type ||
            type is not ("image/png" or "image/jpeg" or "image/webp" or "image/gif" or "video/mp4" or "video/webm")) ||
            audio is not null && (!names.Contains(audio) || Mime(audio)?.StartsWith("audio/", StringComparison.Ordinal) != true))
            throw OverlayJson.Invalid("Arquivo visual ou áudio ausente ou incompatível.");
    }

    internal string AddAsset(Guid id, string file, string? slot = null)
    {
        lock (gate)
        {
            var selected = Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
            var stem = Regex.Replace(selected, "[^a-z0-9_-]+", "-").Trim('-');
            stem = stem.Length == 0 ? "asset" : stem[..Math.Min(48, stem.Length)];
            var extension = Path.GetExtension(file).ToLowerInvariant();
            var name = stem + extension;
            if (slot == "visual" && extension is not (".png" or ".jpg" or ".jpeg" or ".webp" or ".gif" or ".mp4" or ".webm") ||
                slot == "audio" && Mime(name)?.StartsWith("audio/", StringComparison.Ordinal) != true)
                throw OverlayJson.Invalid("O arquivo não é compatível com esta opção de mídia.");
            var names = Assets(id);
            for (var suffix = 2; names.Contains(name); suffix++) name = $"{stem}-{suffix}{extension}";
            var folder = AssetsPath(id);
            if (names.Length >= CountLimit || names.Sum(item => new FileInfo(Path.Combine(folder, item)).Length) +
                new FileInfo(file).Length > TotalLimit)
                throw OverlayJson.Invalid("Limite de arquivos ou tamanho total da ação atingido.");
            using var input = File.OpenRead(file);
            StoreAsset(folder, name, input, input.Length);
            return name;
        }
    }

    internal void RemoveAsset(Guid id, string name)
    {
        lock (gate)
        {
            var item = Get(id);
            if (!Assets(id).Contains(name)) return;
            if (item.Effect.Audio == name || item.Effect.Visual == name ||
                active.Concat(pending).Concat(previews.Values.Select(preview => preview.Run))
                    .Any(run => run.ActionId == id && (run.Effect.Audio == name || run.Effect.Visual == name)))
                throw OverlayJson.Invalid("Remova a referência à mídia e aguarde o fim dos testes antes de excluí-la.");
            File.Delete(Path.Combine(AssetsPath(id), name));
        }
    }

    private void DeleteAssets(Guid id)
    {
        var path = AssetsPath(id);
        if (!Directory.Exists(path) || LinkPath(root) || LinkPath(path)) return;
        try { Directory.Delete(path, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static void StoreAsset(string folder, string name, Stream source, long size)
    {
        var mime = Mime(name);
        if (mime is null || size is < 1 or > AssetLimit)
            throw OverlayJson.Invalid("Asset inválido ou acima de 32 MB.");
        var isMedia = mime.StartsWith("video/") || mime.StartsWith("audio/");
        if (!isMedia && size > OverlayAssetFiles.MaxFileSize) throw OverlayJson.Invalid("Imagem, fonte ou CSS acima de 2 MB.");
        var bytes = new byte[(int)size];
        source.ReadExactly(bytes);
        if (source.ReadByte() != -1) throw OverlayJson.Invalid("Tamanho do arquivo divergente.");
        if (isMedia) ValidateMedia(mime, bytes);
        else OverlayAssetFiles.Validate(name, bytes);
        Directory.CreateDirectory(folder);
        var temporary = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew)) output.Write(bytes);
            File.Move(temporary, Path.Combine(folder, name));
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static void ValidateMedia(string mime, ReadOnlySpan<byte> bytes)
    {
        var valid = mime switch
        {
            "video/mp4" or "audio/mp4" => bytes.Length >= 12 && bytes[4..].StartsWith("ftyp"u8),
            "video/webm" => bytes.StartsWith(new byte[] { 0x1a, 0x45, 0xdf, 0xa3 }),
            "audio/wav" => bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WAVE"u8),
            "audio/ogg" => bytes.StartsWith("OggS"u8),
            "audio/mpeg" => bytes.StartsWith("ID3"u8) || bytes.Length >= 2 && bytes[0] == 255 && (bytes[1] & 224) == 224,
            _ => false
        };
        if (!valid) throw OverlayJson.Invalid("O conteúdo da mídia não corresponde ao formato informado.");
    }

    internal (string File, string Mime)? AssetForRun(Guid runId, string name)
    {
        if (Mime(name) is not { } mime) return null;
        lock (gate)
        {
            var run = GetRun(runId);
            if (run is null) return null;
            var folder = AssetsPath(run.ActionId);
            var file = Path.Combine(folder, name);
            if (!File.Exists(file) || LinkPath(root) || LinkPath(folder) || LinkPath(file)) return null;
            return (file, mime);
        }
    }

    internal RewardAction Duplicate(Guid id)
    {
        lock (gate)
        {
            var source = Get(id);
            var copy = source with { Id = Guid.NewGuid(), Name = Limit(source.Name, 72) + " (cópia)", Links = [] };
            try
            {
                foreach (var name in Assets(id))
                {
                    using var file = File.OpenRead(Path.Combine(AssetsPath(id), name));
                    StoreAsset(AssetsPath(copy.Id), name, file, file.Length);
                }
                return Insert(copy);
            }
            catch { DeleteAssets(copy.Id); throw; }
        }
    }

    internal void Export(Guid id, string path)
    {
        lock (gate)
        {
            var action = Get(id) with { Links = [] };
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
                {
                    using (var config = zip.CreateEntry("action.json").Open())
                        JsonSerializer.Serialize(config, action, OverlayJson.Options);
                    foreach (var name in Assets(id))
                        zip.CreateEntryFromFile(Path.Combine(AssetsPath(id), name), "assets/" + name);
                }
                File.Move(temp, path, overwrite: true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }

    internal RewardAction Import(string path)
    {
        lock (gate)
        {
            if (new FileInfo(path).Length > TotalLimit + 1024 * 1024) throw OverlayJson.Invalid("ZIP acima do limite.");
            using var zip = ZipFile.OpenRead(path);
            if (zip.Entries.Count > CountLimit + 2) throw OverlayJson.Invalid("ZIP com arquivos demais.");
            var entries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var assets = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
            ZipArchiveEntry? config = null;
            long size = 0;
            foreach (var entry in zip.Entries)
            {
                var name = entry.FullName;
                var kind = (entry.ExternalAttributes >> 16) & 0xf000;
                var directory = name == "assets/" && entry.Length == 0;
                if (!entries.Add(name) || (entry.ExternalAttributes & 0x400) != 0 ||
                    kind != 0 && kind != (directory ? 0x4000 : 0x8000))
                    throw OverlayJson.Invalid("ZIP contém link ou entrada duplicada.");
                if (directory) continue;
                if (name == "action.json" && entry.Length is > 0 and <= 256 * 1024) { config = entry; continue; }
                size += entry.Length;
                if (!name.StartsWith("assets/", StringComparison.Ordinal) || Mime(name[7..]) is null ||
                    entry.Length is < 1 or > AssetLimit || size > TotalLimit)
                    throw OverlayJson.Invalid("Arquivo, caminho ou tamanho inválido no ZIP.");
                assets.Add(name[7..], entry);
            }
            if (config is null) throw OverlayJson.Invalid("O ZIP precisa conter action.json.");
            using var content = config.Open();
            var payload = new byte[(int)config.Length];
            content.ReadExactly(payload);
            if (content.ReadByte() != -1) throw OverlayJson.Invalid("Configuração acima do limite.");
            var action = JsonSerializer.Deserialize<RewardAction>(payload, OverlayJson.Options)
                ?? throw OverlayJson.Invalid("Configuração inválida no ZIP.");
            action = action with { Id = Guid.NewGuid(), Links = [] };
            Validate(action);
            CheckMedia(action.Effect, assets.Keys);
            try
            {
                foreach (var (name, entry) in assets)
                {
                    using var input = entry.Open();
                    StoreAsset(AssetsPath(action.Id), name, input, entry.Length);
                }
                return Insert(action);
            }
            catch { DeleteAssets(action.Id); throw; }
        }
    }
}
