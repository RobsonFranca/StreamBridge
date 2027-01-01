using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using StreamBridge.Desktop.Bridge;

namespace StreamBridge.Desktop.Overlays;

internal static class OverlayBridgeMethods
{
    public static void Register(BridgeMethodRegistry methods, OverlayServer server)
    {
        methods.Register("overlay.server.state", (parameters, _) => NoParameters(parameters, server.State));
        methods.Register("overlay.chat.getSettings", (parameters, _) => NoParameters(parameters, server.Settings));
        methods.Register("overlay.chat.setSettings", async (parameters, cancellation) =>
        {
            var settings = Read<OverlaySettings>(parameters) with { FontSize = server.Settings().FontSize };
            if (!settings.IsValid) throw OverlayJson.Invalid("Verifique a porta e as opções do overlay.");
            try { await server.ApplyAsync(settings, persist: true, cancellation); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw new BridgeException("SAVE_FAILED", "Não foi possível salvar as configurações do overlay.");
            }
            return server.State();
        });
        methods.Register("overlay.chat.publish", (parameters, _) =>
        {
            if (!parameters.TryGetProperty("messages", out var array) || array.ValueKind != JsonValueKind.Array ||
                array.GetArrayLength() is < 1 or > 8 || parameters.EnumerateObject().Count() != 1)
                throw OverlayJson.Invalid("Envie até oito mensagens por lote.");
            var messages = Read<OverlayMessage[]>(array);
            foreach (var message in messages)
            {
                if (message is null) throw OverlayJson.Invalid("Mensagem de chat inválida.");
                message.Validate();
            }
            return ValueTask.FromResult<object?>(new { accepted = server.Publish(messages) });
        });
        methods.Register("overlay.chat.test", (parameters, _) => NoParameters(parameters, () =>
        {
            var platforms = new[] { "twitch", "kick" };
            var messages = platforms.Select(platform =>
            {
                var name = platform == "twitch" ? "Twitch" : "Kick";
                var text = $"Mensagem de teste do chat {name} ✨";
                return new OverlayMessage(Guid.NewGuid().ToString("N"), platform, "teste", null, "StreamBridge",
                    platform == "twitch" ? "#bd94ff" : "#53fc18", text, DateTimeOffset.UtcNow,
                    [new("text", text, null, null, null)], [new("Teste", null, null)], null);
            });
            if (server.Publish(messages, Guid.Empty) == 0) throw new BridgeException("SERVER_OFFLINE", "O servidor está parado.");
            return new { sent = true };
        }));
        methods.Register("overlay.chat.preview", (parameters, _) => NoParameters(parameters, () =>
        {
            var url = server.ChatUrl();
            if (url is null) throw new BridgeException("SERVER_OFFLINE", "O servidor está parado.");
            using var process = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            return new { opened = true };
        }));
        RegisterProjects(methods, server, "chat", server.Projects);
        RegisterProjects(methods, server, "music", server.MusicProjects);
        methods.Register("overlay.music.getSettings", (p, _) => NoParameters(p, server.MusicSettings));
        methods.Register("overlay.music.setSettings", (p, _) => Run(() => server.SaveMusicSettings(Read<MusicVisibility>(p))));
    }

