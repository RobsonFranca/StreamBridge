using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace StreamBridge.Desktop.Overlays;

internal static class RewardOverlayRoutes
{
    private const string Root = "/overlays/rewards";
    private const string Scripts = """<script defer src="/overlays/chat-template.js"></script><script defer src="/overlays/rewards/runtime.js"></script>""";
    private const string HtmlStart = """
        <!doctype html><html lang="pt-BR"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
        <style>
        html,body{margin:0;width:100%;height:100%;overflow:hidden;background:transparent}main{position:absolute;inset:0}
        iframe{position:absolute;border:0;background:transparent;pointer-events:none}
        </style>
        """;

    internal static void Map(WebApplication app, RewardActions actions, string directory, string origin)
    {
        app.MapGet(Root, (HttpContext context) =>
        {
            Headers(context, origin, false, false);
            return Results.Text(HtmlStart + Scripts + "</head><body><main></main></body></html>", "text/html; charset=utf-8");
        });
        app.MapGet(Root + "/runtime.js", () => Results.File(Path.Combine(directory, "rewards.js"), "text/javascript; charset=utf-8"));
        app.MapGet(Root + "/ws", (HttpContext context) => Stream(context, actions, app.Lifetime.ApplicationStopping));
        app.MapGet(Root + "/action/{run:guid}", (HttpContext context, Guid run) =>
        {
            if (actions.GetRun(run) is not { } item) return Results.NotFound();
            var basePath = $"{Root}/action/{run:D}/";
            if (!context.Request.Path.Value!.EndsWith('/')) return Results.Redirect(basePath);
            Headers(context, origin, true, item.Preview, basePath);
            var html = HtmlStart + """<link rel="stylesheet" href="style.css">""" + Scripts +
                """</head><body data-action="true"><main></main></body></html>""";
            return Results.Text(html, "text/html; charset=utf-8");
        });
        app.MapGet(Root + "/action/{run:guid}/frame.json", (Guid run) =>
            actions.GetRun(run) is { } item ? Results.Json(new
            {
                item.Name, item.Effect, item.Test, item.Started, item.Preview, item.AudioOnly, item.Muted,
                user = item.Event.User, reward = item.Event.Reward, platform = item.Event.Key.Platform,
                cost = item.Event.Cost, userInput = item.Event.UserInput, volume = actions.GlobalVolume
            }, OverlayJson.Options) : Results.NotFound());
        app.MapGet(Root + "/action/{run:guid}/style.css", (Guid run) =>
            actions.GetRun(run) is { } item ? Results.Text(item.Effect.Text is null ? item.Effect.Css : "", "text/css; charset=utf-8") : Results.NotFound());
        app.MapGet(Root + "/action/{run:guid}/assets/{name}", (HttpContext context, Guid run, string name) =>
        {
            if (actions.AssetForRun(run, name) is not { } asset) return Results.NotFound();
            context.Response.Headers.ContentSecurityPolicy = "sandbox; default-src 'none'; style-src 'unsafe-inline'";
            return Results.File(asset.File, asset.Mime, enableRangeProcessing: true);
        });
    }

    private static void Headers(HttpContext context, string origin, bool action, bool preview, string? basePath = null)
    {
        var prefix = origin + basePath;
        var ancestors = action ? preview ? "https://streambridge.example" : origin : "'none'";
        context.Response.Headers.ContentSecurityPolicy =
            $"default-src 'none'; script-src {origin}/overlays/chat-template.js {origin}{Root}/runtime.js; " +
            (action ? $"style-src 'unsafe-inline' {prefix}style.css {prefix}assets/; " +
                $"img-src {prefix}assets/ data:; font-src {prefix}assets/ data:; media-src {prefix}assets/; " +
                $"connect-src {prefix}frame.json; " :
                $"style-src 'unsafe-inline'; frame-src {origin}{Root}/action/; connect-src {origin}{Root}/ws ws://{new Uri(origin).Authority}{Root}/ws; ") +
            $"frame-ancestors {ancestors}; base-uri 'none'; form-action 'none'; object-src 'none'";
    }

    private static async Task Stream(HttpContext context, RewardActions actions, CancellationToken stopping)
    {
        if (!context.WebSockets.IsWebSocketRequest) { context.Response.StatusCode = 400; return; }
        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, stopping);
        var token = lifetime.Token;
        async Task WatchClose()
        {
            var buffer = new byte[128];
            try
            {
                while (!token.IsCancellationRequested)
                {
                    var received = await socket.ReceiveAsync(buffer.AsMemory(), token);
                    if (received.MessageType == WebSocketMessageType.Close) break;
                }
            }
            catch (Exception error) when (error is WebSocketException or OperationCanceledException) { }
            finally { lifetime.Cancel(); }
        }
        actions.Connect(1);
        var watching = WatchClose();
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(120));
            long previous = -1;
            do
            {
                var frame = actions.Frame(out var revision);
                if (revision == previous) continue;
                var bytes = JsonSerializer.SerializeToUtf8Bytes(frame, OverlayJson.Options);
                await socket.SendAsync(bytes.AsMemory(), WebSocketMessageType.Text, true, token);
                previous = revision;
            } while (await timer.WaitForNextTickAsync(token));
        }
        catch (Exception error) when (error is WebSocketException or OperationCanceledException or IOException) { }
        finally
        {
            lifetime.Cancel();
            await watching;
            actions.Connect(-1);
        }
    }
}
