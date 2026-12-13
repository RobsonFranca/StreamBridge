using System.Net.Http;
using System.Text.Json;
using StreamBridge.Desktop.Diagnostics;

namespace StreamBridge.Desktop.Updates;

internal sealed class WebUpdater : IDisposable
{
    internal const string ApiUrl = "https://api.github.com/repos/RobsonFranca/StreamBridge/releases";
    private const string Bundled = "bundled";
    private readonly string root;
    private readonly string bundledAssets;
    private readonly string? publicKey;
    private readonly string desktopVersion;
    private readonly int protocol;
    private readonly HttpClient http;
    private FileStream? owner;
    private State state = new();
    private string active = Bundled;
    private bool busy;
    private bool startupChecked;
    private WebRelease? available;
    private string status = "Pronto para verificar.";
    private sealed record State(string Current = Bundled, string Previous = Bundled,
        string? Pending = null, string? Trial = null, bool Automatic = false);

    internal WebUpdater(string profile, string bundledAssets, string? publicKey, string desktopVersion,
        int protocol, HttpClient http)
    {
        root = Path.Combine(profile, "web-updates");
        this.bundledAssets = bundledAssets;
        this.publicKey = publicKey;
        this.desktopVersion = desktopVersion;
        this.protocol = protocol;
        this.http = http;
        BundledVersion = WebUpdatePackage.ReadVersion(File.ReadAllBytes(Path.Combine(bundledAssets, "web", "version.json")));
    }

    internal string BundledVersion { get; }
    internal string InstalledVersion { get; private set; } = "";
    internal string AssetsPath => active == Bundled ? bundledAssets : Path.Combine(Slot(active), "assets");
    internal bool IsTrial => state.Trial is not null && owner is not null;
    internal bool HasExternalAssets => active != Bundled;
    internal bool NeedsFreshAssets { get; private set; }
    internal bool TakeAutomaticCheck()
    {
        if (startupChecked || !Enabled || !state.Automatic || state.Pending is not null || IsTrial) return false;
        startupChecked = true;
        return true;
    }
    internal bool HasPending => state.Pending is not null && !busy && !IsTrial;
    private bool Enabled => owner is not null && publicKey is not null;