    private static void RegisterProjects(BridgeMethodRegistry methods, OverlayServer server, string category, ChatOverlayStore store)
    {
        var prefix = "overlay." + category + ".";
        methods.Register(prefix + "list", (p, _) => NoParameters(p, store.List));
        methods.Register(prefix + "create", (p, _) => Run(() =>
            store.Create(Read<Named>(p).Name, store.Default(server.Settings().FontSize))));
        methods.Register(prefix + "duplicate", (p, _) => Run(() =>
        {
            var input = Read<Duplicate>(p);
            return store.Create(input.Name, input.Id == Guid.Empty ? store.Default(server.Settings().FontSize) : store.Get(input.Id));
        }));
        methods.Register(prefix + "rename", (p, _) => Run(() =>
        {
            var input = Read<Duplicate>(p);
            return store.Rename(input.Id, input.Name);
        }));
        methods.Register(prefix + "delete", (p, _) => Run(() =>
        {
            var id = Read<Identified>(p).Id;
            store.Delete(id);
            server.NotifyProject(category, id);
            return true;
        }));
        methods.Register(prefix + "open", (p, _) => Run(() =>
        {
            var id = Read<Identified>(p).Id;
            if (id != Guid.Empty && store.Find(id) is null) throw OverlayJson.Invalid("Overlay inexistente.");
            var url = server.ProjectUrl(category, id == Guid.Empty ? null : id)
                ?? throw new BridgeException("SERVER_OFFLINE", "O servidor está parado.");
            using var process = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            return true;
        }));
        methods.Register(prefix + "editor.open", (p, _) => Run(() =>
        {
            var id = Read<Identified>(p).Id;
            var (token, item) = store.OpenDraft(id, category == "music" ? store.Default(server.Settings().FontSize) : null);
            return new { token, item.Metadata, item.Template, assets = item.Assets.Keys.Order().ToArray(),
                previewOnly = id == Guid.Empty,
                previewUrl = server.ProjectUrl(category, token, preview: true),
                defaultTemplate = store.Default(server.Settings().FontSize).Template, globalSettings = category == "music" ? (object)server.MusicSettings() : server.Settings() };
        }));
        methods.Register(prefix + "editor.close", (p, _) => Run(() =>
        {
            store.CloseDraft(Read<Token>(p).Draft);
            return true;
        }));
        methods.Register(prefix + "editor.validate", (p, _) => Run(() =>
        {
            var input = Read<Edit>(p);
            var warnings = new List<string>();
            store.UpdateDraft(input.Draft, input.Template, input.Overrides, save: false, warnings);
            return new { valid = true, warnings };
        }));
        methods.Register(prefix + "editor.save", (p, _) => Run(() =>
        {
            var input = Read<Edit>(p);
            var warnings = new List<string>();
            var saved = store.UpdateDraft(input.Draft, input.Template, input.Overrides, save: true, warnings);
            server.NotifyProject(category, saved.Metadata.Id);
            return new { metadata = saved.Metadata, warnings };
        }));
        methods.Register(prefix + "asset.add", (p, _) => Run(() =>
        {
            var token = Read<Token>(p).Draft;
            if (store.Draft(token) is null) throw OverlayJson.Invalid("Editor expirado.");
            using var dialog = new OpenFileDialog { Filter = "Imagens, fontes e CSS|*.png;*.jpg;*.jpeg;*.webp;*.gif;*.avif;*.svg;*.woff;*.woff2;*.ttf;*.otf;*.css" };
            if (dialog.ShowDialog() != DialogResult.OK) return null;
            var extension = Path.GetExtension(dialog.FileName).ToLowerInvariant();
            var stem = Regex.Replace(Path.GetFileNameWithoutExtension(dialog.FileName).ToLowerInvariant(), "[^a-z0-9_-]+", "-").Trim('-');
            var name = (stem.Length == 0 ? "asset" : stem[..Math.Min(stem.Length, 64)]) + extension;
            if (new FileInfo(dialog.FileName).Length > OverlayAssetFiles.MaxFileSize) throw OverlayJson.Invalid("Asset acima de 2 MB.");
            return store.ChangeAsset(token, name, File.ReadAllBytes(dialog.FileName));
        }));
        methods.Register(prefix + "asset.delete", (p, _) => Run(() =>
        {
            var input = Read<Asset>(p);
            return store.ChangeAsset(input.Draft, input.Name, null);
        }));
        methods.Register(prefix + "export", (p, _) => Run(() =>
        {
            var id = Read<Identified>(p).Id;
            if (store.Find(id) is null) throw OverlayJson.Invalid("Duplique o padrão antes de exportar.");
            using var dialog = new SaveFileDialog { Filter = "Template StreamBridge (*.zip)|*.zip", FileName = "overlay-" + category + ".zip", DefaultExt = "zip" };
            if (dialog.ShowDialog() != DialogResult.OK) return null;
            store.Export(id, dialog.FileName);
            return true;
        }));
        methods.Register(prefix + "import", (p, _) => Run(() =>
        {
            var input = Read<ImportName>(p);
            using var dialog = new OpenFileDialog { Filter = "Template StreamBridge (*.zip)|*.zip" };
            if (dialog.ShowDialog() != DialogResult.OK) return null;
            var warnings = new List<string>();
            var metadata = store.Import(dialog.FileName, input.Name, warnings);
            return new { id = metadata.Id, warnings };
        }));
    }

    private sealed record Named(string Name);
    private sealed record ImportName(string? Name);
    private sealed record Identified(Guid Id);
    private sealed record Duplicate(Guid Id, string Name);
    private sealed record Token(Guid Draft);
    private sealed record Edit(Guid Draft, ChatTemplate Template, ChatOverrides Overrides);
    private sealed record Asset(Guid Draft, string Name);

    private static ValueTask<object?> Run(Func<object?> action)
    {
        try { return ValueTask.FromResult<object?>(JsonSerializer.SerializeToElement(action(), OverlayJson.Options)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or System.Text.DecoderFallbackException)
        {
            throw new BridgeException("OVERLAY_FILE_ERROR", "Não foi possível ler ou gravar os arquivos do overlay.");
        }
    }

    private static ValueTask<object?> NoParameters(JsonElement parameters, Func<object> action)
    {
        if (parameters.EnumerateObject().Any()) throw OverlayJson.Invalid("Este método não aceita parâmetros.");
        return ValueTask.FromResult<object?>(JsonSerializer.SerializeToElement(action(), OverlayJson.Options));
    }

    private static T Read<T>(JsonElement parameters)
    {
        try { return parameters.Deserialize<T>(OverlayJson.Options) ?? throw OverlayJson.Invalid("Dados inválidos."); }
        catch (JsonException) { throw OverlayJson.Invalid("Dados inválidos."); }
    }
}
