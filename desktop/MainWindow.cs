using System.Text.Json;
using System.Web;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using StreamBridge.Desktop.Bridge;

namespace StreamBridge.Desktop;

internal sealed class MainWindow : Form
{
    private const string AssetHost = "streambridge.example";
    private static readonly Uri Home = new($"https://{AssetHost}/web/index.html");
    private readonly WebView2 browser = new() { Dock = DockStyle.Fill };
    private readonly CancellationTokenSource closing = new();
    private WebViewBridge? bridge;
    private bool signingIn;

    public MainWindow()
    {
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
            var profile = Path.Combine(Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData), "StreamBridge", "WebView2");
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: profile);
            if (IsDisposed) return;

            await browser.EnsureCoreWebView2Async(environment);
            if (IsDisposed) return;

            var webView = browser.CoreWebView2;
            webView.SetVirtualHostNameToFolderMapping(AssetHost, Path.Combine(AppContext.BaseDirectory, "assets"),
                CoreWebView2HostResourceAccessKind.Deny);
            webView.Settings.AreHostObjectsAllowed = false;
            var methods = new BridgeMethodRegistry();
            var appInfo = new AppInfoHandler(methods);
            appInfo.RegisterMethods();
            var desktopBridge = new WebViewBridge(this, webView, [Home], methods, closing.Token);
            bridge = desktopBridge;
            webView.DOMContentLoaded += async (_, args) =>
                await desktopBridge.PublishAsync("app.ready", appInfo.GetInfo(), args.NavigationId);
            webView.NewWindowRequested += (_, args) => args.Handled = true;
            webView.NavigationStarting += HandleNavigation;
            await webView.AddScriptToExecuteOnDocumentCreatedAsync(
                $"window.streamBridgeTwitchRedirect = {JsonSerializer.Serialize(TwitchCallback.RedirectUri)};");
            if (!IsDisposed) webView.Navigate(Home.AbsoluteUri);
        }
        catch (Exception error)
        {
            if (IsDisposed) return;
            var message = error is WebView2RuntimeNotFoundException
                ? "Instale o Microsoft Edge WebView2 Runtime para abrir o StreamBridge."
                : "Não foi possível abrir o StreamBridge. " + error.Message;
            MessageBox.Show(this, message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
        }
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
        closing.Cancel();
        bridge?.Dispose();
        closing.Dispose();
        base.OnFormClosed(e);
    }
}
