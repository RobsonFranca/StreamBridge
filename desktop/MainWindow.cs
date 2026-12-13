using System.Text.Json;
using System.Web;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using StreamBridge.Desktop.Bridge;
using StreamBridge.Desktop.Diagnostics;
using StreamBridge.Desktop.Music;
using StreamBridge.Desktop.Overlays;
using StreamBridge.Desktop.Rewards;
using StreamBridge.Desktop.Updates;

namespace StreamBridge.Desktop;

internal sealed class MainWindow : Form
{
    private const string AssetHost = "streambridge.example";
    private static readonly Uri Home = new($"https://{AssetHost}/web/index.html");
    private readonly WebView2 browser = new() { Dock = DockStyle.Fill };
    private readonly CancellationTokenSource closing = new();
    private readonly OverlayServer overlays;
    private WebViewBridge? bridge;
    private MusicService? music;
    private MusicRequests? musicRequests;
    private readonly WebUpdater updater;
    private readonly DesktopUpdater desktopUpdater;
    private readonly System.Windows.Forms.Timer trialTimeout = new() { Interval = 15000 };
    private bool signingIn;
    internal bool RestartRequested { get; private set; }

    public MainWindow(OverlayServer overlays, WebUpdater updater, DesktopUpdater desktopUpdater)
    {
        this.overlays = overlays;
        this.updater = updater;
        this.desktopUpdater = desktopUpdater;
        trialTimeout.Tick += (_, _) => RecoverUpdate();
        Text = "StreamBridge";
        ClientSize = new Size(900, 840);
        MinimumSize = new Size(360, 480);
        StartPosition = FormStartPosition.CenterScreen;
        Controls.Add(browser);
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        try
        {
            await overlays.StartAsync();
            if (IsDisposed) return;
            var profile = Path.Combine(Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData), "StreamBridge", "WebView2");
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: profile);
            if (IsDisposed) return;

            await browser.EnsureCoreWebView2Async(environment);
            if (IsDisposed) return;

