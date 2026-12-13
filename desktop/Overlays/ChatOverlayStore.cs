using System.IO.Compression;
using System.Text;
using System.Text.Json;
using StreamBridge.Desktop.Bridge;

namespace StreamBridge.Desktop.Overlays;

internal sealed class ChatOverlayStore
{
    private readonly string root;
    private readonly string category;
    private bool IsMusic => category == "music";
    private readonly object gate = new();
    private readonly Dictionary<Guid, OverlayMetadata> projects = [];
    private readonly Dictionary<Guid, OverlayProject> drafts = [];

    public ChatOverlayStore(string profile, string category = "chat")
    {
        this.category = category;
        root = Path.Combine(profile, "overlays", category);
        if (!Directory.Exists(root)) return;
        foreach (var directory in Directory.EnumerateDirectories(root))
        {
            if (!Guid.TryParseExact(Path.GetFileName(directory), "N", out var id)) continue;
            try
            {
                var metadata = ReadMetadata(Current(id));
                ValidateMetadata(metadata, id);
                ChatTemplates.Validate(ReadTemplate(Current(id)), metadata.Overrides, IsMusic);
                projects.Add(id, metadata);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or BridgeException) { }
        }
    }

    public OverlayMetadata[] List()
    {
        lock (gate) return projects.Values.OrderBy(item => item.CreatedAt).ToArray();
    }

    public OverlayMetadata? Find(Guid id)
    {
        lock (gate) return projects.GetValueOrDefault(id);
    }

    public OverlayMetadata Create(string name, OverlayProject source)
    {
        lock (gate)
        {
            if (projects.Count >= 64) throw OverlayJson.Invalid("Limite de 64 overlays por categoria.");
            var time = DateTimeOffset.UtcNow;
            var item = source with { Metadata = new(Guid.NewGuid(), ValidateName(name), category, 1, time, time, source.Metadata.Overrides) };
            Commit(item);
            return item.Metadata;
        }
    }

    public OverlayProject Default(int fontSize)
    {
        var template = IsMusic ? MusicTemplates.Default :
            ChatTemplates.Default with { Css = ChatTemplates.Default.Css.Replace("24px", $"{fontSize}px") };
        return new(new(Guid.Empty, "Padrão do sistema", category, 1, default, default, new()), template, []);
    }

    public OverlayProject Get(Guid id)
    {
        lock (gate)
        {
            var metadata = Require(id);
            var path = Current(id);
            var assets = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            var directory = Path.Combine(path, "assets");
            if (Directory.Exists(directory))
            {
                RequireLocal(directory);
                foreach (var file in Directory.EnumerateFiles(directory).Take(OverlayAssetFiles.MaxFiles + 1))
                {
                    var name = Path.GetFileName(file);
                    if (!OverlayAssetFiles.IsValidName(name)) throw OverlayJson.Invalid("Asset inválido.");
                    assets.Add(name, ReadFile(file, OverlayAssetFiles.MaxFileSize));
                }
            }
            return new(metadata, ReadTemplate(path), assets);
        }
    }

    public byte[]? Asset(Guid id, string name, bool draft)
    {
        if (!OverlayAssetFiles.IsValidName(name)) return null;
        lock (gate)
        {
            if (draft) return drafts.GetValueOrDefault(id)?.Assets.GetValueOrDefault(name);
            if (!projects.ContainsKey(id)) return null;
            var directory = Path.Combine(Current(id), "assets");
            if (!Directory.Exists(directory)) return null;
            RequireLocal(directory);
            var file = Path.Combine(directory, name);
            return File.Exists(file) ? ReadFile(file, OverlayAssetFiles.MaxFileSize) : null;
        }
    }

    public ChatTemplate? Template(Guid id)
    {
        lock (gate) return projects.ContainsKey(id) ? ReadTemplate(Current(id)) : null;
    }

    public OverlayMetadata Rename(Guid id, string name)
    {
        lock (gate)
        {
            var item = Get(id);
            var metadata = item.Metadata with { Name = ValidateName(name), UpdatedAt = DateTimeOffset.UtcNow };
            Commit(item with { Metadata = metadata });
            return metadata;
        }
    }

    public void Delete(Guid id)
    {
        lock (gate)
        {
            Require(id);
            var directory = ProjectPath(id);
            var retired = Path.Combine(root, ".deleted-" + Guid.NewGuid().ToString("N"));
            Directory.Move(directory, retired);
            projects.Remove(id);
            foreach (var key in drafts.Where(pair => pair.Value.Metadata.Id == id).Select(pair => pair.Key).ToArray()) drafts.Remove(key);
            TryDeleteDirectory(retired);
        }
    }

    public (Guid Token, OverlayProject Project) OpenDraft(Guid id, OverlayProject? systemPreview = null)
    {
        lock (gate)
        {
            if (drafts.Count >= 4) drafts.Remove(drafts.Keys.First());
            var token = Guid.NewGuid();
            var item = id == Guid.Empty && systemPreview is not null ? systemPreview : Get(id);
            drafts.Add(token, item);
            return (token, item);
        }
    }

