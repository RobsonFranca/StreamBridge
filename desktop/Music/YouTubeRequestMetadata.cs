using System.Net.Http;
using System.Text.Json;

namespace StreamBridge.Desktop.Music;

internal static class YouTubeRequestMetadata
{
    private static readonly HttpClient Client = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        MaxResponseContentBufferSize = 32 * 1024,
        Timeout = TimeSpan.FromSeconds(5)
    };
    private static readonly SemaphoreSlim Requests = new(4);

    public static async Task<RequestMetadata?> GetAsync(string id, CancellationToken cancellation)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(6));
        try
        {
            await Requests.WaitAsync(deadline.Token).ConfigureAwait(false);
            try
            {
                var watch = "https://www.youtube.com/watch?v=" + id;
                var endpoint = "https://www.youtube.com/oembed?format=json&url=" + Uri.EscapeDataString(watch);
                using var response = await Client.GetAsync(endpoint, deadline.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) return null;
                using var body = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
                using var json = await JsonDocument.ParseAsync(body, cancellationToken: deadline.Token).ConfigureAwait(false);
                return Read(id, json.RootElement);
            }
            finally { Requests.Release(); }
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException or JsonException)
        {
            return null;
        }
    }

    internal static RequestMetadata? Read(string id, JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || ReadText(root, "type") != "video") return null;
        var image = ReadText(root, "thumbnail_url");
        var title = ReadText(root, "title");
        var uploader = ReadText(root, "author_name");
        var artwork = Uri.TryCreate(image, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
            uri.IsDefaultPort && uri.UserInfo.Length == 0 && uri.Host == "i.ytimg.com" &&
            uri.AbsolutePath.StartsWith("/vi/" + id + "/", StringComparison.Ordinal) ? uri.AbsoluteUri : null;
        return title is null && uploader is null && artwork is null ? null : new(title, uploader, artwork);
    }

    private static string? ReadText(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String &&
        value.GetString()?.Trim() is { Length: > 0 and <= 400 } text ? text : null;
}

