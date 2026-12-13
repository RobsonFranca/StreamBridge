using System.IO.Compression;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using System.Security.Cryptography;
using System.Text.Json;
using StreamBridge.Desktop.Updates;

internal static class WebUpdateTests
{
    private const string Original = "0.1.0-beta.1";
    private const string Next = "0.1.0-beta.2";

    internal static async Task RunAsync(string[] args)
    {
        var root = args.Length == 2 ? Path.GetFullPath(args[0]) :
            Path.Combine(Path.GetTempPath(), $"streambridge-update-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            using var key = RSA.Create(2048);
            var publicKey = key.ExportSubjectPublicKeyInfoPem();
            var bundled = Path.Combine(root, "bundled");
            var profile = Path.Combine(root, "profile");
            Directory.CreateDirectory(Path.Combine(bundled, "web"));
            File.WriteAllBytes(Path.Combine(bundled, "web", "version.json"), Metadata(Original, Original, 1));
            Directory.CreateDirectory(profile);
            var userFile = Path.Combine(profile, "preferences.json");
            File.WriteAllText(userFile, "existing user data");

            using var server = new LocalServer();
            using var http = new HttpClient(new LocalTransport(server.Url));
            WebUpdater Open(string? trustedKey = null)
            {
                var updater = new WebUpdater(profile, bundled, trustedKey ?? publicKey, Original, 1, http);
                updater.Start();
                return updater;
            }

            var fixture = args.Length == 2 ? Path.GetFullPath(args[1]) : null;
            using (var updater = Open())
            {
                server.Releases = [("0.1.0-beta.99", false), (Next, true)];
                server.Files = Release(key, Next, fixture: fixture);
                await updater.CheckAsync(default);
                Expect(View(updater, "available").GetString() == Next, "Discovers public prereleases");
                await updater.DownloadAsync(default);
                Expect(updater.HasPending && updater.AssetsPath == bundled, "Stage without applying");
            }
            if (fixture is not null)
            {
                File.WriteAllText(Path.Combine(root, "public.pem"), publicKey);
                Console.WriteLine("WebView2 fixture staged with a disposable key.");
                return;
            }

            using (var trial = Open())
            {
                Expect(trial.IsTrial && trial.InstalledVersion == Next, "Pending starts on the next launch");
                Expect(File.Exists(Path.Combine(trial.AssetsPath, "shared", "events.js")), "Shared assets applied");
                Expect(!trial.Confirm(Original), "Confirmation requires the active version");
            }
            using (var recovered = Open())
            {
                Expect(recovered.InstalledVersion == Original && !recovered.IsTrial, "Interrupted trial recovered");
                await recovered.CheckAsync(default);
                await recovered.DownloadAsync(default);
            }
            using (var applied = Open())
            {
                Expect(applied.Confirm(Next) && !applied.IsTrial, "Successful startup confirms");
                applied.SetAutomatic(true);
                const string tooNew = "0.1.0-beta.10";
                const string compatible = "0.1.0-beta.3";
                server.Releases = [(compatible, true), (tooNew, true)];
                server.Files = Release(key, compatible);
                foreach (var (name, content) in Release(key, tooNew, protocol: 2))
                    server.Files[$"{tooNew}/{name}"] = content;
                await applied.CheckAsync(default);
                Expect(View(applied, "available").GetString() == compatible, "Select newest compatible beta");
                await applied.DownloadAsync(default);
            }
            using (var applied = Open())
            {
                Expect(applied.Confirm("0.1.0-beta.3"), "Apply second external version");
                applied.Restore();
                Expect(applied.HasPending && applied.InstalledVersion == "0.1.0-beta.3", "Restore waits next launch");
            }
            using (var restored = Open())
            {
                Expect(restored.InstalledVersion == Next && restored.Confirm(Next), "Rollback to previous external version");
                Expect(restored.TakeAutomaticCheck() && !restored.TakeAutomaticCheck(), "Persist automatic preference");
                Expect(File.ReadAllText(userFile) == "existing user data", "User data preserved");

                const string rejected = "0.1.0-beta.4";
                server.Releases = [(rejected, true)];
                server.Files = Release(key, rejected, minimum: "0.1.0-beta.9");
                await restored.CheckAsync(default);
                Expect(View(restored, "available").ValueKind == JsonValueKind.Null, "Reject incompatible minimum");
                server.Files = Release(key, rejected, protocol: 2);
                await restored.CheckAsync(default);
                Expect(View(restored, "available").ValueKind == JsonValueKind.Null, "Reject incompatible protocol");

                server.Files = Release(key, rejected);
                server.Files["manifest.sig"][0] ^= 1;
                await restored.CheckAsync(default);
                Expect(View(restored, "available").ValueKind == JsonValueKind.Null, "Reject forged signature");

                server.Files = Release(key, rejected);
                await restored.CheckAsync(default);
                server.Files[$"web-{rejected}.zip"][20] ^= 1;
                await restored.DownloadAsync(default);
                Expect(!restored.HasPending, "Reject modified ZIP");

                foreach (var path in new[] { "web/../../preferences.json", "web/Case.js", "web/CON.js" })
                {
                    server.Files = Release(key, rejected, unsafePath: path);
                    await restored.CheckAsync(default);
                    await restored.DownloadAsync(default);
                    Expect(!restored.HasPending && File.ReadAllText(userFile) == "existing user data", "Reject unsafe archive");
                }

                await server.StopAsync();
                await restored.CheckAsync(default);
                Expect(restored.InstalledVersion == Next && !restored.HasPending, "Works offline");
                Expect(View(restored, "status").GetString()!.Contains("online"), "Offline status");
            }
            using (var offline = Open())
                Expect(offline.AssetsPath != bundled && offline.InstalledVersion == Next, "Offline startup");

            Console.WriteLine("Web updates passed: prerelease, signatures, compatibility, paths, staging, rollback, offline, user data.");
        }
        finally { if (args.Length != 2) Directory.Delete(root, recursive: true); }
    }

