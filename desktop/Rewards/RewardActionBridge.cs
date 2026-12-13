using System.Diagnostics;
using System.Text.Json;
using StreamBridge.Desktop.Bridge;
using StreamBridge.Desktop.Overlays;

namespace StreamBridge.Desktop.Rewards;

internal static class RewardActionBridge
{
    private sealed record Request(string Operation, Guid Id = default, Guid? Destination = null,
        string? Name = null, string? Description = null, bool Enabled = true, RewardEffect? Effect = null,
        RewardLink[]? Links = null, RewardLink? Link = null, bool Transfer = false,
        RewardGlobals? Globals = null, string? Control = null, bool AudioOnly = false, bool Muted = false);

    internal static void Register(BridgeMethodRegistry registry, OverlayServer server)
    {
        var actions = server.RewardAlerts;
        registry.Register("rewards.actions", (parameters, _) =>
        {
            try
            {
                var request = parameters.Deserialize<Request>(OverlayJson.Options) ??
                    throw OverlayJson.Invalid("Parâmetros de ação inválidos.");
                var result = Execute(request, server, actions);
                return ValueTask.FromResult<object?>(JsonSerializer.SerializeToElement(result, OverlayJson.Options));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                throw new BridgeException("REWARD_ACTION_FILE", "Não foi possível ler ou gravar os arquivos da ação.");
            }
        });
    }

    private static object? Execute(Request input, OverlayServer server, RewardActions actions)
    {
        var url = server.ProjectUrl("rewards");
        object State() => actions.State(url);
        switch (input.Operation)
        {
            case "state": return State();
            case "queue": return actions.State(url, includeActions: false);
            case "create": return actions.Create(input.Name ?? "");
            case "assets": return actions.Assets(input.Id);
            case "save":
                actions.Change(input.Id, input.Name ?? "", input.Description ?? "", input.Enabled,
                    input.Effect ?? throw OverlayJson.Invalid("Configuração de efeito ausente."), input.Links ?? [], input.Transfer);
                return State();
            case "link":
                actions.Link(input.Destination, input.Link ?? throw OverlayJson.Invalid("Recompensa ausente."), input.Transfer);
                return State();
            case "configure":
                actions.Configure(input.Globals ?? throw OverlayJson.Invalid("Configurações ausentes."));
                return State();
            case "control":
                actions.Control(input.Control ?? "", input.Id == Guid.Empty ? null : input.Id);
                return State();
            case "test": actions.Test(input.Id); return State();
            case "delete": actions.Remove(input.Id); return State();
            case "duplicate": return actions.Duplicate(input.Id);
            case "preview":
                if (url is null) throw OverlayJson.Invalid("O servidor de overlays está parado.");
                var id = actions.Preview(input.Id, input.Effect, input.AudioOnly, input.Muted);
                return new { url = $"{url}/action/{id:D}/" };
            case "open":
                if (url is null) throw OverlayJson.Invalid("O servidor de overlays está parado.");
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
                return true;
            case "addAsset":
                using (var file = new OpenFileDialog
                {
                    Filter = "Imagens, vídeo, áudio, fontes e CSS|*.png;*.jpg;*.jpeg;*.webp;*.gif;*.mp4;*.webm;*.mp3;*.wav;*.ogg;*.m4a;*.woff;*.woff2;*.ttf;*.otf;*.svg;*.css"
                })
                    if (file.ShowDialog() == DialogResult.OK) actions.AddAsset(input.Id, file.FileName);
                return actions.Assets(input.Id);
            case "removeAsset":
                actions.RemoveAsset(input.Id, input.Name ?? "");
                return actions.Assets(input.Id);
            case "import":
                using (var file = new OpenFileDialog { Filter = "Ação de resgate (*.zip)|*.zip" })
                    return file.ShowDialog() == DialogResult.OK ? actions.Import(file.FileName) : null;
            case "export":
                using (var file = new SaveFileDialog { Filter = "Ação de resgate (*.zip)|*.zip", FileName = "acao-resgate.zip" })
                {
                    if (file.ShowDialog() != DialogResult.OK) return false;
                    actions.Export(input.Id, file.FileName);
                    return true;
                }
            default: throw OverlayJson.Invalid("Operação de resgates inválida.");
        }
    }
}
