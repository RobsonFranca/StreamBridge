using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Connections;
using StreamBridge.Desktop.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;

namespace StreamBridge.Desktop.Overlays;

internal sealed class OverlayServer : IAsyncDisposable
{
    private readonly string directory;
    private readonly string settingsFile;
    private readonly string musicSettingsFile;
    private readonly SemaphoreSlim lifecycle = new(1);
    private readonly object sync = new();
    private sealed record Reader(Guid? Id, Channel<byte[]> Queue, bool Music)
    {
        public string? Filter { get; set; }
        public long FilterVersion { get; set; }
    }
    private readonly HashSet<Reader> clients = [];
    private readonly HashSet<(string Platform, string Channel, string Id)> seen = [];
    private readonly Queue<(string Platform, string Channel, string Id)> recent = new();
    private OverlaySettings settings;
    private long revision;
    private readonly Dictionary<Guid, long> musicRevisions = [];
    private MusicVisibility musicSettings = new();
    private object musicState = new { };
    private long musicReveal;
    private long musicRevealedAt;
    private WebApplication? server;
    private string? error;
    private bool disposed;
    public ChatOverlayStore Projects { get; }
    public ChatOverlayStore MusicProjects { get; }
    public RewardActions RewardAlerts { get; }

    public OverlayServer(string profileDirectory)
    {
        directory = Path.Combine(AppContext.BaseDirectory, "Overlays", "chat");
        settingsFile = Path.Combine(profileDirectory, "overlay-settings.v1.json");
        musicSettingsFile = Path.Combine(profileDirectory, "overlay-music-settings.v1.json");
        settings = ReadSettings();
        Projects = new(profileDirectory);
        MusicProjects = new(profileDirectory, "music");
        RewardAlerts = new(profileDirectory);
        try
        {
            var saved = JsonSerializer.Deserialize<MusicVisibility>(File.ReadAllText(musicSettingsFile), OverlayJson.Options);
            if (saved?.IsValid == true) musicSettings = saved;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
    }

    private OverlaySettings ReadSettings()
    {
        try
        {
            var saved = JsonSerializer.Deserialize<OverlaySettings>(File.ReadAllText(settingsFile), OverlayJson.Options);
            if (saved?.IsValid == true) return saved;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        return new();
    }

    public object State()
    {
        lock (sync)
            return new { running = server is not null, port = settings.Port,
                url = server is null ? null : Origin(settings.Port) + "/overlays/chat", clients = clients.Count, error };
    }

    internal (bool Running, int Clients) DiagnosticStatus()
    {
        lock (sync) return (server is not null, clients.Count);
    }

    public OverlaySettings Settings()
    {
        lock (sync) return settings;
    }

    public string? ChatUrl(Guid? id = null, bool preview = false)
        => ProjectUrl("chat", id, preview);

    public string? ProjectUrl(string category, Guid? id = null, bool preview = false)
    {
        lock (sync) return server is null ? null : Origin(settings.Port) + "/overlays/" + category +
            (id is null ? "" : (preview ? "/preview/" : "/") + id.Value.ToString("N"));
    }

    public MusicVisibility MusicSettings() { lock (sync) return new MusicVisibility().Apply(musicSettings); }
    public MusicVisibility SaveMusicSettings(MusicVisibility value)
    {
        if (!value.IsValid) throw OverlayJson.Invalid("Configurações musicais inválidas.");
        lock (sync)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(musicSettingsFile)!);
            var temp = musicSettingsFile + ".tmp";
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(value, OverlayJson.Options));
                File.Move(temp, musicSettingsFile, overwrite: true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            musicSettings = value;
            NotifyProject("music", null);
            return MusicSettings();
        }
    }

    public void PublishMusic(object state)
    {
        lock (sync)
        {
            musicState = state;
            foreach (var reader in clients.Where(c => c.Music)) PushMusic(reader);
        }
    }

    public void RevealMusic()
    {
        lock (sync)
        {
            musicReveal++;
            musicRevealedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            foreach (var reader in clients.Where(c => c.Music)) PushMusic(reader);
        }
    }

