using System.Text.Json;
using System.Text.RegularExpressions;

namespace StreamBridge.Desktop.Overlays;

internal sealed record RewardKey(string Platform, string ChannelId, string RewardId);
internal sealed record RewardLink(RewardKey Key, string Title);
internal sealed record RewardEvent(RewardKey Key, string User, string Reward, long? Cost = null, string? UserInput = null);
internal sealed record RewardEffect(int Duration = 5, string Message = "{{reward}}", bool ShowMessage = true,
    bool ShowUser = true, bool ShowPlatform = true, string? Visual = null, string? Audio = null,
    int Width = 520, int Height = 280, int X = 700, int Y = 380, bool KeepRatio = true, int Opacity = 100,
    bool Loop = false, int VideoVolume = 0, int AudioVolume = 100, string Entrance = "fade", string Exit = "fade",
    int AnimationMs = 350, string Html = "", string Css = "", RewardText? Text = null);
internal sealed record RewardText(string Font = "system", int Size = 28, string Color = "#ffffff", string Position = "over");
internal sealed record RewardAction(Guid Id, string Name, string Description, bool Enabled, RewardEffect Effect,
    RewardLink[] Links);
internal sealed record RewardGlobals(int Width = 1920, int Height = 1080, int Volume = 100, int IntervalMs = 500,
    bool Concurrent = false);
internal sealed record RewardRun(Guid Id, Guid ActionId, string Name, RewardEffect Effect, RewardEvent Event,
    bool Test, DateTimeOffset? Started, bool Preview = false, bool AudioOnly = false, bool Muted = false);

internal sealed partial class RewardActions : IDisposable
{
    private const int StateLimit = 4 * 1024 * 1024;
    private readonly object gate = new();
    private readonly string root;
    private readonly System.Threading.Timer ticker;
    private readonly List<RewardRun> pending = [];
    private readonly List<RewardRun> active = [];
    private readonly HashSet<(string Platform, string Channel, string Id)> received = [];
    private readonly Queue<(string Platform, string Channel, string Id)> recent = new();
    private readonly Dictionary<Guid, (RewardRun Run, DateTimeOffset Expires)> previews = [];
    private int clients;
    private long revision;
    private bool paused;
    private bool disposed;
    private DateTimeOffset readyAt;
    private sealed record Settings(RewardGlobals Globals, RewardAction[] Actions);
    private Settings settings = new(new(), []);