    internal void Start()
    {
        InstalledVersion = BundledVersion;
        try
        {
            Directory.CreateDirectory(root);
            CheckDirectory(root);
            if (File.Exists(Path.Combine(root, "lock")))
                CheckRegularFile(Path.Combine(root, "lock"));
            owner = new FileStream(Path.Combine(root, "lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            var file = Path.Combine(root, "state.json");
            if (File.Exists(file))
            {
                try { state = JsonSerializer.Deserialize<State>(ReadLocal(file, 8192), WebUpdatePackage.Json) ?? new(); }
                catch (Exception error) when (Invalid(error)) { status = "Estado local inválido. Interface original restaurada."; }
            }
            NeedsFreshAssets = state.Current != Bundled || state.Previous != Bundled ||
                state.Pending is not null || state.Trial is not null;
            if (state.Trial is not null)
            {
                Save(state with { Trial = null, Pending = null });
                DiagnosticLog.Record(DiagnosticEvent.WebUpdate_Recovered);
                status = "A interface anterior foi restaurada após uma inicialização incompleta.";
            }
            var installed = VersionOf(state.Current);
            if (installed is null)
            {
                var fallback = VersionOf(state.Previous) is not null ? state.Previous : Bundled;
                Save(state with { Current = fallback, Previous = Bundled });
                installed = VersionOf(fallback)!;
                DiagnosticLog.Record(DiagnosticEvent.WebUpdate_Recovered);
                status = "A interface instalada era inválida. Uma versão segura foi restaurada.";
            }
            active = state.Current;
            InstalledVersion = installed;
            if (state.Pending is { } pending)
            {
                var version = VersionOf(pending);
                Save(state with { Trial = version is null ? null : pending, Pending = null });
                if (version is not null)
                {
                    active = pending;
                    InstalledVersion = version;
                    status = "Confirmando a inicialização da interface.";
                }
                else status = "A atualização preparada não passou na verificação local.";
            }
            Prune();
        }
        catch (Exception error) when (Invalid(error))
        {
            Dispose();
            active = Bundled;
            InstalledVersion = BundledVersion;
            state = new();
            DiagnosticLog.Record(DiagnosticEvent.WebUpdate_Failed, error);
            status = "Armazenamento de atualizações indisponível. Usando a interface original.";
        }
    }

    internal bool Confirm(string version)
    {
        if (!IsTrial || version != InstalledVersion) return false;
        Save(state with { Current = active, Previous = state.Current, Trial = null });
        DiagnosticLog.Record(DiagnosticEvent.WebUpdate_Applied);
        status = "Interface aplicada com sucesso.";
        Prune();
        return true;
    }

    internal void Recover()
    {
        if (!IsTrial) return;
        active = state.Current;
        var previousVersion = VersionOf(active);
        if (previousVersion is null) active = Bundled;
        InstalledVersion = previousVersion ?? BundledVersion;
        try { Save(state with { Trial = null, Current = active }); }
        catch (IOException) { state = state with { Trial = null, Current = active }; }
        catch (UnauthorizedAccessException) { state = state with { Trial = null, Current = active }; }
        DiagnosticLog.Record(DiagnosticEvent.WebUpdate_Recovered);
        status = "A interface anterior foi restaurada após falha na inicialização.";
    }

    internal object View() => new
    {
        installed = InstalledVersion, available = available?.Version, notes = available?.Notes,
        status = !Enabled && publicKey is null ? "Esta instalação não inclui a chave oficial de atualizações." : status,
        automatic = state.Automatic, enabled = Enabled, busy, pending = state.Pending is not null,
        canRestore = !IsTrial && (state.Current != Bundled || state.Previous != Bundled),
        canDownload = available is not null && !busy && !IsTrial && state.Pending is null &&
            WebUpdatePackage.Compare(available.Version, InstalledVersion) > 0
    };

    internal void SetAutomatic(bool enabled)
    {
        EnsureReady();
        Save(state with { Automatic = enabled });
    }

    internal void Restore()
    {
        if (owner is null || busy || IsTrial || (state.Current == Bundled && state.Previous == Bundled))
            throw new InvalidOperationException("Nenhuma versão anterior está disponível.");
        var target = VersionOf(state.Previous) is not null ? state.Previous : Bundled;
        Save(state with { Pending = target });
        status = "Restauração preparada para a próxima inicialização.";
    }

    internal async Task CheckAsync(CancellationToken cancellation)
    {
        EnsureReady();
        busy = true;
        status = "Consultando o canal beta…";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var tags = new HashSet<string>();
            for (var page = 1; page <= 10; page++)
            {
                using var releases = JsonDocument.Parse(await Get($"{ApiUrl}?per_page=100&page={page}", 8 * 1024 * 1024, timeout.Token));
                foreach (var item in releases.RootElement.EnumerateArray())
                {
                    if (!item.GetProperty("prerelease").GetBoolean() || item.GetProperty("draft").GetBoolean()) continue;
                    var tag = item.GetProperty("tag_name").GetString() ?? "";
                    if (tag.StartsWith("web-", StringComparison.Ordinal) && TryBeta(tag[4..]) &&
                        WebUpdatePackage.Compare(tag[4..], InstalledVersion) > 0) tags.Add(tag);
                }
                if (releases.RootElement.GetArrayLength() < 100) break;
            }

            available = null;
            var invalid = false;
            var incompatible = false;
            var ordered = tags.OrderByDescending(tag => tag[4..], Comparer<string>.Create(WebUpdatePackage.Compare));
            foreach (var tag in ordered)
            {
                try
                {
                    var candidate = await FetchManifest(tag, timeout.Token);
                    if (WebUpdatePackage.Compatible(candidate.Release, desktopVersion, protocol))
                    {
                        available = candidate.Release;
                        break;
                    }
                    incompatible = true;
                }
                catch (Exception error) when (Invalid(error) ||
                    error is HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound })
                { invalid = true; }
            }

            DiagnosticLog.Record(invalid ? DiagnosticEvent.WebUpdate_Failed : DiagnosticEvent.WebUpdate_Checked);
            status = available is not null ? "Atualização disponível." : invalid ?
                "Uma atualização foi rejeitada por falha de validação." : incompatible ?
                "As versões mais recentes são incompatíveis com este Desktop." : "A interface está em dia.";
        }
        catch (Exception error) when (Invalid(error) || error is HttpRequestException or OperationCanceledException)
        {
            if (!cancellation.IsCancellationRequested) DiagnosticLog.Record(DiagnosticEvent.WebUpdate_Failed, error);
            status = "Não foi possível consultar o canal beta. Tente novamente quando estiver online.";
        }
        finally { busy = false; }
    }

