using System.Runtime.InteropServices;
using System.Text.Json;
using StreamBridge.Desktop.Diagnostics;
using Microsoft.Web.WebView2.Core;

namespace StreamBridge.Desktop.Bridge;

internal sealed class WebViewBridge : IDisposable
{
    private const int MaxMessageLength = 64 * 1024;
    private const int MaxEditorMessageLength = 4 * 1024 * 1024;
    private static readonly JsonElement EmptyParameters = JsonSerializer.SerializeToElement(new { });
    private readonly Control owner;
    private readonly CoreWebView2 webView;
    private readonly HashSet<(string Scheme, string Host, int Port, string Path)> trustedPages;
    private readonly BridgeMethodRegistry registry;
    private readonly CancellationToken closing;
    private ulong navigationId;

    public WebViewBridge(Control owner, CoreWebView2 webView, IEnumerable<Uri> trustedPages,
        BridgeMethodRegistry registry, CancellationToken closing)
    {
        this.owner = owner;
        this.webView = webView;
        this.trustedPages = trustedPages.Select(PageKey).ToHashSet();
        this.registry = registry;
        this.closing = closing;
        webView.Settings.IsWebMessageEnabled = true;
        webView.ContentLoading += OnContentLoading;
        webView.WebMessageReceived += OnMessageReceived;
    }

    public bool IsTrustedPage(string source) =>
        Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.UserInfo.Length == 0 &&
        trustedPages.Contains(PageKey(uri));

    // Includes the full origin and the allowed document path. OAuth query parameters do not change either.
    private static (string Scheme, string Host, int Port, string Path) PageKey(Uri uri) =>
        (uri.Scheme, uri.IdnHost, uri.Port, uri.AbsolutePath);

    private void OnContentLoading(object? sender, CoreWebView2ContentLoadingEventArgs args) =>
        navigationId = args.NavigationId;

    private async void OnMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (closing.IsCancellationRequested) return;
        if (!IsTrustedPage(args.Source) || !IsTrustedPage(webView.Source))
        {
            DiagnosticLog.Record(DiagnosticEvent.Bridge_Rejected);
            return;
        }

        var documentId = navigationId;
        var response = await DispatchAsync(args.WebMessageAsJson);
        if (response is not null) await PostAsync(response, documentId);
    }

    public Task PublishAsync(string name, object? data, ulong? documentId = null) =>
        PostAsync(JsonSerializer.Serialize(new { type = "event", @event = name, data }), documentId);

    private async Task<string?> DispatchAsync(string json)
    {
        if (json.Length > MaxEditorMessageLength)
        {
            DiagnosticLog.Record(DiagnosticEvent.Bridge_Rejected);
            return null;
        }

        string? id = null;
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
            var request = document.RootElement;
            if (ReadString(request, "type") != "request") return null;

            id = ReadString(request, "id");
            if (id is null || id.Length is 0 or > 80 ||
                !id.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_'))
                return null;

            var method = ReadString(request, "method");
            if (string.IsNullOrWhiteSpace(method) || method.Length > 100)
                throw new BridgeException("INVALID_REQUEST", "Informe um método válido.");

            if (json.Length > MaxMessageLength && method is not (
                "overlay.chat.editor.validate" or "overlay.chat.editor.save" or
                "overlay.music.editor.validate" or "overlay.music.editor.save"))
                throw new BridgeException("REQUEST_TOO_LARGE", "A solicitação excede o tamanho permitido.");

            var parameters = request.TryGetProperty("params", out var supplied) ? supplied : EmptyParameters;
            if (parameters.ValueKind != JsonValueKind.Object)
                throw new BridgeException("INVALID_PARAMS", "Os parâmetros devem ser um objeto JSON.");

            var result = await registry.InvokeAsync(method, parameters, closing);
            return JsonSerializer.Serialize(new { type = "response", id, success = true, result });
        }
        catch (BridgeException error)
        {
            DiagnosticLog.Record(DiagnosticEvent.Bridge_RequestFailed);
            return ErrorResponse(id, error.Code, error.Message);
        }
        catch (Exception error)
        {
            if (!closing.IsCancellationRequested) DiagnosticLog.Record(DiagnosticEvent.Bridge_RequestFailed, error);
            return closing.IsCancellationRequested || id is null ? null :
                ErrorResponse(id, "INTERNAL_ERROR", "Não foi possível concluir a solicitação.");
        }
    }

    private async Task PostAsync(string json, ulong? documentId)
    {
        try
        {
            await owner.InvokeAsync(() =>
            {
                if ((documentId is null || documentId == navigationId) && IsTrustedPage(webView.Source))
                    webView.PostWebMessageAsJson(json);
            }, closing);
        }
        catch (Exception error) when (error is OperationCanceledException or InvalidOperationException or COMException)
        {
            if (!closing.IsCancellationRequested) DiagnosticLog.Record(DiagnosticEvent.Bridge_SendFailed, error);
        }
    }

    private static string ErrorResponse(string? id, string code, string message) =>
        JsonSerializer.Serialize(new { type = "response", id, success = false, error = new { code, message } });

    private static string? ReadString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var property) &&
        property.ValueKind == JsonValueKind.String ? property.GetString() : null;

    public void Dispose()
    {
        webView.WebMessageReceived -= OnMessageReceived;
        webView.ContentLoading -= OnContentLoading;
    }
}