    internal RewardActions(string profile)
    {
        root = Path.Combine(profile, "overlays", "rewards");
        ticker = new System.Threading.Timer(_ => { lock (gate) Tick(); }, null, Timeout.Infinite, Timeout.Infinite);
        try
        {
            if (File.Exists(StateFile) && new FileInfo(StateFile).Length <= StateLimit)
            {
                var saved = JsonSerializer.Deserialize<Settings>(File.ReadAllBytes(StateFile), OverlayJson.Options);
                if (saved is { Globals: not null, Actions: not null } && saved.Actions.Length <= 64)
                {
                    Validate(saved.Globals);
                    foreach (var item in saved.Actions) Validate(item);
                    settings = saved;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or Bridge.BridgeException) { }
    }

    private string StateFile => Path.Combine(root, "actions.json");
    private string AssetsPath(Guid id) => Path.Combine(root, id.ToString("N"));

    private void Save(Settings next)
    {
        Directory.CreateDirectory(root);
        var temp = Path.Combine(root, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(next, OverlayJson.Options);
            if (bytes.Length > StateLimit) throw OverlayJson.Invalid("Limite de armazenamento das ações atingido.");
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, StateFile, overwrite: true);
            settings = next;
            revision++;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal object State(string? url, bool includeActions = true)
    {
        lock (gate)
        {
            Tick();
            return new {
                url, clients, globals = settings.Globals, actions = includeActions ? settings.Actions : [], paused,
                active = active.Select(run => new { run.Id, run.Name, run.Test }).ToArray(),
                pending = pending.Select(run => new { run.Id, run.Name, run.Test }).ToArray()
            };
        }
    }

    internal object Frame(out long version)
    {
        lock (gate)
        {
            Tick();
            version = revision;
            return new { settings.Globals.Width, settings.Globals.Height,
                runs = active.Select(run => new { run.Id, run.Effect.X, run.Effect.Y, run.Effect.Width, run.Effect.Height }).ToArray() };
        }
    }

    internal void Connect(int delta) { lock (gate) clients += delta; }

    internal RewardAction Get(Guid id)
    {
        lock (gate) return settings.Actions.FirstOrDefault(action => action.Id == id)
            ?? throw OverlayJson.Invalid("Ação de resgate não encontrada.");
    }

    internal RewardAction Create(string name)
    {
        lock (gate) return Insert(new(Guid.NewGuid(), name.Trim(), "", true, new(), []));
    }

    private RewardAction Insert(RewardAction action)
    {
        if (settings.Actions.Length >= 64) throw OverlayJson.Invalid("Limite de 64 ações de resgate.");
        Validate(action);
        Save(settings with { Actions = [..settings.Actions, action] });
        return action;
    }

    internal void Change(Guid id, string name, string description, bool enabled, RewardEffect effect,
        RewardLink[] links, bool transfer)
    {
        lock (gate)
        {
            var action = Get(id) with { Name = name.Trim(), Description = description, Enabled = enabled, Effect = effect, Links = links };
            Validate(action);
            CheckMedia(id, effect);
            var keys = links.Select(link => link.Key).ToHashSet();
            var conflicting = settings.Actions.FirstOrDefault(item => item.Id != id && item.Links.Any(link => keys.Contains(link.Key)));
            if (conflicting is not null && !transfer)
                throw new Bridge.BridgeException("REWARD_LINK_CONFLICT", $"Já existe vínculo com a ação {conflicting.Name}. Transferir?");
            Save(settings with { Actions = settings.Actions.Select(item => item.Id == id ? action :
                item with { Links = item.Links.Where(link => !keys.Contains(link.Key)).ToArray() }).ToArray() });
        }
    }

    internal void Link(Guid? destination, RewardLink link, bool transfer)
    {
        lock (gate)
        {
            Validate(link);
            var previous = settings.Actions.FirstOrDefault(item => item.Links.Any(other => other.Key == link.Key));
            if (destination is { } id)
            {
                var action = Get(id);
                Change(id, action.Name, action.Description, action.Enabled, action.Effect,
                    [..action.Links.Where(other => other.Key != link.Key), link], transfer);
            }
            else if (previous is not null)
                Change(previous.Id, previous.Name, previous.Description, previous.Enabled, previous.Effect,
                    previous.Links.Where(other => other.Key != link.Key).ToArray(), false);
        }
    }

    internal void Remove(Guid id)
    {
        lock (gate)
        {
            Get(id);
            Save(settings with { Actions = settings.Actions.Where(item => item.Id != id).ToArray() });
            pending.RemoveAll(item => item.ActionId == id);
            active.RemoveAll(item => item.ActionId == id);
            foreach (var run in previews.Where(pair => pair.Value.Run.ActionId == id).Select(pair => pair.Key).ToArray())
                previews.Remove(run);
            DeleteAssets(id);
        }
    }

    internal void Configure(RewardGlobals globals)
    {
        Validate(globals);
        lock (gate) Save(settings with { Globals = globals });
    }

    internal void Test(Guid id) { lock (gate) Enqueue(Get(id), Sample(Get(id)), true); }

    // Future adapters can call this after normalizing and authenticating an actual redemption.
    internal bool Accept(RewardEvent redemption, string? eventId = null)
    {
        lock (gate)
        {
            var action = settings.Actions.FirstOrDefault(item => item.Enabled &&
                item.Links.Any(link => link.Key == redemption.Key));
            if (action is null || disposed) return false;
            if (eventId is not null && !KeyPart(eventId)) return false;
            var key = (redemption.Key.Platform, redemption.Key.ChannelId, eventId ?? "");
            if (eventId is not null && received.Contains(key)) return false;
            var title = string.IsNullOrWhiteSpace(redemption.Reward)
                ? action.Links.First(link => link.Key == redemption.Key).Title : redemption.Reward;
            Enqueue(action, redemption with { User = Limit(redemption.User, 100), Reward = Limit(title, 200),
                UserInput = Limit(redemption.UserInput ?? "", 500) }, false);
            if (eventId is not null)
            {
                received.Add(key);
                recent.Enqueue(key);
                if (recent.Count > 1024) received.Remove(recent.Dequeue());
            }
            return true;
        }
    }

    internal Guid Preview(Guid id, RewardEffect? change, bool audioOnly = false, bool muted = false)
    {
        lock (gate)
        {
            Tick();
            var action = Get(id);
            var effect = change ?? action.Effect;
            Validate(action with { Effect = effect });
            CheckMedia(id, effect);
            if (previews.Count >= 128) previews.Remove(previews.First().Key);
            var run = new RewardRun(Guid.NewGuid(), id, action.Name, effect, Sample(action), true, null, true, audioOnly, muted);
            previews.Add(run.Id, (run, DateTimeOffset.UtcNow.AddMinutes(5)));
            return run.Id;
        }
    }

    internal RewardRun? GetRun(Guid id)
    {
        lock (gate)
        {
            Tick();
            return active.FirstOrDefault(run => run.Id == id) ?? previews.GetValueOrDefault(id).Run;
        }
    }

    internal int GlobalVolume { get { lock (gate) return settings.Globals.Volume; } }

    internal void Control(string operation, Guid? id)
    {
        lock (gate)
        {
            switch (operation)
            {
                case "pause": paused = true; break;
                case "resume": paused = false; break;
                case "skip":
                    if (id is { } run) active.RemoveAll(item => item.Id == run);
                    else if (active.Count > 0) active.RemoveAt(0);
                    readyAt = DateTimeOffset.UtcNow.AddMilliseconds(settings.Globals.IntervalMs);
                    break;
                case "stop": active.Clear(); paused = true; break;
                case "clear": pending.Clear(); break;
                default: throw OverlayJson.Invalid("Controle de fila inválido.");
            }
            revision++;
            Tick();
        }
    }

    private void Enqueue(RewardAction action, RewardEvent redemption, bool test)
    {
        if (pending.Count >= 100) throw OverlayJson.Invalid("Fila de resgates cheia.");
        pending.Add(new(Guid.NewGuid(), action.Id, action.Name, action.Effect, redemption, test, null));
        ticker.Change(120, 120);
        revision++;
        Tick();
    }

    private void Tick()
    {
        if (disposed) return;
        var now = DateTimeOffset.UtcNow;
        foreach (var key in previews.Where(pair => pair.Value.Expires <= now).Select(pair => pair.Key).ToArray())
            previews.Remove(key);
        if (active.RemoveAll(item => item.Started!.Value.AddSeconds(item.Effect.Duration) <= now) != 0)
        {
            readyAt = now.AddMilliseconds(settings.Globals.IntervalMs);
            revision++;
        }
        if (pending.Count == 0 && active.Count == 0) ticker.Change(Timeout.Infinite, Timeout.Infinite);
        var limit = settings.Globals.Concurrent ? 8 : 1;
        while (!paused && active.Count < limit && now >= readyAt && pending.Count != 0)
        {
            active.Add(pending[0] with { Started = now });
            pending.RemoveAt(0);
            revision++;
        }
    }

    public void Dispose() { lock (gate) { disposed = true; ticker.Dispose(); } }

    private static RewardEvent Sample(RewardAction action)
    {
        var link = action.Links.FirstOrDefault();
        return new(link?.Key ?? new("twitch", "preview", "test"), "Pessoa de teste",
            link?.Title ?? "Recompensa de teste", 100, "Mensagem de teste");
    }

    private static string Limit(string value, int size) => value[..Math.Min(value.Length, size)];

    private static void Validate(RewardGlobals value)
    {
        if (value.Width is < 320 or > 7680 || value.Height is < 180 or > 4320 ||
            value.Volume is < 0 or > 100 || value.IntervalMs is < 0 or > 60000)
            throw OverlayJson.Invalid("Resolução, volume ou intervalo de resgates inválidos.");
    }

    private static void Validate(RewardLink link)
    {
        if (link is null || link.Key is not { Platform: "twitch" or "kick" } key ||
            !KeyPart(key.ChannelId) || !KeyPart(key.RewardId) || link.Title is not { Length: <= 200 })
            throw OverlayJson.Invalid("Identificador de recompensa inválido.");
    }

    private static bool KeyPart(string value) => value is { Length: > 0 and <= 128 } &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or ':');

    private static bool Animation(string value) => value is "none" or "fade" or "zoom" or "slide";

    private static void Validate(RewardAction action)
    {
        if (action.Name is not { Length: > 0 and <= 80 } || action.Name.Any(char.IsControl) ||
            action.Description is not { Length: <= 500 } || action.Links is not { Length: <= 512 } ||
            action.Effect is not { Duration: >= 1 and <= 120, Width: >= 1 and <= 7680, Height: >= 1 and <= 4320,
                X: >= -7680 and <= 7680, Y: >= -4320 and <= 4320, Opacity: >= 0 and <= 100, VideoVolume: >= 0 and <= 100,
                AudioVolume: >= 0 and <= 100, AnimationMs: >= 0 and <= 10000, Message.Length: <= 1000,
                Html.Length: <= 18000, Css.Length: <= 18000 } effect ||
            effect.Html.Length + effect.Css.Length > 23000 || !Animation(effect.Entrance) || !Animation(effect.Exit))
            throw OverlayJson.Invalid("Nome, duração, posição, mídia ou template da ação inválido.");
        if (effect.Text is { } text && (text.Font is not ("system" or "arial" or "georgia" or "verdana" or "mono") ||
            text.Size is < 8 or > 144 || !Regex.IsMatch(text.Color ?? "", @"\A#[0-9a-fA-F]{6}\z") ||
            text.Position is not ("over" or "above" or "below" or "left" or "right")))
            throw OverlayJson.Invalid("Aparência do texto inválida.");
        foreach (var link in action.Links) Validate(link);
        if (action.Links.Select(link => link.Key).Distinct().Count() != action.Links.Length)
            throw OverlayJson.Invalid("A ação contém vínculos duplicados.");
        // Reuse the existing validator with equivalent text/platform placeholders.
        var html = Regex.Replace(effect.Html, @"\{\{\s*(user|reward|cost|userInput|actionName|message)\s*\}\}", "{{messageText}}");
        ChatTemplates.Validate(new(ChatTemplates.Default.Layout, html.Length == 0 ? "<div></div>" : html, effect.Css), new());
    }
}
