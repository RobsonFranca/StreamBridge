using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace StreamBridge.Desktop.Auth;

internal static class OAuthLoopback
{
    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    internal static async Task<(string Code, string Verifier)> Authorize(OAuthConfiguration config,
        CancellationToken cancellation, Action<Uri>? open = null, bool reauthorize = false)
    {
        var state = Base64Url(RandomNumberGenerator.GetBytes(32));
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var callback = config.Redirect;
        var result = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var expected = Encoding.ASCII.GetBytes(state);
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [] });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server =>
        {
            server.Limits.MaxRequestLineSize = 8192;
            if (callback.Host == "localhost") server.ListenLocalhost(callback.Port);
            else server.Listen(IPAddress.Loopback, callback.Port);
        });
        await using var listener = builder.Build();
        listener.MapGet(callback.AbsolutePath, async context =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            var query = context.Request.Query;
            var supplied = query["state"];
            if (!context.Request.Host.Host.Equals(callback.Host, StringComparison.OrdinalIgnoreCase) ||
                context.Request.Host.Port != callback.Port || supplied.Count != 1 ||
                !CryptographicOperations.FixedTimeEquals(expected, Encoding.UTF8.GetBytes(supplied[0] ?? "")))
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                await context.Response.WriteAsync("Retorno de autenticação inválido.").ConfigureAwait(false);
                return;
            }
            var code = query["code"];
            var value = query.ContainsKey("error") || code.Count != 1 || code[0] is not { Length: > 0 and <= 4096 }
                ? null : code[0];
            if (!result.TrySetResult(value)) { context.Response.StatusCode = 409; return; }
            context.Response.ContentType = "text/html; charset=utf-8";
            await context.Response.WriteAsync("""
                <!doctype html><html lang="pt-BR"><meta charset="utf-8"><title>StreamBridge</title>
                <p>Você já pode retornar ao StreamBridge para ver o resultado da conexão.</p></html>
                """).ConfigureAwait(false);
        });

        try { await listener.StartAsync(cancellation).ConfigureAwait(false); }
        catch (IOException) { throw new OAuthFailure("Não foi possível abrir o callback local. Verifique se a porta configurada está livre."); }
        try
        {
            var parameters = new Dictionary<string, string?>
            {
                ["client_id"] = config.ClientId, ["redirect_uri"] = callback.OriginalString,
                ["response_type"] = "code", ["scope"] = string.Join(' ', config.Scopes), ["state"] = state,
                ["code_challenge"] = challenge, ["code_challenge_method"] = "S256"
            };
            if (!config.IsKick && reauthorize) parameters["force_verify"] = "true";
            var uri = new Uri(Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(config.Host + "/authorize", parameters));
            if (open is not null) open(uri);
            else
            {
                try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose(); }
                catch (System.ComponentModel.Win32Exception)
                { throw new OAuthFailure("Não foi possível abrir o navegador padrão do Windows."); }
            }
            var code = await result.Task.WaitAsync(cancellation).ConfigureAwait(false);
            return (code ?? throw new OAuthFailure("Autorização cancelada ou negada no navegador."), verifier);
        }
        finally
        {
            using var grace = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await listener.StopAsync(grace.Token).ConfigureAwait(false);
        }
    }
}

internal sealed class OAuthFailure(string message) : Exception(message);