    public OverlayProject? Draft(Guid token)
    {
        lock (gate) return drafts.GetValueOrDefault(token);
    }

    public void CloseDraft(Guid token)
    {
        lock (gate) drafts.Remove(token);
    }

    public OverlayProject UpdateDraft(Guid token, ChatTemplate template, ChatOverrides overrides, bool save)
    {
        if (template is null || overrides is null) throw OverlayJson.Invalid("Informe o template e as configurações.");
        ChatTemplates.Validate(template, overrides, IsMusic);
        lock (gate)
        {
            var item = RequireDraft(token);
            var current = Require(item.Metadata.Id);
            var metadata = current with { Overrides = overrides };
            var updated = item with { Template = template, Metadata = metadata };
            if (save)
            {
                if (current.UpdatedAt != item.Metadata.UpdatedAt)
                    throw new BridgeException("OVERLAY_CHANGED", "O overlay mudou. Feche e reabra o editor.");
                updated = updated with { Metadata = metadata with { UpdatedAt = DateTimeOffset.UtcNow } };
                Commit(updated);
            }
            else updated = updated with { Metadata = item.Metadata with { Overrides = overrides } };
            drafts[token] = updated;
            return updated;
        }
    }

    public string[] ChangeAsset(Guid token, string name, byte[]? data)
    {
        if (!OverlayAssetFiles.IsValidName(name)) throw OverlayJson.Invalid("Nome de arquivo inválido.");
        lock (gate)
        {
            var draft = RequireDraft(token);
            var assets = new Dictionary<string, byte[]>(draft.Assets, StringComparer.Ordinal);
            if (data is null) assets.Remove(name);
            else if (!assets.TryAdd(name, data)) throw OverlayJson.Invalid("Já existe um asset com esse nome.");
            OverlayAssetFiles.ValidateAll(assets);
            drafts[token] = draft with { Assets = assets };
            return assets.Keys.Order().ToArray();
        }
    }

