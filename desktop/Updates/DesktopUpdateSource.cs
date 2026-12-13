using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Velopack;
using Velopack.Logging;
using Velopack.Sources;

namespace StreamBridge.Desktop.Updates;

internal sealed class DesktopUpdateSource(HttpClient http, string? publicKey) : IUpdateSource
{
    internal const string Channel = "desktop-beta";
    internal const string PackageId = "StreamBridgeDesktop";
    internal const string FeedName = "releases." + Channel + ".json";
    private static readonly long MaxPackage = 300 * 1024 * 1024;

    internal sealed record SignedFeed(byte[] Content, byte[] Signature);
    internal SignedFeed? SelectedFeed { get; private set; }

    internal VelopackAsset Authenticate(SignedFeed feed, string? tag = null)
    {
        if (publicKey is null) throw new InvalidDataException("Chave oficial indisponível.");
        WebUpdatePackage.VerifySignature(feed.Content, feed.Signature, publicKey);
        var asset = VelopackAssetFeed.FromJson(Encoding.UTF8.GetString(feed.Content)).Assets.Single();
        var version = asset.Version.ToString();
        if (asset.PackageId != PackageId || asset.Type != VelopackAssetType.Full ||
            !WebUpdatePackage.IsBeta(version) || (tag is not null && tag != $"desktop-{version}") ||
            asset.FileName != $"{PackageId}-{version}-{Channel}-full.nupkg" ||
            asset.Size <= 0 || asset.Size > MaxPackage ||
            asset.SHA256 is not { Length: 64 } || !asset.SHA256.All(Uri.IsHexDigit))
            throw new InvalidDataException("Pacote Desktop incompatível com o canal beta.");
        return asset;
    }

    public async Task<VelopackAssetFeed> GetReleaseFeed(IVelopackLogger logger, string? appId,
        string channel, Guid? stagingId = null, VelopackAsset? latestLocalRelease = null)
    {
        SelectedFeed = null;
        if (channel != Channel || appId != PackageId || publicKey is null)
            return new VelopackAssetFeed();

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var tags = new HashSet<string>(StringComparer.Ordinal);
        for (var page = 1; page <= 10; page++)
        {
            var content = await Read($"{WebUpdater.ApiUrl}?per_page=100&page={page}", 8 * 1024 * 1024, timeout.Token);
            using var releases = JsonDocument.Parse(content);
            foreach (var release in releases.RootElement.EnumerateArray())
            {
                if (release.GetProperty("draft").GetBoolean() || !release.GetProperty("prerelease").GetBoolean())
                    continue;
                var tag = release.GetProperty("tag_name").GetString();
                if (tag is not null && tag.StartsWith("desktop-", StringComparison.Ordinal) &&
                    TryBeta(tag[8..])) tags.Add(tag);
            }
            if (releases.RootElement.GetArrayLength() < 100) break;
        }

        var ordered = tags.OrderByDescending(tag => tag[8..], Comparer<string>.Create(WebUpdatePackage.Compare));
        foreach (var tag in ordered)
        {
            var prefix = $"{WebUpdatePackage.ReleaseRoot}{tag}/{FeedName}";
            try
            {
                var feed = new SignedFeed(await Read(prefix, 64 * 1024, timeout.Token),
                    await Read(prefix + ".sig", 2048, timeout.Token));
                var asset = Authenticate(feed, tag);
                SelectedFeed = feed;
                return new VelopackAssetFeed { Assets = [asset] };
            }
            catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.NotFound)
            {
                // Older pre-releases without a signed Desktop feed can be skipped.
            }
        }
        return new VelopackAssetFeed();
    }

    public async Task DownloadReleaseEntry(IVelopackLogger logger, VelopackAsset asset, string localFile,
        Action<int> progress, CancellationToken cancelToken)
    {
        if (SelectedFeed is not { } feed || Authenticate(feed).SHA256 != asset.SHA256)
            throw new InvalidDataException("Pacote Desktop sem manifesto válido.");

        using var response = await Get($"{WebUpdatePackage.ReleaseRoot}desktop-{asset.Version}/{asset.FileName}", cancelToken);
        if (response.Content.Headers.ContentLength is long size && size != asset.Size)
            throw new InvalidDataException("Tamanho do pacote Desktop divergente.");
        await using var input = await response.Content.ReadAsStreamAsync(cancelToken);
        await using var output = new FileStream(localFile, FileMode.CreateNew, FileAccess.Write,
            FileShare.None, 81920, useAsync: true);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        int count;
        long total = 0;
        while ((count = await input.ReadAsync(buffer, cancelToken)) != 0)
        {
            total += count;
            if (total > asset.Size) throw new InvalidDataException("Pacote Desktop excede o tamanho esperado.");
            hash.AppendData(buffer, 0, count);
            await output.WriteAsync(buffer.AsMemory(0, count), cancelToken);
            progress((int)(total * 100 / asset.Size));
        }
        if (total != asset.Size || !string.Equals(Convert.ToHexString(hash.GetHashAndReset()),
                asset.SHA256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Integridade do pacote Desktop inválida.");
    }

    internal static async Task VerifyLocal(string path, VelopackAsset asset, CancellationToken cancellation)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        if (file.Length != asset.Size ||
            !string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(file, cancellation)), asset.SHA256,
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Integridade do pacote Desktop inválida.");
    }

    private async Task<byte[]> Read(string url, int limit, CancellationToken token)
    {
        using var response = await Get(url, token);
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(buffer, token)) > 0)
        {
            if (output.Length + read > limit) throw new InvalidDataException("Resposta do GitHub muito grande.");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }

    private async Task<HttpResponseMessage> Get(string url, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("StreamBridge-Desktop/Velopack");
        var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.IsSuccessStatusCode) return response;
        var code = response.StatusCode;
        response.Dispose();
        throw new HttpRequestException("Não foi possível consultar as versões Desktop.", null, code);
    }

    private static bool TryBeta(string version)
    {
        try { return WebUpdatePackage.IsBeta(version); }
        catch (InvalidDataException) { return false; }
    }
}
