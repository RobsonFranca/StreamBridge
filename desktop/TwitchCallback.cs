using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace StreamBridge.Desktop;

internal static class TwitchCallback
{
    private const int Port = 17653;
    private const string CallbackPath = "/twitch/callback";
    public const string RedirectUri = "http://localhost:17653" + CallbackPath;

    public static async Task<string> ReceiveAsync(Uri authorize, string state, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server => server.ListenLocalhost(Port));
        await using var server = builder.Build();
        var callback = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        server.MapGet(CallbackPath, async (HttpContext context) =>
        {
            var request = context.Request;
            if (request.Host.Host != "localhost" || request.Host.Port != Port ||
                request.Query["state"].Count != 1 || request.Query["state"][0] != state ||
                (!request.Query.ContainsKey("code") && !request.Query.ContainsKey("error")))
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            context.Response.ContentType = "text/plain; charset=utf-8";
            await context.Response.WriteAsync("Volte ao StreamBridge para continuar. Pode fechar esta aba.");
            await context.Response.CompleteAsync();
            callback.TrySetResult(request.QueryString.Value!);
        });

        await server.StartAsync(timeout.Token);
        try
        {
            Process.Start(new ProcessStartInfo(authorize.AbsoluteUri) { UseShellExecute = true })?.Dispose();
            return await callback.Task.WaitAsync(timeout.Token);
        }
        finally
        {
            await server.StopAsync();
        }
    }
}