    public void Export(Guid id, string file)
    {
        var item = Get(id);
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                var portable = item.Metadata with { Overrides = item.Metadata.Overrides with { IgnoredUsers = null } };
                WriteEntry(zip, "config.json", JsonSerializer.SerializeToUtf8Bytes(portable, OverlayJson.Options));
                WriteEntry(zip, "layout.html", Encoding.UTF8.GetBytes(item.Template.Layout));
                if (!IsMusic) WriteEntry(zip, "message.html", Encoding.UTF8.GetBytes(item.Template.Message));
                WriteEntry(zip, "style.css", Encoding.UTF8.GetBytes(item.Template.Css));
                foreach (var (name, bytes) in item.Assets) WriteEntry(zip, "assets/" + name, bytes);
            }
            File.Move(temp, file, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public OverlayMetadata Import(string file, string? name)
    {
        if (new FileInfo(file).Length > OverlayAssetFiles.MaxTotalSize + 128 * 1024)
            throw OverlayJson.Invalid("O ZIP excede o tamanho permitido.");
        using var zip = ZipFile.OpenRead(file);
        if (zip.Entries.Count > OverlayAssetFiles.MaxFiles + 5) throw OverlayJson.Invalid("O ZIP contém arquivos demais.");
        var entries = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var assets = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            var path = entry.FullName;
            if (path == "assets/" && entry.Length == 0) continue;
            var asset = path.StartsWith("assets/", StringComparison.Ordinal);
            if (asset ? !OverlayAssetFiles.IsValidName(path[7..]) : path is not ("config.json" or "layout.html" or "message.html" or "style.css"))
                throw OverlayJson.Invalid("O ZIP contém caminhos ou arquivos não permitidos.");
            var limit = asset ? OverlayAssetFiles.MaxFileSize : 96 * 1024;
            total += entry.Length;
            if (entry.Length > limit || total > OverlayAssetFiles.MaxTotalSize + 128 * 1024)
                throw OverlayJson.Invalid("O conteúdo descompactado excede o limite permitido.");
            using var stream = entry.Open();
            var bytes = new byte[(int)entry.Length];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1 || !(asset ? assets.TryAdd(path[7..], bytes) : entries.TryAdd(path, bytes)))
                throw OverlayJson.Invalid("O ZIP contém entradas inválidas ou duplicadas.");
        }
        if (!entries.ContainsKey("config.json") || !entries.ContainsKey("layout.html") || !entries.ContainsKey("style.css") ||
            IsMusic == entries.ContainsKey("message.html")) throw OverlayJson.Invalid("O ZIP não corresponde à estrutura da categoria.");
        var metadata = JsonSerializer.Deserialize<OverlayMetadata>(entries["config.json"], OverlayJson.Options)
            ?? throw OverlayJson.Invalid("Metadados inválidos.");
        ValidateMetadata(metadata, metadata.Id);
        var utf8 = new UTF8Encoding(false, true);
        string Text(string key) => utf8.GetString(entries[key]).TrimStart('\uFEFF');
        var template = new ChatTemplate(Text("layout.html"), IsMusic ? "" : Text("message.html"), Text("style.css"));
        var portable = metadata with { Overrides = metadata.Overrides with { IgnoredUsers = null } };
        return Create(string.IsNullOrWhiteSpace(name) ? metadata.Name : name, new(portable, template, assets));
    }

    private void Commit(OverlayProject item)
    {
        ChatTemplates.Validate(item.Template, item.Metadata.Overrides, IsMusic);
        OverlayAssetFiles.ValidateAll(item.Assets);
        var directory = ProjectPath(item.Metadata.Id);
        var generation = Guid.NewGuid().ToString("N");
        var version = Path.Combine(directory, generation);
        var assets = Path.Combine(version, "assets");
        var pointer = Path.Combine(directory, "current");
        var temporary = Path.Combine(directory, generation + ".tmp");
        var committed = false;
        try
        {
            Directory.CreateDirectory(assets);
            File.WriteAllText(Path.Combine(version, "config.json"), JsonSerializer.Serialize(item.Metadata, OverlayJson.Options));
            File.WriteAllText(Path.Combine(version, "layout.html"), item.Template.Layout);
            if (!IsMusic) File.WriteAllText(Path.Combine(version, "message.html"), item.Template.Message);
            File.WriteAllText(Path.Combine(version, "style.css"), item.Template.Css);
            foreach (var (name, data) in item.Assets) File.WriteAllBytes(Path.Combine(assets, name), data);
            File.WriteAllText(temporary, generation);
            File.Move(temporary, pointer, overwrite: true);
            committed = true;
            projects[item.Metadata.Id] = item.Metadata;
        }
        finally
        {
            if (!committed) TryDeleteDirectory(version);
            if (File.Exists(temporary)) File.Delete(temporary);
        }
        try
        {
            foreach (var previous in Directory.EnumerateDirectories(directory))
                if (previous != version && Guid.TryParseExact(Path.GetFileName(previous), "N", out _)) TryDeleteDirectory(previous);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private string ProjectPath(Guid id) => Path.Combine(root, id.ToString("N"));
    private string Current(Guid id)
    {
        var directory = ProjectPath(id);
        RequireLocal(root);
        RequireLocal(directory);
        RequireLocal(Path.Combine(directory, "current"));
        var version = File.ReadAllText(Path.Combine(directory, "current"));
        if (!Guid.TryParseExact(version, "N", out _)) throw OverlayJson.Invalid("Versão local inválida.");
        var path = Path.Combine(directory, version);
        RequireLocal(path);
        return path;
    }

    private OverlayMetadata Require(Guid id) => projects.GetValueOrDefault(id)
        ?? throw new BridgeException("OVERLAY_NOT_FOUND", "Overlay não encontrado ou protegido.");
    private OverlayProject RequireDraft(Guid id) => drafts.GetValueOrDefault(id)
        ?? throw new BridgeException("DRAFT_NOT_FOUND", "Editor expirado. Abra o overlay novamente.");
    private static OverlayMetadata ReadMetadata(string path) =>
        JsonSerializer.Deserialize<OverlayMetadata>(ReadFile(Path.Combine(path, "config.json"), 96 * 1024), OverlayJson.Options)
        ?? throw OverlayJson.Invalid("Metadados inválidos.");
    private ChatTemplate ReadTemplate(string path)
    {
        string Text(string filename) => Encoding.UTF8.GetString(ReadFile(Path.Combine(path, filename), 96 * 1024));
        return new(Text("layout.html"), IsMusic ? "" : Text("message.html"), Text("style.css"));
    }
    private static byte[] ReadFile(string path, int limit)
    {
        RequireLocal(path);
        using var file = File.OpenRead(path);
        if (file.Length > limit) throw OverlayJson.Invalid("Arquivo acima do tamanho permitido.");
        var bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }
    private static void RequireLocal(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw OverlayJson.Invalid("Links de arquivo e de pasta não são aceitos nos templates.");
    }
    private void ValidateMetadata(OverlayMetadata item, Guid id)
    {
        ValidateName(item.Name);
        if (id == Guid.Empty || item.Id != id || item.Type != category || item.TemplateVersion != 1 ||
            item.Overrides is null || !item.Overrides.Apply(new()).IsValid) throw OverlayJson.Invalid("Formato de overlay inválido.");
    }
    private static string ValidateName(string? name) => name?.Trim() is { Length: > 0 and <= 80 } valid && !valid.Any(char.IsControl)
        ? valid : throw OverlayJson.Invalid("Informe um nome de até 80 caracteres.");
    private static void WriteEntry(ZipArchive zip, string name, byte[] data)
    {
        using var stream = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
        stream.Write(data);
    }
    private static void TryDeleteDirectory(string path)
    {
        try { Directory.Delete(path, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
