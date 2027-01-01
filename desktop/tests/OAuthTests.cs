using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using StreamBridge.Desktop.Auth;
using StreamBridge.Desktop.Bridge;

internal static class OAuthTests
{
    private static void Check(bool ok, string step)
    {
        if (!ok) throw new Exception(step);
    }

    private sealed class Api : HttpMessageHandler
    {
        internal string? Challenge;
        internal int Calls;
        internal int Status = 200;
        internal bool Rotate = true;
        internal TaskCompletionSource? Block;
        internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!;
            if (uri.Host == "api.kick.com")
            {
                Check(request.Headers.Authorization?.Scheme == "Bearer", "API bearer");
                return new(HttpStatusCode.OK) { Content = new StringContent("""
                    {"data":[{"user_id":7,"name":"Tester","broadcaster_user_id":7,"slug":"tester"}]}
                    """) };
            }
            Check(request.Method == HttpMethod.Post && request.Content?.Headers.ContentType?.MediaType ==
                "application/x-www-form-urlencoded", "POST form");
            var fields = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(ct));
            if (uri.AbsoluteUri == "https://id.twitch.tv/oauth2/token")
                Check(fields.Count == 5 && fields["client_id"] == OAuthConfiguration.Twitch.ClientId &&
                    fields["redirect_uri"] == OAuthConfiguration.Twitch.Redirect.AbsoluteUri, "Twitch PKCE");
            else
            {
                Check(uri.AbsoluteUri == "https://streambridge-auth.robsonfmachado8.workers.dev/token", "Worker URL");
                if (fields["grant_type"] == "authorization_code")
                {
                    var verifier = fields["code_verifier"].ToString();
                    Check(fields.Count == 3 && fields["code"] == "sample" && verifier.Length == 43 &&
                        WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))) == Challenge, "PKCE");
                }
                else Check(fields.Count == 2 && fields["grant_type"] == "refresh_token" &&
                    fields["refresh_token"] == "original", "refresh form");
            }
            Calls++;
            Started.TrySetResult();
            if (Block != null) await Block.Task.WaitAsync(ct);
            var result = new HttpResponseMessage((HttpStatusCode)Status);
            if (Status == 429) result.Headers.RetryAfter = new(TimeSpan.FromMinutes(2));
            result.Content = new StringContent(Rotate ? """
                {"access_token":"sample-access","refresh_token":"rotated","token_type":"Bearer","expires_in":3600,
                 "scope":"user:read channel:read channel:rewards:read"}
                """ : """
                {"access_token":"sample-access","token_type":"bearer","expires_in":3600}
                """);
            return result;
        }
    }

    internal static async Task Run(string? publish)
    {
        var profile = Directory.CreateTempSubdirectory("sb-auth-").FullName;
        try
        {
            if (publish != null)
            {
                Check(!Directory.EnumerateFiles(publish, ".env*", SearchOption.AllDirectories).Any(), "No env files");
                var assembly = Assembly.LoadFrom(Path.GetFullPath(Path.Combine(publish, "StreamBridge.Desktop.dll")));
                var instance = Activator.CreateInstance(assembly.GetType(typeof(OAuthSessions).FullName!)!,
                    BindingFlags.NonPublic | BindingFlags.Instance, null, [profile, null, null], null)!;
                var registry = Activator.CreateInstance(assembly.GetType(typeof(BridgeMethodRegistry).FullName!)!, true)!;
                instance.GetType().GetMethod("Register", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(instance, [registry]);
                var pending = (ValueTask<object?>)registry.GetType().GetMethod("InvokeAsync")!.Invoke(registry,
                    ["auth.status", JsonSerializer.SerializeToElement(new {}), CancellationToken.None])!;
                var view = (JsonElement)(await pending)!;
                foreach (var name in new[] { "kick", "twitch" })
                    Check(view.GetProperty(name).GetProperty("state").GetString() == "disconnected", "Clean publish " + name);
                Console.WriteLine("Published assembly: clean profile OK");
            }
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            var api = new Api();
            using var http = new HttpClient(api);
            using var local = new HttpClient(new HttpClientHandler { UseProxy = false });
            var vault = new OAuthVault(profile, "kick");
            var bridge = new BridgeMethodRegistry();
            var kick = OAuthConfiguration.Kick;
            async Task<JsonElement> Invoke(string method) => (JsonElement)(await bridge.InvokeAsync("auth." + method,
                method == "status" ? JsonSerializer.SerializeToElement(new {}) :
                    JsonSerializer.SerializeToElement(new { platform = "kick" }), stop.Token))!;
            async Task<string?> State() => (await Invoke("status")).GetProperty("kick").GetProperty("state").GetString();

            var opened = new TaskCompletionSource<Uri>(TaskCreationOptions.RunContinuationsAsynchronously);
            new OAuthSessions(profile, http, url => opened.SetResult(url)).Register(bridge);
            var connect = Invoke("connect");
            var url = await opened.Task.WaitAsync(stop.Token);
            var query = QueryHelpers.ParseQuery(url.Query);
            Check(url.GetLeftPart(UriPartial.Path) == "https://id.kick.com/oauth/authorize" &&
                query["code_challenge_method"] == "S256" && query["state"].ToString().Length == 43 &&
                query["redirect_uri"] == kick.Redirect.AbsoluteUri &&
                query["scope"] == "user:read channel:read channel:rewards:read", "authorize");
            api.Challenge = query["code_challenge"];
            Check((await local.GetAsync(kick.Redirect + "?state=bad&code=sample")).StatusCode == HttpStatusCode.BadRequest,
                "state rejection");
            (await local.GetAsync(kick.Redirect + "?state=" + query["state"] + "&code=sample")).EnsureSuccessStatusCode();
            var result = await connect;
            Check(await State() == "connected" && !result.ToString().Contains("sample-access") &&
                !result.ToString().Contains("rotated") && vault.Read()?.RefreshToken == "rotated", "DPAPI + bridge");
            Check(File.ReadAllBytes(Path.Combine(profile, "oauth", "kick.dpapi")).AsSpan().IndexOf("sample-access"u8) < 0, "encrypted");
            using (var restart = CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
            {
                var restored = new OAuthSessions(profile, http);
                bridge = new();
                restored.Register(bridge);
                var task = restored.Run(restart.Token);
                Check(await State() == "connected" && api.Calls == 1, "restore without refresh");
                restart.Cancel();
                await task;
            }
            using (var cancel = new CancellationTokenSource())
            {
                try
                {
                    await OAuthLoopback.Authorize(kick, cancel.Token, _ => cancel.Cancel());
                    throw new Exception("cancel ignored");
                }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            }
            using (var timeout = new CancellationTokenSource())
            {
                var listening = false;
                try
                {
                    await OAuthLoopback.Authorize(kick, timeout.Token, _ =>
                    {
                        listening = true;
                        timeout.CancelAfter(100);
                    });
                    throw new Exception("timeout ignored");
                }
                catch (OperationCanceledException) when (listening && timeout.IsCancellationRequested) { }
            }
            await new OAuthProvider(OAuthConfiguration.Twitch, http).Exchange("sample", "verifier", stop.Token);
            var original = vault.Read()! with { RefreshToken = "original", ExpiresAt = DateTimeOffset.UtcNow };
            api.Rotate = false;
            Check((await new OAuthProvider(kick, http).Refresh(original, stop.Token)).RefreshToken == "original", "fallback");
            foreach (var status in new[] { 400, 429, 500, 502, 503, 200 })
            {
                vault.Write(original);
                var fake = new Api { Status = status };
                using var client = new HttpClient(fake);
                using var end = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                var sessions = new OAuthSessions(profile, client);
                bridge = new();
                sessions.Register(bridge);
                var run = sessions.Run(end.Token);
                await sessions.TokenFor("kick", stop.Token);
                Check(fake.Calls == 1 && await State() == (status == 400 ? "expired" : status == 200 ? "connected" : "unavailable"),
                    "restore and backoff " + status);
                Check(vault.Read()?.RefreshToken == (status == 400 ? null : status == 200 ? "rotated" : "original"), "storage");
                if (status == 429) Check((await Invoke("connect")).ToString().Contains("Aguarde"), "Retry-After");
                end.Cancel();
                await run;
            }
            vault.Write(original);
            var race = new Api { Block = new(TaskCreationOptions.RunContinuationsAsynchronously) };
            using var racingClient = new HttpClient(race);
            var racing = new OAuthSessions(profile, racingClient);
            bridge = new();
            racing.Register(bridge);
            var maintenance = racing.Run(stop.Token);
            await race.Started.Task.WaitAsync(stop.Token);
            await racing.TokenFor("kick", stop.Token);
            var logout = Invoke("disconnect");
            race.Block.SetResult();
            await logout;
            Check(await State() == "disconnected" && vault.Read() == null && race.Calls == 1, "logout wins refresh");
            stop.Cancel();
            await maintenance;
            Console.WriteLine("OAuth loopback, PKCE, DPAPI, Worker, Twitch, retry, rotation and logout OK");
        }
        finally { Directory.Delete(profile, true); }
    }
}