    internal async Task DownloadAsync(CancellationToken cancellation)
    {
        EnsureReady();
        var candidate = available;
        if (candidate is null || state.Pending is not null ||
            WebUpdatePackage.Compare(candidate.Version, InstalledVersion) <= 0)
            throw new InvalidOperationException("Verifique se há uma atualização antes de baixar.");
        busy = true;
        status = "Baixando e validando a atualização…";
        var id = Guid.NewGuid().ToString("N");
        var slot = Slot(id);
        var committed = false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        try
        {
            var manifest = await FetchManifest($"web-{candidate.Version}", timeout.Token);
            WebUpdatePackage.Require(candidate == manifest.Release, "O manifesto mudou após a consulta.");
            var bytes = await Get(candidate.PackageUrl, (int)candidate.SizeBytes, timeout.Token);
            await Task.Run(() =>
            {
                Directory.CreateDirectory(slot);
                CheckDirectory(slot);
                var assets = Path.Combine(slot, "assets");
                Directory.CreateDirectory(assets);
                WebUpdatePackage.ValidateZip(bytes, candidate, assets, extract: true);
                File.WriteAllBytes(Path.Combine(slot, "package.zip"), bytes);
                File.WriteAllBytes(Path.Combine(slot, "manifest.json"), manifest.Bytes);
                File.WriteAllBytes(Path.Combine(slot, "manifest.sig"), manifest.Signature);
            }, timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
            Save(state with { Pending = id });
            committed = true;
            DiagnosticLog.Record(DiagnosticEvent.WebUpdate_Staged);
            status = "Atualização preparada. Reinicie quando quiser aplicar.";
        }
        catch (Exception error) when (Invalid(error) || error is HttpRequestException or OperationCanceledException)
        {
            if (!cancellation.IsCancellationRequested) DiagnosticLog.Record(DiagnosticEvent.WebUpdate_Failed, error);
            status = "Não foi possível baixar ou validar a atualização.";
        }
        finally
        {
            if (!committed)
            {
                try { if (Directory.Exists(slot)) Directory.Delete(slot, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            busy = false;
        }
    }

    private async Task<(WebRelease Release, byte[] Bytes, byte[] Signature)> FetchManifest(string tag, CancellationToken token)
    {
        var bytes = await Get($"{WebUpdatePackage.ReleaseRoot}{tag}/manifest.json", 32 * 1024, token);
        var signature = await Get($"{WebUpdatePackage.ReleaseRoot}{tag}/manifest.sig", 2048, token);
        return (WebUpdatePackage.ReadManifest(bytes, signature, publicKey!, tag), bytes, signature);
    }

    private async Task<byte[]> Get(string url, int limit, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("StreamBridge-Desktop/WebUpdater");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        WebUpdatePackage.Require(response.Content.Headers.ContentLength is not long length || length <= limit,
            "Resposta excede o tamanho permitido.");
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        int count;
        while ((count = await stream.ReadAsync(buffer, token)) > 0)
        {
            WebUpdatePackage.Require(output.Length + count <= limit, "Resposta excede o tamanho permitido.");
            output.Write(buffer, 0, count);
        }
        return output.ToArray();
    }

    private string? VersionOf(string? id)
    {
        if (id == Bundled) return BundledVersion;
        if (publicKey is null || id is null || !Guid.TryParseExact(id, "N", out _)) return null;
        try
        {
            var slot = Slot(id);
            CheckDirectory(slot);
            var assets = Path.Combine(slot, "assets");
            CheckDirectory(assets);
            var release = WebUpdatePackage.ReadManifest(ReadLocal(Path.Combine(slot, "manifest.json"), 32 * 1024),
                ReadLocal(Path.Combine(slot, "manifest.sig"), 2048), publicKey);
            if (!WebUpdatePackage.Compatible(release, desktopVersion, protocol)) return null;
            WebUpdatePackage.ValidateZip(ReadLocal(Path.Combine(slot, "package.zip"), WebUpdatePackage.MaxArchive),
                release, assets, extract: false);
            return release.Version;
        }
        catch (Exception error) when (Invalid(error)) { return null; }
    }

    private void Save(State next)
    {
        if (owner is null) throw new InvalidOperationException("Armazenamento indisponível.");
        var temp = Path.Combine(root, $"{Guid.NewGuid():N}.tmp");
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew))
            {
                JsonSerializer.Serialize(file, next, WebUpdatePackage.Json);
                file.Flush(flushToDisk: true);
            }
            File.Move(temp, Path.Combine(root, "state.json"), overwrite: true);
            state = next;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private void Prune()
    {
        try
        {
            foreach (var path in Directory.EnumerateDirectories(root))
            {
                var id = Path.GetFileName(path);
                if (!Guid.TryParseExact(id, "N", out _) ||
                    id == state.Current || id == state.Previous || id == state.Pending || id == state.Trial ||
                    (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) continue;
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private string Slot(string id) => Path.Combine(root, id);
    private static void CheckDirectory(string path) =>
        WebUpdatePackage.Require((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory))
            == FileAttributes.Directory, "Diretório de atualização inválido.");
    private static void CheckRegularFile(string path) =>
        WebUpdatePackage.Require((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) == 0,
            "Arquivo local inválido.");

    private static byte[] ReadLocal(string path, int limit)
    {
        CheckRegularFile(path);
        WebUpdatePackage.Require(new FileInfo(path).Length <= limit, "Arquivo local excede o tamanho permitido.");
        return File.ReadAllBytes(path);
    }

    private static bool TryBeta(string value)
    {
        try { return WebUpdatePackage.IsBeta(value); }
        catch (InvalidDataException) { return false; }
    }

    private static bool Invalid(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException or
        JsonException or KeyNotFoundException or ArgumentException or InvalidOperationException or FormatException or
        System.Security.Cryptography.CryptographicException;

    private void EnsureReady()
    {
        if (!Enabled || busy || IsTrial) throw new InvalidOperationException("Atualizações indisponíveis no momento.");
    }

    public void Dispose()
    {
        owner?.Dispose();
        owner = null;
    }
}
