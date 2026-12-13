using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using StreamBridge.Desktop.Bridge;

namespace StreamBridge.Desktop.Music;

internal sealed class YouTubeMusicProvider(Control owner, string profile) : IMusicProvider
{
    private const string Origin = "https://music.youtube.com";
    private static readonly HashSet<string> Operations = [
        "play", "pause", "togglePlayback", "next", "previous", "seek", "setVolume", "setMuted"
    ];
    private WebView2? player;
    private WebView2? requestPlayer;
    private WebView2? ActivePlayer => requestPlayer ?? player;
    private CoreWebView2Environment? environment;
    private string? playerScript;
    private MusicState? originalState;
    private bool resumeOriginal;
    private bool holdingOriginal;
    private bool openingRequest;
    private int requestVersion;
    private string? requestTrack;
    private bool triedRequestPlay;
    private bool requestStarting;
    private Task? initialization;
    private MusicBounds bounds = new();
    private bool disposed;
    private bool failed;
    public MusicState State { get; private set; } = new();
    public int? PreferredVolume { get; set; }
    public event Action<MusicState>? Changed;
    public event Action<string>? Error;
    public event Action<string>? TrackEnded;
    public event Action? RequestPlayBlocked;

    public Task InitializeAsync()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (failed && initialization?.IsCompleted != false)
        {
            player?.Dispose();
            player = null;
            initialization = null;
            failed = false;
        }
        return initialization ??= StartAsync();
    }

    private async Task StartAsync()
    {
        Set(new(Status: "loading"));
        try
        {
            playerScript = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Music", "youtube-music.js"));
            environment = await CoreWebView2Environment.CreateAsync(userDataFolder: Path.Combine(profile, "YouTubeMusic"));
            if (disposed || owner.IsDisposed) return;
            player = await CreateViewAsync();
            player.CoreWebView2.Navigate(Origin + "/");
            ApplyBounds();
        }
        catch (Exception) when (!disposed)
        {
            failed = true;
            player?.Dispose();
            player = null;
            Set(new(Status: "error", Error: "Não foi possível inicializar o WebView2 do YouTube Music."));
        }
        catch (Exception) when (disposed) { }
    }

    private async Task<WebView2> CreateViewAsync()
    {
        var view = new WebView2 { Visible = false, DefaultBackgroundColor = Color.FromArgb(18, 18, 21) };
        try
        {
            owner.Controls.Add(view);
            await view.EnsureCoreWebView2Async(environment);
            ObjectDisposedException.ThrowIf(disposed || view.IsDisposed, this);
            var webView = view.CoreWebView2;
            webView.Settings.AreHostObjectsAllowed = false;
            webView.Settings.IsWebMessageEnabled = true;
            webView.NavigationStarting += (sender, args) => OnNavigationStarting(view, args);
            webView.SourceChanged += (_, _) => {
                if (view != ActivePlayer) return;
                if (Uri.TryCreate(webView.Source, UriKind.Absolute, out var uri) && IsHttps(uri) &&
                    uri.Host == "accounts.google.com")
                {
                    var blocked = uri.AbsolutePath.Contains("deniedsigninrejected", StringComparison.OrdinalIgnoreCase) ||
                        uri.AbsolutePath.Contains("browsernotsupported", StringComparison.OrdinalIgnoreCase);
                    Set(blocked
                        ? new(Status: "sign_in", Error: "O Google bloqueou o login neste player. Use Entrar pelo navegador para acessar sua conta.")
                        : new(Status: "sign_in"));
                }
            };
            webView.NavigationCompleted += async (_, args) => {
                if (view != ActivePlayer) return;
                if (!args.IsSuccess && args.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                    Set(new(Status: "error", Error: "Não foi possível carregar o YouTube Music. Use Atualizar para tentar novamente."));
                if (args.IsSuccess && PreferredVolume is { } volume && IsMusic(webView.Source))
                {
                    try
                    {
                        await webView.ExecuteScriptAsync(
                            $"if (location.origin === '{Origin}') window.streamBridgeYtmControl?.('restoreVolume', {JsonSerializer.Serialize(volume)});");
                    }
                    catch (InvalidOperationException) { }
                    catch (System.Runtime.InteropServices.COMException) { }
                }
            };
            webView.NewWindowRequested += (_, args) => OnNewWindow(view, args);
            webView.WebMessageReceived += (_, args) => OnMessage(view, args);
            webView.PermissionRequested += (_, args) => args.State = CoreWebView2PermissionState.Deny;
            webView.DownloadStarting += (_, args) => { args.Cancel = true; args.Handled = true; };
            webView.ProcessFailed += (_, args) => {
                if (args.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or
                    CoreWebView2ProcessFailedKind.RenderProcessExited)
                {
                    if (view == requestPlayer)
                    {
                        Error?.Invoke("O player do pedido foi encerrado.");
                        Set(new(Status: "error", Error: "O player do pedido foi encerrado."));
                        return;
                    }
                    if (view != ActivePlayer) return;
                    failed = true;
                    ApplyBounds();
                    Set(new(Status: "error", Error: "O player foi encerrado. Clique em Abrir player para reiniciar."));
                }
            };
            await webView.AddScriptToExecuteOnDocumentCreatedAsync(playerScript!);
            ObjectDisposedException.ThrowIf(disposed || view.IsDisposed, this);
            return view;
        }
        catch
        {
            view.Dispose();
            throw;
        }
    }

    private static bool IsHttps(Uri uri) => uri.Scheme == "https" && uri.IsDefaultPort && uri.UserInfo.Length == 0;
    private static bool IsMusic(string source) =>
        Uri.TryCreate(source, UriKind.Absolute, out var uri) && IsHttps(uri) && uri.Host == "music.youtube.com";
    private static bool IsSitePage(Uri uri) => uri.Host is "music.youtube.com" or "accounts.google.com" or
        "consent.youtube.com" or "consent.google.com";

    private void OnNavigationStarting(WebView2 view, CoreWebView2NavigationStartingEventArgs args)
    {
        if (Uri.TryCreate(args.Uri, UriKind.Absolute, out var uri) && IsHttps(uri))
        {
            if (IsSitePage(uri))
            {
                if (view == ActivePlayer && uri.Host == "music.youtube.com") Set(new(Status: "loading"));
                return;
            }
            if (args.IsUserInitiated) OpenExternal(uri);
        }
        args.Cancel = true;
    }

    private void OnNewWindow(WebView2 view, CoreWebView2NewWindowRequestedEventArgs args)
    {
        args.Handled = true;
        if (!args.IsUserInitiated || !Uri.TryCreate(args.Uri, UriKind.Absolute, out var uri) || !IsHttps(uri)) return;
        if (view == ActivePlayer && IsSitePage(uri)) view.CoreWebView2?.Navigate(uri.AbsoluteUri);
        else OpenExternal(uri);
    }

    private void OpenExternal(Uri target)
    {
        try { using var process = Process.Start(new ProcessStartInfo(target.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception) { Error?.Invoke("Não foi possível abrir o navegador padrão."); }
    }

    public void SetBounds(MusicBounds next)
    {
        bounds = next;
        ApplyBounds();
    }

    private void ApplyBounds()
    {
        if (ActivePlayer is not { IsDisposed: false } view) return;
        if (!bounds.Visible || failed)
        {
            if (!failed && view == requestPlayer && requestStarting && State.Error is null)
            {
                // Keep a drawable surface behind the main UI while YouTube initializes a request.
                view.Bounds = owner.ClientRectangle;
                view.SendToBack();
                view.Visible = true;
                return;
            }
            view.Visible = false;
            return;
        }
        var rectangle = Rectangle.Intersect(owner.ClientRectangle, new Rectangle(
            (int)Math.Round(bounds.X * bounds.Scale), (int)Math.Round(bounds.Y * bounds.Scale),
            (int)Math.Round(bounds.Width * bounds.Scale), (int)Math.Round(bounds.Height * bounds.Scale)));
        if (rectangle.Width < 32 || rectangle.Height < 32)
        {
            view.Visible = false;
            return;
        }
        view.Bounds = rectangle;
        view.BringToFront();
        view.Visible = true;
    }

    private CoreWebView2 RequirePlayer() => !failed && ActivePlayer?.CoreWebView2 is { } core ? core :
        throw new BridgeException("MUSIC_NOT_INITIALIZED", "Abra o player do YouTube Music primeiro.");

    public void Navigate() => RequirePlayer().Navigate(Origin + "/");
    public async Task OpenTrackAsync(string id)
    {
        if (SafeId(id, 11) is null || id.Length != 11)
            throw new BridgeException("MUSIC_TRACK_INVALID", "ID de faixa inválido.");
        if (openingRequest || requestPlayer is not null)
            throw new BridgeException("MUSIC_UNAVAILABLE", "Encerre o pedido que está aberto primeiro.");
        var original = RequirePlayer();
        var version = ++requestVersion;
        openingRequest = true;
        originalState = State;
        var wasPlaying = originalState.IsPaused == false;
        try
        {
            if (IsMusic(original.Source) && State.IsConnected)
            {
                var paused = await original.ExecuteScriptAsync(
                    $"location.origin === '{Origin}' && window.streamBridgeYtmControl?.('pauseForRequest')");
                if (paused is not ("\"playing\"" or "\"paused\"" or "\"ended\""))
                    throw new BridgeException("MUSIC_UNAVAILABLE", "Não foi possível pausar a fila atual.");
                var resume = paused == "\"playing\"" || paused == "\"ended\"" && wasPlaying;
                if (version != requestVersion)
                {
                    await ReleaseOriginalAsync(original, resume, PreferredVolume);
                    return;
                }
                holdingOriginal = true;
                resumeOriginal = resume;
                if (paused == "\"ended\"") originalState = originalState with { IsEnded = true };
            }
            var tab = await CreateViewAsync();
            if (version != requestVersion || disposed) { tab.Dispose(); return; }
            requestPlayer = tab;
            requestStarting = true;
            requestTrack = id;
            triedRequestPlay = false;
            player!.Visible = false;
            Set(new(Status: "loading"));
            tab.CoreWebView2.Navigate(Origin + "/watch?v=" + id);
            ApplyBounds();
        }
        catch
        {
            if (version == requestVersion) await CloseRequestAsync();
            throw;
        }
        finally { if (version == requestVersion) openingRequest = false; }
    }

    public async Task CloseRequestAsync(bool advance = false)
    {
        if (requestPlayer is null && !openingRequest) return;
        requestVersion++;
        openingRequest = false;
        var tab = requestPlayer;
        requestPlayer = null;
        requestStarting = false;
        requestTrack = null;
        tab?.Dispose();
        ApplyBounds();
        var original = originalState;
        originalState = null;
        var resume = resumeOriginal;
        resumeOriginal = false;
        var held = holdingOriginal;
        holdingOriginal = false;
        if (original is not null) Set(original with { IsPlaying = false, IsPaused = original.IsPaused.HasValue ? true : null });
        if (!disposed && player?.CoreWebView2 is { } core)
            await ReleaseOriginalAsync(core, held && resume, PreferredVolume, held && advance);
    }

    private static async Task ReleaseOriginalAsync(CoreWebView2 core, bool resume, int? volume, bool advance = false)
    {
        try
        {
            var setVolume = volume is { } saved ? $"window.streamBridgeYtmControl?.('restoreVolume', {JsonSerializer.Serialize(saved)});" : "";
            var action = advance ? "advanceAfterRequest" : "releasePlayback";
            await core.ExecuteScriptAsync($"if (location.origin === '{Origin}') {{ {setVolume} window.streamBridgeYtmControl?.('{action}', {JsonSerializer.Serialize(resume)}); }}");
        }
        catch (InvalidOperationException) { }
        catch (System.Runtime.InteropServices.COMException) { }
    }

    private async Task TryPlayRequestAsync(CoreWebView2 core)
    {
        try
        {
            await core.ExecuteScriptAsync($"if (location.origin === '{Origin}') window.streamBridgeYtmControl?.('play');");
        }
        catch (InvalidOperationException) { }
        catch (System.Runtime.InteropServices.COMException) { }
    }
    public void Reload()
    {
        var core = RequirePlayer();
        if (IsMusic(core.Source)) Set(new(Status: "loading"));
        core.Reload();
    }
    public void OpenInBrowser() => OpenExternal(new(
        "https://accounts.google.com/ServiceLogin?service=youtube&continue=" + Uri.EscapeDataString(Origin + "/")));

    public async Task ControlAsync(string operation, object? value = null)
    {
        var core = RequirePlayer();
        var queueAction = operation is "next" or "previous";
        if (!Operations.Contains(operation) || !IsMusic(core.Source) ||
            (!queueAction && State.Capabilities?.Contains(operation) != true))
            throw new BridgeException("MUSIC_UNSUPPORTED", "Este controle está indisponível no player atual.");
        var parameters = JsonSerializer.Serialize(new object?[] { operation, value });
        string response;
        try
        {
            response = await core.ExecuteScriptAsync(
                $"location.origin === '{Origin}' && window.streamBridgeYtmControl?.(...{parameters}) === true");
        }
        catch (Exception)
        {
            throw new BridgeException("MUSIC_UNAVAILABLE", "Não foi possível enviar o comando ao player.");
        }
        if (response != "true") throw new BridgeException("MUSIC_UNSUPPORTED", "O player não aceitou esse controle.");
    }

    private void OnMessage(WebView2 view, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (disposed || failed || view != ActivePlayer || !IsMusic(args.Source) || !IsMusic(view.CoreWebView2.Source)) return;
        var json = args.WebMessageAsJson;
        if (json.Length > 16_384) return;
        try
        {
            var payload = JsonSerializer.Deserialize<Observation>(json, MusicService.Json);
            if (payload?.Type == "ended" && SafeId(payload.TrackId, 11) is { Length: 11 } ended)
            {
                TrackEnded?.Invoke(ended);
                return;
            }
            if (payload?.Type == "playBlocked")
            {
                if (view == requestPlayer) RequestPlayBlocked?.Invoke();
                Error?.Invoke("O navegador pediu um clique no player original para iniciar a reprodução.");
                return;
            }
            if (payload?.Type != "state" || payload.State is not { } data) return;
            var id = SafeId(data.TrackId, 20);
            var title = SafeText(data.Title);
            var track = title is not null || id is not null ? new MusicTrack(id, title, SafeText(data.Artist),
                SafeText(data.Album), Artwork(data.Artwork), id is null ? null : Origin + "/watch?v=" + id) : null;
            var duration = Milliseconds(data.Duration);
            var position = Milliseconds(data.Position);
            var volume = data.Volume is >= 0 and <= 1 ? (int?)Math.Round(data.Volume.Value * 100) : null;
            var capabilities = data.Capabilities?.Where(op => op is not null && Operations.Contains(op)).Distinct().ToArray() ?? [];
            Set(new(Status: data.Ready ? "ready" : "loading", Track: track,
                DurationMs: duration, PositionMs: position.HasValue && duration.HasValue ? Math.Min(position.Value, duration.Value) : position,
                IsPlaying: data.Paused.HasValue ? !data.Paused.Value && data.Buffering != true : null,
                IsPaused: data.Paused, IsBuffering: data.Buffering, Volume: volume, IsMuted: data.Muted,
                PlaybackRate: data.Rate is > 0 and <= 16 ? data.Rate : null, UpdatedAt: DateTimeOffset.UtcNow,
                OpenedPlaylist: Playlist(data.Opened), PlayingPlaylist: Playlist(data.Playing), Capabilities: capabilities,
                Error: data.MediaError ? "Esta faixa está indisponível no player." : null, AdPlaying: data.AdPlaying, IsEnded: data.Ended));
            if (requestPlayer == view && requestStarting &&
                (State.Error is not null || State.IsPlaying == true && State.PositionMs > 0))
            {
                requestStarting = false;
                ApplyBounds();
            }
            if (requestPlayer == view && !triedRequestPlay && id is not null && id == requestTrack &&
                data.Paused == true && capabilities.Contains("play"))
            {
                triedRequestPlay = true;
                _ = TryPlayRequestAsync(view.CoreWebView2);
            }
        }
        catch (JsonException) { }
    }

    private void Set(MusicState next)
    {
        if (disposed) return;
        State = next with { RequestTabOpen = requestPlayer is not null };
        Changed?.Invoke(State);
    }

    private static string? SafeText(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 400 ? value.Trim() : null;
    private static long? Milliseconds(double? value) => value is >= 0 and <= 864000 ? (long?)(value.Value * 1000) : null;
    private static string? SafeId(string? value, int max) => value is { Length: > 0 } && value.Length <= max &&
        Regex.IsMatch(value, "^[A-Za-z0-9_-]+$") ? value : null;
    private static string? Artwork(string? value) => value is { Length: <= 2048 } &&
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && IsHttps(uri) &&
        (uri.Host is "i.ytimg.com" or "yt3.ggpht.com" || uri.Host.EndsWith(".googleusercontent.com", StringComparison.Ordinal))
        ? uri.AbsoluteUri : null;
    public bool IsValidPlaylist(MusicPlaylist playlist) => PlaylistUrl(playlist.Id) is { } url && playlist.Url == url;
    private static string? PlaylistUrl(string? id) => SafeId(id, 100) is { } valid ? Origin + "/playlist?list=" + valid : null;
    private static MusicPlaylist? Playlist(PlaylistObservation? data) => data is not null && PlaylistUrl(data.Id) is { } url
        ? new(data.Id!, SafeText(data.Name), url) : null;

    private sealed record Observation(string Type, MediaObservation? State, string? TrackId = null);
    private sealed record PlaylistObservation(string? Id, string? Name);
    private sealed record MediaObservation(bool Ready, string? TrackId, string? Title, string? Artist, string? Album,
        string? Artwork, double? Duration, double? Position, bool? Paused, bool? Buffering, double? Volume,
        bool? Muted, double? Rate, PlaylistObservation? Opened, PlaylistObservation? Playing,
        string[]? Capabilities, bool MediaError, bool AdPlaying, bool Ended);

    public void Dispose()
    {
        disposed = true;
        requestPlayer?.Dispose();
        player?.Dispose();
        player = null;
    }
}