    public void NotifyProject(string category, Guid? id)
    {
        if (category == "chat") { NotifyClients(id); return; }
        lock (sync)
        {
            if (id is { } projectId && MusicProjects.Find(projectId) is not null)
                musicRevisions[projectId] = musicRevisions.GetValueOrDefault(projectId) + 1;
            else if (id is { } deletedId) musicRevisions.Remove(deletedId);
            foreach (var reader in clients.Where(c => c.Music && (id is null || c.Id == id))) PushMusic(reader);
        }
    }

    private void PushMusic(Reader reader)
    {
        var metadata = reader.Id is { } id ? MusicProjects.Find(id) : null;
        var effective = (metadata?.Overrides.Music ?? new()).Apply(musicSettings);
        var deleted = reader.Id is not null && metadata is null;
        reader.Queue.Writer.TryWrite(JsonSerializer.SerializeToUtf8Bytes(new {
            type = deleted ? "deleted" : "music.stateChanged", state = musicState, settings = effective,
            reveal = musicReveal, revealedAtMs = musicRevealedAt,
            revision = reader.Id is { } projectId ? musicRevisions.GetValueOrDefault(projectId) : 0
        }, OverlayJson.Options));
    }

    public async Task StartAsync()
    {
        try { await ApplyAsync(Settings(), persist: false, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception failure)
        {
            DiagnosticLog.Record(DiagnosticEvent.Overlays_Failed, failure);
            lock (sync) error = "Não foi possível iniciar o servidor de overlays.";
        }
    }

    public async Task ApplyAsync(OverlaySettings requested, bool persist, CancellationToken cancellation)
    {
        await lifecycle.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            if (disposed) return;
            var previous = server;
            WebApplication? replacement = null;
            if (previous is null || requested.Port != Settings().Port)
            {
                replacement = CreateServer(requested.Port);
                try
                {
                    await replacement.StartAsync(cancellation).ConfigureAwait(false);
                }
                catch (Exception failure) when (failure is IOException or AddressInUseException)
                {
                    await replacement.DisposeAsync().ConfigureAwait(false);
                    DiagnosticLog.Record(DiagnosticEvent.Overlays_PortFailed, failure);
                    var message = failure is AddressInUseException || failure.InnerException is AddressInUseException
                        ? $"A porta {requested.Port} está ocupada. Escolha outra porta."
                        : $"Não foi possível abrir a porta {requested.Port}.";
                    lock (sync) error = message;
                    if (persist) throw new Bridge.BridgeException("PORT_UNAVAILABLE", message);
                    return;
                }
                catch
                {
                    await replacement.DisposeAsync().ConfigureAwait(false);
                    throw;
                }
            }

            try
            {
                if (persist)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(settingsFile)!);
                    var temporary = settingsFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(requested, OverlayJson.Options), cancellation)
                            .ConfigureAwait(false);
                        File.Move(temporary, settingsFile, overwrite: true);
                    }
                    finally { if (File.Exists(temporary)) File.Delete(temporary); }
                }
            }
            catch
            {
                if (replacement is not null) await StopAsync(replacement).ConfigureAwait(false);
                throw;
            }

            lock (sync)
            {
                settings = requested;
                server = replacement ?? previous;
                error = null;
                NotifyClients(null);
            }
            if (replacement is not null) DiagnosticLog.Record(DiagnosticEvent.Overlays_Started);
            if (replacement is not null && previous is not null) await StopAsync(previous).ConfigureAwait(false);
        }
        finally { lifecycle.Release(); }
    }

    public int Publish(IEnumerable<OverlayMessage> messages, Guid? target = null)
    {
        lock (sync)
        {
            if (server is null) return 0;
            var batch = new List<OverlayMessage>();
            foreach (var message in messages)
            {
                if (IsPrivateNote(message.Text)) continue;
                if (!string.IsNullOrEmpty(message.Id))
                {
                    var key = (message.Platform, message.Channel, message.Id);
                    if (!seen.Add(key)) continue;
                    recent.Enqueue(key);
                    if (recent.Count > 4096) seen.Remove(recent.Dequeue());
                }
                batch.Add(IsPrivateNote(message.Reply?.Text) ? message with { Reply = null } : message);
            }
            if (batch.Count > 0)
                foreach (var client in clients)
                {
                    if (client.Music) continue;
                    if (target is not null && (client.Id ?? Guid.Empty) != target) continue;
                    var effective = Effective(client.Id);
                    if (effective is null) continue;
                    var filtered = batch.Where(message => ChatFilters.Allows(effective, message))
                        .Select(message => message with { Login = null }).ToArray();
                    if (filtered.Length > 0) Push(client, effective, filtered);
                }
            return batch.Count;
        }
    }

    private static bool IsPrivateNote(string? text) => text is not null &&
        Regex.IsMatch(text, @"^\s*!(?:note|fixed)(?:\s|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private OverlaySettings? Effective(Guid? id) => id is null ? settings : Projects.Find(id.Value)?.Overrides.Apply(settings);

    public void NotifyClients(Guid? id)
    {
        lock (sync)
        {
            revision++;
            foreach (var client in clients)
            {
                if (client.Music) continue;
                if (id is not null && client.Id != id) continue;
                var effective = Effective(client.Id);
                if (effective is not null) Push(client, effective);
                else client.Queue.Writer.TryWrite(JsonSerializer.SerializeToUtf8Bytes(new { type = "deleted" }));
            }
        }
    }

    private void Push(Reader client, OverlaySettings effective, OverlayMessage[]? messages = null)
    {
        var filter = JsonSerializer.Serialize(new { effective.Platforms, effective.Roles, effective.IgnoredUsers,
            effective.HideBots, effective.HideCommands });
        if (filter != client.Filter)
        {
            client.Filter = filter;
            client.FilterVersion++;
        }
        // Include current settings in chat frames in case a slow reader skipped an update.
        client.Queue.Writer.TryWrite(JsonSerializer.SerializeToUtf8Bytes(new {
            type = messages is null ? "settings" : "chat", settings = ChatFilters.PublicSettings(effective),
            revision, filterVersion = client.FilterVersion, messages
        }, OverlayJson.Options));
    }

    private static string Origin(int port) => $"http://127.0.0.1:{port}";

    private WebApplication CreateServer(int port)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [] });
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.Services.Configure<Microsoft.Extensions.Hosting.HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(3));
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Limits.MaxConcurrentConnections = 64;
            options.Limits.MaxConcurrentUpgradedConnections = 24;
            options.Listen(IPAddress.Loopback, port);
        });
        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            if (context.Request.Host.Host != "127.0.0.1" || context.Request.Host.Port != port)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            // OBS adds its Browser Source CSS as an inline style.
            var ancestors = context.Request.Path.StartsWithSegments("/overlays/chat/preview") ||
                context.Request.Path.StartsWithSegments("/overlays/music/preview") ||
                context.Request.Path.StartsWithSegments("/overlays/chat/gallery") ||
                context.Request.Path.StartsWithSegments("/overlays/music/gallery")
                ? "https://streambridge.example" : "'none'";
            context.Response.Headers.ContentSecurityPolicy = $"default-src 'none'; script-src {Origin(port)}/overlays/chat-template.js {Origin(port)}/overlays/chat.js {Origin(port)}/overlays/music.js; style-src 'self' 'unsafe-inline'; " +
                $"connect-src 'self' ws://127.0.0.1:{port}; img-src 'self' data: https://static-cdn.jtvnw.net https://cdn.betterttv.net " +
                $"https://files.kick.com https://cdn.kick.com https://images.kick.com https://assets.twitch.tv https://static.kick.com https://ext.cdn.kick.com " +
                $"https://i.ytimg.com https://yt3.ggpht.com https://*.googleusercontent.com; " +
                $"font-src 'self' data:; frame-ancestors {ancestors}; base-uri 'none'; form-action 'none'; object-src 'none'";
            await next(context);
        });
        app.UseWebSockets(new WebSocketOptions { AllowedOrigins = { Origin(port) }, KeepAliveInterval = TimeSpan.FromSeconds(20) });
        MapAsset(app, "/overlays/chat", "index.html", "text/html; charset=utf-8");
        MapAsset(app, "/overlays/chat.css", "chat.css", "text/css; charset=utf-8");
        MapAsset(app, "/overlays/chat.js", "chat.js", "text/javascript; charset=utf-8");
        MapAsset(app, "/overlays/chat-template.js", "template.js", "text/javascript; charset=utf-8");
        MapAsset(app, "/overlays/twitch-badges.json", "twitch-badges.json", "application/json; charset=utf-8");
        app.MapGet("/overlays/chat/ws", (HttpContext context) => ConnectAsync(context, app.Lifetime.ApplicationStopping, null));
        MapProject(app, "/overlays/chat/{id:guid}", draft: false);
        MapProject(app, "/overlays/chat/preview/{id:guid}", draft: true);
        MapProject(app, "/overlays/chat/gallery/{id:guid}", draft: false, gallery: true);
        app.MapGet("/overlays/chat/{id:guid}/ws", (HttpContext context, Guid id) =>
            ConnectAsync(context, app.Lifetime.ApplicationStopping, id));
        MapAsset(app, "/overlays/music", "music.html", "text/html; charset=utf-8");
        MapAsset(app, "/overlays/music.js", "music.js", "text/javascript; charset=utf-8");
        app.MapGet("/overlays/music/template.json", () => Results.Json(new { template = MusicTemplates.Default }, OverlayJson.Options));
        app.MapGet("/overlays/music/style.css", () => Results.Text(MusicTemplates.Default.Css, "text/css; charset=utf-8"));
        app.MapGet("/overlays/music/ws", (HttpContext context) => ConnectAsync(context, app.Lifetime.ApplicationStopping, null, music: true));
        MapProject(app, "/overlays/music/{id:guid}", false, music: true);
        MapProject(app, "/overlays/music/preview/{id:guid}", true, music: true);
        MapProject(app, "/overlays/music/gallery/{id:guid}", false, music: true, gallery: true);
        app.MapGet("/overlays/music/{id:guid}/ws", (HttpContext context, Guid id) =>
            ConnectAsync(context, app.Lifetime.ApplicationStopping, id, music: true));
        RewardOverlayRoutes.Map(app, RewardAlerts, directory, Origin(port));
        return app;
    }

    private void MapProject(WebApplication app, string route, bool draft, bool music = false, bool gallery = false)
    {
        var store = music ? MusicProjects : Projects;
        bool SystemCard(Guid id) => gallery && id == Guid.Empty;
        bool Exists(Guid id) => SystemCard(id) || (draft ? store.Draft(id) is not null : store.Find(id) is not null);
        ChatTemplate? Template(Guid id) => SystemCard(id) ? store.Default(Settings().FontSize).Template :
            draft ? store.Draft(id)?.Template : store.Template(id);
        app.MapGet(route, (HttpContext context, Guid id) =>
        {
            if (!Exists(id)) return Results.NotFound();
            var project = context.Request.Path.Value!;
            if (!project.EndsWith('/'))
                return Results.Redirect(project + "/" + context.Request.QueryString);
            project = project.TrimEnd('/');
            var origin = Origin(context.Request.Host.Port!.Value);
            var baseUrl = origin + project + "/";
            var policy = context.Response.Headers.ContentSecurityPolicy.ToString()
                .Replace("base-uri 'none'", $"base-uri {baseUrl}", StringComparison.Ordinal)
                .Replace("style-src 'self'", $"style-src {origin}/overlays/chat.css {baseUrl}style.css {baseUrl}assets/", StringComparison.Ordinal)
                .Replace("img-src 'self'", $"img-src {baseUrl}assets/", StringComparison.Ordinal)
                .Replace("font-src 'self'", $"font-src {baseUrl}assets/", StringComparison.Ordinal);
            context.Response.Headers.ContentSecurityPolicy = policy;
            var html = File.ReadAllText(Path.Combine(directory, music ? "music.html" : "index.html"));
            return Results.Text(html.Replace("</head>",
                $"<base href=\"{System.Text.Encodings.Web.HtmlEncoder.Default.Encode(baseUrl)}\"></head>",
                StringComparison.Ordinal), "text/html; charset=utf-8");
        });
        app.MapGet(route + "/template.json", (Guid id) =>
        {
            if (draft)
            {
                var item = store.Draft(id);
                if (item is null) return Results.NotFound();
                if (music) return Results.Json(new { template = item.Template,
                    settings = (item.Metadata.Overrides.Music ?? new()).Apply(MusicSettings()) }, OverlayJson.Options);
                var effective = item.Metadata.Overrides.Apply(Settings());
                return Results.Json(new { template = item.Template, settings = ChatFilters.PublicSettings(effective),
                    samples = OverlaySamples.Messages().Where(message => ChatFilters.Allows(effective, message)) }, OverlayJson.Options);
            }
            if (gallery)
            {
                var savedTemplate = Template(id);
                if (savedTemplate is null) return Results.NotFound();
                var overrides = store.Find(id)?.Overrides ?? new();
                if (music) return Results.Json(new { template = savedTemplate,
                    settings = (overrides.Music ?? new()).Apply(MusicSettings()) with {
                        DisplaySeconds = 0, Entrance = "none", OnlyRequests = false
                    } }, OverlayJson.Options);
                var effective = overrides.Apply(Settings()) with { Duration = 0 };
                return Results.Json(new { template = savedTemplate, settings = ChatFilters.PublicSettings(effective),
                    samples = OverlaySamples.Messages().Where(message => ChatFilters.Allows(effective, message)) }, OverlayJson.Options);
            }
            return Template(id) is { } template ? Results.Json(new { template }, OverlayJson.Options) : Results.NotFound();
        });
        app.MapGet(route + "/style.css", (Guid id) => Template(id) is { } template
            ? Results.Text(template.Css, "text/css; charset=utf-8") : Results.NotFound());
        app.MapGet(route + "/assets/{**name}", (HttpContext context, Guid id, string name) =>
        {
            if (store.Asset(id, name, draft) is not { } bytes) return Results.NotFound();
            var type = OverlayAssetFiles.ContentType(name);
            if (type == "image/svg+xml")
            {
                var path = context.Request.Path.Value!;
                var assets = path[..(path.IndexOf("/assets/", StringComparison.Ordinal) + 8)];
                var scope = Origin(context.Request.Host.Port!.Value) + assets;
                context.Response.Headers.ContentSecurityPolicy = "sandbox; default-src 'none'; script-src 'none'; " +
                    $"img-src {scope} data:; style-src 'unsafe-inline' {scope}; font-src {scope} data:; " +
                    "frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
            }
            return Results.File(bytes, type);
        });
    }

    private void MapAsset(WebApplication app, string route, string file, string type) =>
        app.MapGet(route, () => Results.File(Path.Combine(directory, file), type));

    private async Task ConnectAsync(HttpContext context, CancellationToken stopping, Guid? id, bool music = false)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        if (id is not null && (music ? MusicProjects : Projects).Find(id.Value) is null)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stopping, context.RequestAborted);
        var queue = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(128)
        {
            SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest
        });
        var client = new Reader(id, queue, music);
        lock (sync)
        {
            if (music) PushMusic(client);
            else if (Effective(id) is { } effective) Push(client, effective);
            else return;
            clients.Add(client);
        }
        var send = SendAsync(socket, queue.Reader, lifetime.Token);
        var receive = socket.ReceiveAsync(new ArraySegment<byte>(new byte[256]), lifetime.Token);
        try
        {
            await Task.WhenAny(send, receive);
            await lifetime.CancelAsync();
            await Task.WhenAll(send, receive);
        }
        catch (Exception failure) when (failure is OperationCanceledException or WebSocketException or IOException) { }
        finally
        {
            lock (sync) clients.Remove(client);
            queue.Writer.TryComplete();
        }
    }

    private static async Task SendAsync(WebSocket socket, ChannelReader<byte[]> queue, CancellationToken cancellation)
    {
        await foreach (var frame in queue.ReadAllAsync(cancellation))
            await socket.SendAsync(frame.AsMemory(), WebSocketMessageType.Text, true, cancellation);
    }

    private static async Task StopAsync(WebApplication current)
    {
        try { await current.StopAsync().ConfigureAwait(false); }
        finally { await current.DisposeAsync().ConfigureAwait(false); }
    }

    public async ValueTask DisposeAsync()
    {
        await lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            if (disposed) return;
            disposed = true;
            RewardAlerts.Dispose();
            WebApplication? current;
            lock (sync) { current = server; server = null; }
            if (current is not null)
            {
                await StopAsync(current).ConfigureAwait(false);
                DiagnosticLog.Record(DiagnosticEvent.Overlays_Stopped);
            }
        }
        finally { lifecycle.Release(); }
    }
}