            var webView = browser.CoreWebView2;
            webView.SetVirtualHostNameToFolderMapping(AssetHost, updater.AssetsPath,
                CoreWebView2HostResourceAccessKind.Deny);
            webView.Settings.AreHostObjectsAllowed = false;
            var methods = new BridgeMethodRegistry();
            var appInfo = new AppInfoHandler(methods, () => updater.HasExternalAssets ? "updated" : "bundled");
            appInfo.RegisterMethods();
            if (DiagnosticLog.Current is { } log)
                new DiagnosticBridge(log, this, updater, overlays, environment.BrowserVersionString).Register(methods);
            webView.ProcessFailed += (_, _) => DiagnosticLog.Record(DiagnosticEvent.App_WebViewFailed);
            WebUpdateBridge.Register(methods, updater, trialTimeout.Stop, () =>
            {
                RestartRequested = true;
                BeginInvoke(Close);
            });
            desktopUpdater.Register(methods, () => BeginInvoke(Close));
            OverlayBridgeMethods.Register(methods, overlays);
            RewardActionBridge.Register(methods, overlays);
            new RewardsService(Path.GetDirectoryName(profile)!).Register(methods);
            music = new MusicService(new YouTubeMusicProvider(this, Path.GetDirectoryName(profile)!), Path.GetDirectoryName(profile)!);
            music.Register(methods);
            musicRequests = new MusicRequests(music, Path.GetDirectoryName(profile)!, YouTubeRequestMetadata.GetAsync);
            musicRequests.Register(methods);
            musicRequests.NowPlayingRequested += overlays.RevealMusic;
            var desktopBridge = new WebViewBridge(this, webView, [Home], methods, closing.Token);
            bridge = desktopBridge;
            music.Event += (name, data) => _ = desktopBridge.PublishAsync(name, JsonSerializer.SerializeToElement(data, MusicService.Json));
            musicRequests.Changed += () => {
                overlays.PublishMusic(musicRequests.Overlay());
                _ = desktopBridge.PublishAsync("music.requests.changed", JsonSerializer.SerializeToElement(new { }));
                _ = desktopBridge.PublishAsync("music.navigationChanged", JsonSerializer.SerializeToElement(musicRequests.NavigationOverrides()));
            };
            music.StateChanged += _ => overlays.PublishMusic(musicRequests.Overlay());
            overlays.PublishMusic(musicRequests.Overlay());
            webView.DOMContentLoaded += async (_, args) =>
                await desktopBridge.PublishAsync("app.ready", appInfo.GetInfo(), args.NavigationId);
            webView.NewWindowRequested += (_, args) => args.Handled = true;
            webView.NavigationStarting += HandleNavigation;
            await webView.AddScriptToExecuteOnDocumentCreatedAsync(
                $"window.streamBridgeTwitchRedirect = {JsonSerializer.Serialize(TwitchCallback.RedirectUri)};");
            if (IsDisposed) return;
            // The virtual origin stays stable for localStorage and the bridge across versions.
            if (updater.NeedsFreshAssets)
                await webView.CallDevToolsProtocolMethodAsync("Network.setCacheDisabled", """{"cacheDisabled":true}""");
            if (IsDisposed) return;
            webView.NavigationCompleted += (_, args) =>
            {
                if (args.IsSuccess) DiagnosticLog.Record(DiagnosticEvent.App_Ready);
                else
                {
                    DiagnosticLog.Record(DiagnosticEvent.App_WebViewFailed);
                    RecoverUpdate();
                }
            };
            if (updater.IsTrial) trialTimeout.Start();
            webView.Navigate(Home.AbsoluteUri);
        }
        catch (Exception error)
        {
            if (IsDisposed) return;
            DiagnosticLog.Record(DiagnosticEvent.App_StartupFailed, error);
            var message = error is WebView2RuntimeNotFoundException
                ? "Instale o Microsoft Edge WebView2 Runtime para abrir o StreamBridge."
                : "Não foi possível abrir o StreamBridge. " + error.Message;
            MessageBox.Show(this, message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
        }
    }

    private void RecoverUpdate()
    {
        if (!updater.IsTrial || IsDisposed) return;
        trialTimeout.Stop();
        updater.Recover();
        var webView = browser.CoreWebView2;
        webView.ClearVirtualHostNameToFolderMapping(AssetHost);
        webView.SetVirtualHostNameToFolderMapping(AssetHost, updater.AssetsPath,
            CoreWebView2HostResourceAccessKind.Deny);
        webView.Navigate(Home.AbsoluteUri);
    }

    private async void HandleNavigation(object? sender, CoreWebView2NavigationStartingEventArgs args)
    {
        if (Uri.TryCreate(args.Uri, UriKind.Absolute, out var target) &&
            target.Scheme == Home.Scheme && target.Authority == Home.Authority &&
            target.AbsolutePath == Home.AbsolutePath) return;

        args.Cancel = true;
        if (signingIn || target is null || target.Scheme != "https" ||
            target.Authority != "id.twitch.tv" || target.AbsolutePath != "/oauth2/authorize") return;

        var query = HttpUtility.ParseQueryString(target.Query);
        var state = query["state"];
        if (string.IsNullOrEmpty(state) || query["redirect_uri"] != TwitchCallback.RedirectUri) return;

        signingIn = true;
        string callbackQuery;
        try
        {
            callbackQuery = await TwitchCallback.ReceiveAsync(target, state, closing.Token);
        }
        catch (Exception)
        {
            callbackQuery = "?error=desktop_login_failed&state=" + Uri.EscapeDataString(state);
        }
        finally
        {
            signingIn = false;
        }

        if (!IsDisposed && !closing.IsCancellationRequested)
        {
            browser.CoreWebView2.Navigate(Home.AbsoluteUri + callbackQuery);
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        trialTimeout.Dispose();
        closing.Cancel();
        musicRequests?.Dispose();
        music?.Dispose();
        bridge?.Dispose();
        closing.Dispose();
        base.OnFormClosed(e);
    }
}