    private static JsonElement View(WebUpdater updater, string property) =>
        JsonSerializer.SerializeToElement(updater.View()).GetProperty(property);

    private static void Expect(bool passed, string description)
    {
        if (!passed) throw new InvalidOperationException(description);
    }

    private static byte[] Metadata(string version, string minimum, int protocol) =>
        JsonSerializer.SerializeToUtf8Bytes(new { version, minimumDesktopVersion = minimum, protocolVersion = protocol });

    private static Dictionary<string, byte[]> Release(RSA key, string version, string minimum = Original,
        int protocol = 1, string? unsafePath = null, string? fixture = null)
    {
        var tag = $"web-{version}";
        var packageName = $"{tag}.zip";
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, byte[] content)
            {
                var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
                entry.ExternalAttributes = unchecked((int)0x81a40000);
                using var data = entry.Open();
                data.Write(content);
            }
            if (fixture is null)
            {
                Add("web/index.html", "<html>Fixture</html>"u8.ToArray());
                Add("shared/events.js", []);
                Add("shared/kick.js", []);
                Add("shared/twitch.js", []);
            }
            else
            {
                foreach (var name in File.ReadAllLines(Path.Combine(fixture, "distribution", "web-files.txt")))
                    if (name != "web/version.json") Add(name, File.ReadAllBytes(Path.Combine(fixture, name)));
            }
            Add("web/version.json", Metadata(version, minimum, protocol));
            if (unsafePath == "web/Case.js") Add("web/case.js", []);
            if (unsafePath is not null) Add(unsafePath, []);
        }
        var bytes = stream.ToArray();
        var manifest = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schemaVersion = 1, product = "StreamBridge", component = "web", channel = "beta",
            version, minimumDesktopVersion = minimum, protocolVersion = protocol,
            packageUrl = $"{WebUpdatePackage.ReleaseRoot}{tag}/{packageName}",
            sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)), sizeBytes = bytes.Length,
            publishedAt = "2026-01-01T00:00:00Z", notes = "Local signed fixture."
        });
        return new()
        {
            ["manifest.json"] = manifest,
            ["manifest.sig"] = key.SignData(manifest, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1),
            [packageName] = bytes
        };
    }

    private sealed class LocalTransport(string url) : DelegatingHandler(new HttpClientHandler())
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            if (request.RequestUri!.Scheme != "https" || request.RequestUri.Host is not ("api.github.com" or "github.com"))
                throw new InvalidOperationException("Unexpected request destination.");
            request.RequestUri = new Uri(url + request.RequestUri.PathAndQuery);
            return base.SendAsync(request, cancellation);
        }
    }

    private sealed class LocalServer : IDisposable
    {
        private readonly WebApplication app;
        internal string Url => app.Urls.Single();
        internal (string Version, bool Prerelease)[] Releases { get; set; } = [];
        internal Dictionary<string, byte[]> Files { get; set; } = new();

        internal LocalServer()
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
            app = builder.Build();
            app.MapGet("/repos/RobsonFranca/StreamBridge/releases", () =>
                Releases.Select(item => new { tag_name = $"web-{item.Version}", prerelease = item.Prerelease, draft = false }));
            app.MapGet("/RobsonFranca/StreamBridge/releases/download/{tag}/{name}", (string tag, string name) =>
                Files.TryGetValue($"{tag[4..]}/{name}", out var body) || Files.TryGetValue(name, out body)
                    ? Results.Bytes(body) : Results.NotFound());
            app.StartAsync().GetAwaiter().GetResult();
        }

        internal Task StopAsync() => app.StopAsync();
        public void Dispose() => app.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}
