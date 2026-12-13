using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text.Json;
using StreamBridge.Desktop.Bridge;
using StreamBridge.Desktop.Music;
using StreamBridge.Desktop.Overlays;

if (args.FirstOrDefault() == "--diagnostics")
{
    DiagnosticTests.Run();
    return;
}

if (args.FirstOrDefault() == "--web-updates")
{
    await WebUpdateTests.RunAsync(args[1..]);
    return;
}

var profile = Path.Combine(Path.GetTempPath(), "streambridge-requests-test-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(profile);
try
{
    await TestRequests();
    await TestInterleaving();
    await TestIdleQueue();
    await TestNavigation();
    await TestMetadata();
    await TestSessionCapture();
    await TestOverlays();
    Console.WriteLine("Pedidos, recuperação, templates e WebSockets validados.");
}
finally { Directory.Delete(profile, recursive: true); }

async Task TestIdleQueue()
{
    const string firstId = "lgtMhvVCwX8";
    const string secondId = "CJeGZaKESQs";
    var folder = Path.Combine(profile, "idle-queue");
    var fake = new FakeProvider { ReturnToIdle = true };
    using var music = new MusicService(fake, folder);
    using var service = new MusicRequests(music, folder);
    var methods = Register(service);
    music.Register(methods);
    await Invoke(methods, "sessions.start", new { });
    await Invoke(methods, "requests.updateSettings", new RequestSettings(Enabled: true, AutoPlay: false));
    fake.Idle();
    foreach (var id in new[] { firstId, secondId })
    {
        await Invoke(methods, "requests.add", new { text = "https://youtu.be/" + id });
        var items = (await Invoke(methods, "requests.list")).GetProperty("current").GetProperty("requests");
        await Invoke(methods, "requests.approve", new { id = items[items.GetArrayLength() - 1].GetProperty("id").GetGuid() });
    }
    await Invoke(methods, "requests.updateSettings", new RequestSettings(Enabled: true));
    var queued = (await Invoke(methods, "requests.list")).GetProperty("current").GetProperty("requests");
    await Invoke(methods, "requests.playNow", new { id = queued[0].GetProperty("id").GetGuid() });
    fake.Play(firstId);
    fake.End(firstId);
    for (var wait = 0; wait < 50 && fake.Opened != secondId; wait++) await Task.Delay(20);
    Check(fake.Opened == secondId, "fila continua após o pedido quando o principal está vazio");
    fake.Play(secondId);
    await Invoke(methods, "previous");
    Check(fake.Opened == firstId, "anterior volta ao pedido anterior com o principal vazio");
    fake.Play(firstId);
    fake.End(firstId);
    for (var wait = 0; wait < 50 && fake.Opened != secondId; wait++) await Task.Delay(20);
    Check(fake.Opened == secondId, "fila segue para o segundo pedido novamente");
    fake.Play(secondId);
    fake.End(secondId);
    for (var wait = 0; wait < 50 && fake.ClosedRequests < 4; wait++) await Task.Delay(20);
    Check(fake.ClosedRequests == 4, "último pedido devolve o player vazio");
}

async Task TestSessionCapture()
{
    using var music = new MusicService(new FakeProvider(), Path.Combine(profile, "session-capture"));
    using var service = new MusicRequests(music, Path.Combine(profile, "session-capture"));
    var methods = Register(service);
    var started = await Invoke(methods, "sessions.start", new { });
    var session = started.GetProperty("current");
    Check(!string.IsNullOrEmpty(session.GetProperty("name").GetString()) &&
        started.GetProperty("settings").GetProperty("enabled").GetBoolean(), "sessão com data e captura automática");
    var id = session.GetProperty("id").GetGuid();
    await Invoke(methods, "requests.chat", new {
        command = "addmusic", text = "<youtu.be/CJeGZaKESQs>", user = new { platform = "kick", id = "42", username = "Teste" },
        roles = Array.Empty<string>(), allowedRoles = new[] { "everyone" }, allowedUsers = Array.Empty<string>()
    });
    Check((await Invoke(methods, "requests.list")).GetProperty("pendingApprovalCount").GetInt32() == 1,
        "pedido recebido sem ativação adicional");
    await Reject(() => Invoke(methods, "sessions.delete", new { id }));
    var ended = await Invoke(methods, "sessions.end", new { });
    Check(!ended.GetProperty("settings").GetProperty("enabled").GetBoolean(), "encerrar sessão desativa captura");
    var deleted = await Invoke(methods, "sessions.delete", new { id });
    Check(deleted.GetProperty("sessions").GetArrayLength() == 0, "exclusão da sessão");
}

async Task TestMetadata()
{
    const string id = "9gWIIIr2Asw";
    using var response = JsonDocument.Parse("""
        {"type":"video","title":"Faixa pública","author_name":"Canal do vídeo",
         "thumbnail_url":"https://i.ytimg.com/vi/9gWIIIr2Asw/hqdefault.jpg","html":"<iframe></iframe>"}
        """);
    var parsed = YouTubeRequestMetadata.Read(id, response.RootElement);
    Check(parsed?.Title == "Faixa pública" && parsed.ArtworkUrl is not null, "metadados públicos");
    Check(YouTubeRequestMetadata.Read("abcdefghijk", response.RootElement)?.ArtworkUrl is null, "capa vinculada ao ID");
    var folder = Path.Combine(profile, "metadata");
    using var music = new MusicService(new FakeProvider(), folder);
    var lookup = new TaskCompletionSource<RequestMetadata?>(TaskCreationOptions.RunContinuationsAsynchronously);
    using var requests = new MusicRequests(music, folder, (_, _) => lookup.Task);
    var methods = Register(requests);
    await Invoke(methods, "sessions.start", new { });
    await Invoke(methods, "requests.add", new { text = "https://youtu.be/" + id });
    var initial = (await Invoke(methods, "requests.list")).GetProperty("current").GetProperty("requests")[0];
    Check(initial.GetProperty("track").ValueKind == JsonValueKind.Null, "pedido não espera a rede");
    lookup.SetResult(parsed);
    var stored = initial;
    for (var attempt = 0; attempt < 50 && stored.GetProperty("track").ValueKind == JsonValueKind.Null; attempt++)
    {
        await Task.Delay(20);
        stored = (await Invoke(methods, "requests.list")).GetProperty("current").GetProperty("requests")[0];
    }
    Check(stored.GetProperty("uploader").GetString() == "Canal do vídeo" &&
        stored.GetProperty("track").GetProperty("artist").ValueKind == JsonValueKind.Null &&
        stored.GetProperty("durationMs").ValueKind == JsonValueKind.Null &&
        stored.GetProperty("status").GetString() == "pending", "canal e capa enriquecem sem validar duração ou alterar aprovação");
}

async Task TestNavigation()
{
    var folder = Path.Combine(profile, "navigation");
    var fake = new FakeProvider();
    using var music = new MusicService(fake, folder);
    using var requests = new MusicRequests(music, folder);
    var methods = Register(requests);
    music.Register(methods);
    await Invoke(methods, "sessions.start", new { });
    fake.Play("12345678901");
    await Invoke(methods, "requests.add", new { text = "https://youtu.be/CJeGZaKESQs" });
    var id = (await Invoke(methods, "requests.list")).GetProperty("current").GetProperty("requests")[0].GetProperty("id").GetGuid();
    await Invoke(methods, "requests.approve", new { id });
    Check(requests.NavigationOverrides().Contains("next"), "próximo disponível pela fila");
    await Invoke(methods, "next");
    Check(fake.Opened == "CJeGZaKESQs", "próximo no principal abre pedido");
    fake.Play("CJeGZaKESQs");
    await Invoke(methods, "next");
    Check(fake.AdvancedAfterRequest, "próximo no pedido avança a playlist original");
    fake.Play("abcdefghijk");
    Check(requests.NavigationOverrides().Contains("previous"), "anterior disponível para revisitar pedido");
    await Invoke(methods, "previous");
    var replay = (await Invoke(methods, "requests.list")).GetProperty("opening");
    Check(replay.GetProperty("trackId").GetString() == "CJeGZaKESQs" && replay.GetProperty("id").GetGuid() != id,
        "anterior abre a faixa pedida sem alterar o histórico anterior");
    fake.Play("CJeGZaKESQs");
    await Invoke(methods, "next");
    Check(!fake.AdvancedAfterRequest, "depois de revisitar, retoma a mesma faixa da playlist");
}

async Task TestInterleaving()
{
    var folder = Path.Combine(profile, "automatic");
    var fake = new FakeProvider();
    using var music = new MusicService(fake, folder);
    using var service = new MusicRequests(music, folder);
    var methods = Register(service);
    await Invoke(methods, "sessions.start", new { text = "Intercalado" });
    fake.Play("12345678901");
    await Invoke(methods, "requests.add", new { text = "https://youtu.be/CJeGZaKESQs" });
    var waiting = (await Invoke(methods, "requests.list")).GetProperty("current").GetProperty("requests")[0].GetProperty("id").GetGuid();
    await Invoke(methods, "requests.approve", new { id = waiting });
    Check(fake.Opened is null, "aguarda o término da faixa principal");
    fake.End("12345678901");
    for (var i = 0; i < 50 && fake.Opened is null; i++) await Task.Delay(20);
    Check(fake.Opened == "CJeGZaKESQs", "pedido abre automaticamente após o término");
    fake.DenyPlayback();
    for (var i = 0; i < 50 && fake.ClosedRequests == 0; i++) await Task.Delay(20);
    var restored = await Invoke(methods, "requests.list");
    Check(restored.GetProperty("manualStartRequired").GetBoolean() && restored.GetProperty("queueCount").GetInt32() == 1 &&
        fake.ClosedRequests == 1, "autoplay bloqueado devolve o pedido e libera o principal");
    await Invoke(methods, "requests.playNow", new { id = waiting });
    fake.Play("CJeGZaKESQs");
    fake.End("CJeGZaKESQs");
    for (var i = 0; i < 50 && fake.ClosedRequests < 2; i++) await Task.Delay(20);
    Check(fake.ClosedRequests == 2, "fim do pedido fecha a aba temporária");
}

async Task TestRequests()
{
    var fake = new FakeProvider();
    using var music = new MusicService(fake, profile);
    Guid session;
    using (var service = new MusicRequests(music, profile))
    {
        var methods = Register(service);
        session = (await Invoke(methods, "sessions.start", new { text = "Live" })).GetProperty("current").GetProperty("id").GetGuid();
        var settings = new RequestSettings(Enabled: true, QueueLimit: 2, UserLimit: 1, Cooldown: 15, AutoPlay: false);
        await Invoke(methods, "requests.updateSettings", settings);
        object Chat(string command, string platform, string id, string text = "", string[]? allowed = null) =>
            new { command, text, user = new { platform, id, username = "Teste" }, roles = Array.Empty<string>(),
                allowedRoles = allowed ?? ["everyone"], allowedUsers = Array.Empty<string>() };
        foreach (var suspended in new[] { "skip", "pause", "play", "volume", "queue", "cancelmusic",
            "removemusic", "blockmusic", "unblockmusic", "clearqueue", "sr" })
            await Reject(() => Invoke(methods, "requests.chat", Chat(suspended, "twitch", "1")));
        await Reject(() => Invoke(methods, "requests.chat", Chat("addmusic", "twitch", "1",
            "https://youtu.be/CJeGZaKESQs", ["moderator"])));
        await Reject(() => Invoke(methods, "requests.chat", Chat("addmusic", "twitch", "1", "https://fake.test/watch?v=CJeGZaKESQs")));
        await Invoke(methods, "requests.chat", Chat("addmusic", "twitch", "1", "https://youtu.be/CJeGZaKESQs?list=ignored"));
        await Reject(() => Invoke(methods, "requests.chat", Chat("addmusic", "twitch", "1", "https://youtu.be/abcdefghijk")));
        await Reject(() => Invoke(methods, "requests.chat", Chat("addmusic", "kick", "1", "https://www.youtube.com/watch?v=CJeGZaKESQs")));
        await Invoke(methods, "requests.chat", Chat("addmusic", "kick", "1", "https://youtu.be/abcdefghijk"));
        await Reject(() => Invoke(methods, "requests.add", new { text = "https://youtu.be/12345678901" }));
        var list = (await Invoke(methods, "requests.list")).GetProperty("current").GetProperty("requests");
        var first = list[0].GetProperty("id").GetGuid();
        var second = list[1].GetProperty("id").GetGuid();
        Check(list[0].GetProperty("status").GetString() == "pending", "aprovação manual");
        await Invoke(methods, "requests.approve", new { id = first });
        await Invoke(methods, "requests.approve", new { id = second });
        await Invoke(methods, "requests.playNext", new { id = second });
        list = (await Invoke(methods, "requests.list")).GetProperty("current").GetProperty("requests");
        Check(list[0].GetProperty("id").GetGuid() == second, "ordem");
        var originalPlaylist = new MusicPlaylist("PLtest", "Playlist original", "https://music.youtube.com/playlist?list=PLtest");
        fake.Play("zyxwvutsrqp", originalPlaylist);
        await Invoke(methods, "requests.playNow", new { id = first });
        Check(fake.Opened == "CJeGZaKESQs", "navegação por ID");
        Check((await Invoke(methods, "requests.list")).GetProperty("playing").ValueKind == JsonValueKind.Null, "aguarda confirmação");
        fake.Play("CJeGZaKESQs");
        Check((await Invoke(methods, "requests.list")).GetProperty("playing").GetProperty("id").GetGuid() == first, "faixa confirmada");
        fake.End("CJeGZaKESQs"); fake.End("CJeGZaKESQs");
        await Reject(() => Invoke(methods, "requests.chat", Chat("cancelmusic", "kick", "1")));
        await Invoke(methods, "requests.remove", new { id = second });
        await Invoke(methods, "requests.updateSettings", settings with { AutoApprove = true });
        await Invoke(methods, "requests.add", new { text = "https://youtu.be/12345678901" });
        await Invoke(methods, "moderation.blockUser", new { text = "kick:1" });
        await Invoke(methods, "moderation.blockTrack", new { text = "https://youtu.be/abcdefghijk" });
        var history = await Invoke(methods, "history.list", new { id = session });
        Check(history.EnumerateArray().Count(x => x.GetProperty("status").GetString() == "played") == 1, "término único");
    }
    using var recovered = new MusicRequests(music, profile);
    var restored = Register(recovered);
    Check((await Invoke(restored, "sessions.getCurrent")).ValueKind == JsonValueKind.Null, "recuperação explícita");
    var recoveredState = await Invoke(restored, "sessions.recover", new { id = session });
    Check(recoveredState.GetProperty("queueCount").GetInt32() == 1 && recoveredState.GetProperty("blockedUsers").GetArrayLength() == 1 &&
        recoveredState.GetProperty("blockedTracks").GetArrayLength() == 1, "fila e bloqueios persistidos");
    await Invoke(restored, "requests.updateSettings", new RequestSettings(AutoApprove: true, MaxMinutes: 5, NoCurrent: false, AutoPlay: false));
    await Invoke(restored, "requests.add", new { text = "https://youtu.be/CJeGZaKESQs" });
    var waiting = (await Invoke(restored, "requests.list")).GetProperty("current").GetProperty("requests")[1].GetProperty("id").GetGuid();
    await Reject(() => Invoke(restored, "requests.approve", new { id = waiting, durationSeconds = 301 }));
    await Invoke(restored, "requests.reject", new { id = waiting, text = "Duração não verificada" });
    await Invoke(restored, "sessions.end");
}
async Task TestOverlays()
{
    var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    var port = ((IPEndPoint)listener.LocalEndpoint).Port;
    listener.Stop();
    File.WriteAllText(Path.Combine(profile, "overlay-settings.v1.json"), JsonSerializer.Serialize(new OverlaySettings(Port: port), OverlayJson.Options));
    await using var server = new OverlayServer(profile);
    var store = server.MusicProjects;
    var project = store.Create("Música", store.Default(24));
    var originalChat = server.Projects.Create("Chat", server.Projects.Default(24));
    var (token, edit) = store.OpenDraft(project.Id);
    Check(edit.Template.Message == "", "sem message.html na música");
    try { store.UpdateDraft(token, edit.Template with { Layout = "<script>invalid</script>" }, new(), false);
        throw new Exception("Script aceito"); } catch (BridgeException) { }
    var asset = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aA3sAAAAASUVORK5CYII=");
    store.ChangeAsset(token, "pixel.png", asset);
    store.UpdateDraft(token, edit.Template with { Layout = "<p style=\"width: {{progress}}%\">{{title}}</p>" }, new(), true);
    var zip = Path.Combine(profile, "music.zip");
    store.Export(project.Id, zip);
    var imported = store.Import(zip, "Música importada");
    Check(store.Get(imported.Id).Template == store.Get(project.Id).Template, "exportação/importação sem mensagem");
    Check(store.Get(imported.Id).Assets["pixel.png"].SequenceEqual(asset), "asset sobrevive ao ZIP");
    await server.StartAsync();
    var origin = "http://127.0.0.1:" + port;
    using var http = new HttpClient();
    Check((await http.GetAsync(origin + "/overlays/music")).IsSuccessStatusCode, "rota padrão de música");
    Check((await http.GetAsync(origin + "/overlays/chat/" + originalChat.Id.ToString("N"))).IsSuccessStatusCode, "rota de chat existente");
    var musicGallery = origin + "/overlays/music/gallery/" + project.Id.ToString("N");
    var chatGallery = origin + "/overlays/chat/gallery/" + Guid.Empty.ToString("N");
    using var galleryMusic = JsonDocument.Parse(await http.GetStringAsync(musicGallery + "/template.json"));
    using var galleryChat = JsonDocument.Parse(await http.GetStringAsync(chatGallery + "/template.json"));
    Check(galleryMusic.RootElement.GetProperty("template").GetProperty("layout").GetString()?.Contains("{{title}}") == true,
        "prévia de galeria usa o template salvo");
    Check(galleryChat.RootElement.GetProperty("samples").GetArrayLength() > 0, "prévia de chat usa exemplos");
    Check((await http.GetAsync(musicGallery + "/ws")).StatusCode == HttpStatusCode.NotFound, "galeria sem WebSocket ao vivo");
    using var a = new ClientWebSocket();
    using var b = new ClientWebSocket();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    server.PublishMusic(new { title = "Faixa atual", requestedBy = "<texto>", positionMs = 1000 });
    var ws = "ws://127.0.0.1:" + port + "/overlays/music";
    await a.ConnectAsync(new Uri(ws + "/ws"), timeout.Token);
    await b.ConnectAsync(new Uri(ws + "/" + project.Id.ToString("N") + "/ws"), timeout.Token);
    foreach (var client in new[] { a, b })
        Check((await Receive(client, timeout.Token)).GetProperty("state").GetProperty("title").GetString() == "Faixa atual", "snapshot inicial");
    server.SaveMusicSettings(new(DisplaySeconds: 5, Entrance: "up"));
    foreach (var client in new[] { a, b })
        Check((await Receive(client, timeout.Token)).GetProperty("settings").GetProperty("displaySeconds").GetInt32() == 5,
            "tempo de exibição chega às fontes conectadas");
    server.RevealMusic();
    foreach (var client in new[] { a, b })
    {
        var frame = await Receive(client, timeout.Token);
        Check(frame.GetProperty("reveal").GetInt64() == 1 && frame.GetProperty("revealedAtMs").GetInt64() > 0,
            "comando de reaparição chega às fontes conectadas");
    }
    server.NotifyProject("music", project.Id);
    Check((await Receive(b, timeout.Token)).GetProperty("revision").GetInt64() > 0, "template atualizado");
    using var reconnect = new ClientWebSocket();
    await reconnect.ConnectAsync(new Uri(ws + "/ws"), timeout.Token);
    Check((await Receive(reconnect, timeout.Token)).GetProperty("state").GetProperty("positionMs").GetInt32() == 1000, "reconexão");
}

static BridgeMethodRegistry Register(MusicRequests service)
{
    var methods = new BridgeMethodRegistry();
    service.Register(methods);
    return methods;
}
static async Task<JsonElement> Invoke(BridgeMethodRegistry methods, string name, object? input = null)
{
    var result = await methods.InvokeAsync("music." + name, JsonSerializer.SerializeToElement(input ?? new { }, MusicService.Json), default);
    return result is JsonElement element ? element : JsonSerializer.SerializeToElement(result, MusicService.Json);
}
static async Task Reject(Func<Task<JsonElement>> operation)
{
    try { await operation(); } catch (BridgeException) { return; }
    throw new Exception("Operação inválida aceita.");
}
static async Task<JsonElement> Receive(ClientWebSocket socket, CancellationToken token)
{
    var buffer = new byte[8192];
    var length = await socket.ReceiveAsync(buffer.AsMemory(), token);
    using var message = JsonDocument.Parse(buffer.AsMemory(0, length.Count));
    return message.RootElement.Clone();
}
static void Check(bool value, string name) { if (!value) throw new Exception("Falha: " + name); }

sealed class FakeProvider : IMusicProvider
{
    public event Action<MusicState>? Changed;
    public event Action<string>? Error { add { } remove { } }
    public event Action<string>? TrackEnded;
    public event Action? RequestPlayBlocked;
    public MusicState State { get; private set; } = new();
    public int? PreferredVolume { private get; set; }
    public string? Opened { get; private set; }
    public int ClosedRequests { get; private set; }
    public bool AdvancedAfterRequest { get; private set; }
    public bool ReturnToIdle { get; init; }
    public void Idle() { State = new(Status: "ready"); Changed?.Invoke(State); }
    public void Play(string id, MusicPlaylist? playlist = null) {
        State = new(Status: "ready", Track: new(id, "Faixa", "Artista", null, null, null), IsPlaying: true,
            PositionMs: 500, PlayingPlaylist: playlist);
        Changed?.Invoke(State);
    }
    public void End(string id) => TrackEnded?.Invoke(id);
    public Task OpenTrackAsync(string id) { Opened = id; return Task.CompletedTask; }
    public Task CloseRequestAsync(bool advance = false)
    {
        ClosedRequests++; AdvancedAfterRequest = advance;
        if (ReturnToIdle) Idle();
        return Task.CompletedTask;
    }
    public void DenyPlayback() => RequestPlayBlocked?.Invoke();
    public Task InitializeAsync() => Task.CompletedTask;
    public Task ControlAsync(string operation, object? value = null) => Task.CompletedTask;
    public bool IsValidPlaylist(MusicPlaylist playlist) => true;
    public void SetBounds(MusicBounds bounds) { }
    public void Navigate() { }
    public void Reload() { }
    public void OpenInBrowser() { }
    public void Dispose() { }
}

