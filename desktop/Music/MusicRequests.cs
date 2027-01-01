using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using StreamBridge.Desktop.Bridge;
using StreamBridge.Desktop.Diagnostics;

namespace StreamBridge.Desktop.Music;

internal sealed record RequestUser(string Platform, string Id, string Username);
internal sealed record RequestSettings(bool Enabled = false, bool AutoApprove = false, int QueueLimit = 30,
    int UserLimit = 2, int Cooldown = 30, int MaxMinutes = 0, bool NoDuplicates = true, bool NoCurrent = true,
    bool NoRepeats = false, bool Twitch = true, bool Kick = true, bool Manual = true, bool ClearOnEnd = true,
    bool KeepHistory = true, bool AutoApproveModerators = false, string[]? AutoApproveUsers = null,
    bool AutoPlay = true);
internal sealed record SongRequest(Guid Id, string TrackId, RequestUser? RequestedBy, string Status,
    DateTimeOffset RequestedAt, MusicTrack? Track = null, long? DurationMs = null, string? Reason = null,
    DateTimeOffset? ApprovedAt = null, DateTimeOffset? StartedAt = null, DateTimeOffset? FinishedAt = null,
    Guid SessionId = default, string? ModeratedBy = null, string? Uploader = null)
{
    public string Provider => "youtube_music";
    public string Url => "https://music.youtube.com/watch?v=" + TrackId;
}
internal sealed record RequestLog(DateTimeOffset At, string Status, Guid? RequestId, string TrackId,
    MusicTrack? Track, RequestUser? RequestedBy, string? Reason, long? DurationMs);
internal sealed record RequestSession(Guid Id, string? Name, DateTimeOffset StartedAt, DateTimeOffset? EndedAt,
    SongRequest[] Requests, RequestLog[] History);
internal sealed record MusicBlock(string Key, string Name, DateTimeOffset At, string? Reason, string? By = null);
internal sealed record RequestData(RequestSettings Settings, RequestSession[] Sessions, MusicBlock[] Users, MusicBlock[] Tracks);

internal sealed partial class MusicRequests : IDisposable
{
    private readonly MusicService music;
    private readonly string file;
    private readonly Func<string, CancellationToken, Task<RequestMetadata?>>? fetchMetadata;
    private readonly CancellationTokenSource closing = new();
    private RequestData data;
    private Guid? active;
    private Guid? opening;
    private (Guid Id, DateTimeOffset At)? missingMedia;
    private bool disposed;
    private string? lastTrack;
    private bool autoScheduled;
    private bool openingAutomatically;
    private bool manualStartRequired;
    private bool recoveredNeedsActivation;
    private SongRequest? previousRequest;
    private bool requestStartedWithIdleMain;
    private string? returnedTrack;
    private bool advanceAfterRequest;
    private bool returning;
    private (Guid Session, string User, DateTimeOffset Expires)? clearConfirmation;
    public event Action? Changed;
    public event Action? NowPlayingRequested;

    public MusicRequests(MusicService music, string profile, Func<string, CancellationToken, Task<RequestMetadata?>>? fetchMetadata = null)
    {
        this.music = music;
        this.fetchMetadata = fetchMetadata;
        file = Path.Combine(profile, "music-requests.v1.json");
        try
        {
            var saved = JsonSerializer.Deserialize<RequestData>(File.ReadAllText(file), MusicService.Json);
            data = saved is { Settings: not null, Sessions: not null, Tracks: not null, Users: not null } ? saved : Empty();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            if (e is not (FileNotFoundException or DirectoryNotFoundException))
                DiagnosticLog.Record(DiagnosticEvent.Queue_StorageFailed, e);
            data = Empty();
        }
        music.StateChanged += Observe;
        music.TrackEnded += EndTrack;
        music.RequestPlayBlocked += RequestPlayBlocked;
        music.QueueNavigation = NavigateAsync;
    }

    private static RequestData Empty() => new(new(), [], [], []);
    private RequestSession? Current => data.Sessions.FirstOrDefault(s => s.Id == active);
    private SongRequest[] Queue => Current?.Requests.Where(r => r.Status == "queued").ToArray() ?? [];
    private SongRequest? Playing => Current?.Requests.FirstOrDefault(r => r.Status == "playing");
    private static DateTimeOffset Now => DateTimeOffset.UtcNow;
    private static bool Pending(SongRequest r) => r.Status is "pending" or "queued";
    private static BridgeException Invalid(string reason) => new("MUSIC_REQUEST", reason);
    private RequestSession RequireSession() => Current ?? throw Invalid("Inicie ou recupere uma sessão musical.");
    private SongRequest Require(Guid id) => RequireSession().Requests.FirstOrDefault(r => r.Id == id)
        ?? throw Invalid("Pedido fora da sessão atual.");

    private void Commit(RequestData next)
    {
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(temp, JsonSerializer.Serialize(next, MusicService.Json));
            File.Move(temp, file, overwrite: true);
            data = next;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            DiagnosticLog.Record(DiagnosticEvent.Queue_StorageFailed, e);
            throw Invalid("Não foi possível salvar os pedidos musicais.");
        }
        finally { try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    private void Save(RequestData next) { Commit(next); Changed?.Invoke(); }
    private static RequestData WithSession(RequestData state, RequestSession value) =>
        state with { Sessions = [value, ..state.Sessions.Where(s => s.Id != value.Id)] };
    private static RequestLog Log(SongRequest request) =>
        new(Now, request.Status, request.Id, request.TrackId, request.Track, request.RequestedBy, request.Reason, request.DurationMs);
    private static RequestSession Update(RequestSession session, SongRequest request) => session with {
        Requests = session.Requests.Select(r => r.Id == request.Id ? request : r).ToArray(),
        History = [..session.History, Log(request)]
    };
    private static RequestSession UpdateMatching(RequestSession session, Func<SongRequest, bool> match,
        Func<SongRequest, SongRequest> transform)
    {
        var history = new List<RequestLog>();
        var requests = session.Requests.Select(r => {
            if (!match(r)) return r;
            var changed = transform(r);
            history.Add(Log(changed));
            return changed;
        }).ToArray();
        return session with { Requests = requests, History = [..session.History, ..history] };
    }
    private static SongRequest Finish(SongRequest r, string status, string? reason = null) =>
        r with { Status = status, FinishedAt = Now, Reason = reason };
    private void Update(SongRequest r) => Save(WithSession(data, Update(RequireSession(), r)));

    public object Overview() => new {
        settings = data.Settings, current = Current is { } session ? new {
            session.Id, session.Name, session.StartedAt, requestCount = session.Requests.Length,
            requests = session.Requests.Where(r => Pending(r) || r.Status is "opening" or "playing")
        } : null, sessions = data.Sessions.Select(s =>
            new { s.Id, s.Name, s.StartedAt, s.EndedAt, count = s.Requests.Length }),
        blockedUsers = data.Users, blockedTracks = data.Tracks, queueCount = Queue.Length,
        pendingApprovalCount = Current?.Requests.Count(r => r.Status == "pending") ?? 0,
        playbackMode = data.Settings.AutoPlay ? "interleaved" : "manual", playing = Playing, manualStartRequired, recoveredNeedsActivation,
        opening = opening is { } id ? Current?.Requests.FirstOrDefault(r => r.Id == id) : null
    };

    public object Overlay()
    {
        var state = music.State;
        var request = Playing is { } p && p.TrackId == state.Track?.Id ? p : null;
        var next = Queue.FirstOrDefault();
        return new {
            title = state.Track?.Title, artist = state.Track?.Artist, album = state.Track?.Album, artworkUrl = state.Track?.ArtworkUrl,
            trackId = state.Track?.Id, trackUrl = state.Track?.Url, state.Provider, state.HasTrack, state.IsPlaying, state.IsPaused,
            state.IsBuffering, state.DurationMs, state.PositionMs, state.Volume, state.IsMuted, state.PlaybackRate,
            isRequested = request is not null, isPlaylistTrack = request is null && state.PlayingPlaylist is not null,
            isManualTrack = state.HasTrack && request is null && state.PlayingPlaylist is null,
            playlistName = state.PlayingPlaylist?.Name, requestedBy = request?.RequestedBy?.Username,
            requestedPlatform = request?.RequestedBy?.Platform, queueCount = Queue.Length,
            pendingApprovalCount = Current?.Requests.Count(r => r.Status == "pending") ?? 0,
            nextTitle = next?.Track?.Title, nextArtist = next?.Track?.Artist, nextArtworkUrl = next?.Track?.ArtworkUrl,
            nextRequestedBy = next?.RequestedBy?.Username, nextRequestedPlatform = next?.RequestedBy?.Platform,
            hasNextTrack = next is not null, sessionActive = active.HasValue, sessionName = Current?.Name,
            requestsEnabled = data.Settings.Enabled, playbackMode = data.Settings.AutoPlay ? "interleaved" : "manual"
        };
    }

    private void Start(string? name)
    {
        if (active.HasValue) throw Invalid("Encerre a sessão atual primeiro.");
        var previous = data.Sessions.Where(s => s.EndedAt is not null || data.Settings.KeepHistory)
            .Select(s => s.EndedAt is null ? Close(s) : s).ToArray();
        var defaultName = DateTimeOffset.Now.ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture);
        var session = new RequestSession(Guid.NewGuid(), Clean(name, 80) ?? defaultName, Now, null, [], []);
        Commit(WithSession(data with { Sessions = previous, Settings = data.Settings with { Enabled = true } }, session));
        active = session.Id; lastTrack = null; previousRequest = null; returnedTrack = null;
        manualStartRequired = recoveredNeedsActivation = false; Changed?.Invoke();
    }

    private RequestSession Close(RequestSession s)
    {
        s = UpdateMatching(s, r => r.Status is "opening" or "playing" || (data.Settings.ClearOnEnd && Pending(r)),
            r => Finish(r, Pending(r) ? "cancelled" : "interrupted"));
        return s with { EndedAt = Now };
    }

    private void End()
    {
        var session = Close(RequireSession());
        var stopped = data with { Settings = data.Settings with { Enabled = false } };
        Commit(data.Settings.KeepHistory ? WithSession(stopped, session) :
            stopped with { Sessions = stopped.Sessions.Where(s => s.Id != session.Id).ToArray() });
        active = opening = null; previousRequest = null; returnedTrack = null; advanceAfterRequest = false; Changed?.Invoke();
        _ = music.CloseRequestAsync();
    }

    private void Recover(Guid id)
    {
        if (active.HasValue) throw Invalid("Já existe uma sessão ativa.");
        var session = data.Sessions.FirstOrDefault(s => s.Id == id && s.EndedAt is null) ?? throw Invalid("Sessão indisponível.");
        session = UpdateMatching(session, r => r.Status is "opening" or "playing",
            r => Finish(r, "interrupted", "Sessão recuperada"));
        Commit(WithSession(data with { Settings = data.Settings with { Enabled = true } }, session));
        active = id; lastTrack = null; recoveredNeedsActivation = true; Changed?.Invoke();
    }

    private static string? Clean(string? value, int max) => value?.Trim() is { Length: > 0 } text
        ? text[..Math.Min(max, text.Length)] : null;
    internal static string Normalize(string? value)
    {
        if (value is not { Length: > 0 and <= 2048 }) throw Invalid("Use !addmusic seguido de um link do YouTube.");
        var link = value.Trim();
        if (link.StartsWith('<') && link.EndsWith('>')) link = link[1..^1];
        if (!link.Contains("://", StringComparison.Ordinal)) link = "https://" + link;
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0) throw Invalid("Envie um link individual do YouTube.");
        string? id = uri.Host switch {
            "youtu.be" => uri.AbsolutePath.TrimStart('/'),
            "youtube.com" or "www.youtube.com" or "music.youtube.com" when uri.AbsolutePath == "/watch" =>
                uri.Query.TrimStart('?').Split('&').FirstOrDefault(v => v.StartsWith("v=", StringComparison.Ordinal))?[2..],
            _ => null
        };
        return id is not null && TrackIdPattern().IsMatch(id) ? id : throw Invalid("Link ou ID de música inválido.");
    }
    [GeneratedRegex("^[A-Za-z0-9_-]{11}$")] private static partial Regex TrackIdPattern();
    [GeneratedRegex("^[0-9]{1,30}$")] private static partial Regex UserIdPattern();
    private static string Key(RequestUser u) => u.Platform + ":" + u.Id;

    private string Add(string? link, RequestUser? user, string[]? roles = null)
    {
        var session = RequireSession();
        var settings = data.Settings;
        var id = Normalize(link);
        if (session.Requests.Length >= 10000) throw Invalid("Limite do histórico desta sessão alcançado.");
        var requests = session.Requests.Where(Pending).ToArray();
        if (user is null && !settings.Manual) throw Invalid("Pedidos manuais desabilitados.");
        if (user is not null)
        {
            if (!settings.Enabled || (user.Platform == "kick" ? !settings.Kick : !settings.Twitch))
                throw Invalid("Pedidos desabilitados nesta plataforma.");
            if (data.Users.Any(b => b.Key == Key(user))) throw Invalid("Usuário bloqueado para pedidos.");
            if (settings.UserLimit > 0 && requests.Count(r => r.RequestedBy is { } u && Key(u) == Key(user)) >= settings.UserLimit)
                throw Invalid("Limite de pedidos por usuário.");
            if (settings.Cooldown > 0 && session.Requests.Any(r => r.RequestedBy is { } u && Key(u) == Key(user) &&
                (Now - r.RequestedAt).TotalSeconds < settings.Cooldown)) throw Invalid("Aguarde o intervalo entre pedidos.");
        }
        if (data.Tracks.Any(b => b.Key == id)) throw Invalid("Música bloqueada.");
        if (settings.QueueLimit > 0 && requests.Length >= settings.QueueLimit) throw Invalid("Limite da fila atingido.");
        if (settings.NoDuplicates && requests.Any(r => r.TrackId == id))
            throw Invalid("Essa música já está na fila ou aguardando aprovação nesta sessão.");
        if (settings.NoCurrent && music.State is { IsConnected: true, IsEnded: false, Track.Id: var currentId } && currentId == id)
            throw Invalid("Essa música já está na faixa atual do player.");
        if (settings.NoRepeats && session.History.Any(r => r.TrackId == id && r.Status is "played" or "track-ended"))
            throw Invalid("Essa música já foi reproduzida nesta sessão.");
        var trusted = user is not null && ((settings.AutoApproveModerators &&
            roles?.Any(role => role is "broadcaster" or "moderator") == true) ||
            settings.AutoApproveUsers?.Contains(Key(user)) == true);
        var auto = (settings.AutoApprove || trusted) && settings.MaxMinutes == 0;
        var request = new SongRequest(Guid.NewGuid(), id, user, auto ? "queued" : "pending", Now,
            ApprovedAt: auto ? Now : null, SessionId: session.Id);
        session = session with { Requests = [..session.Requests, request], History = [..session.History,
            Log(request) with { Status = "received" }, Log(request)] };
        Save(WithSession(data, session));
        if (fetchMetadata is not null) _ = EnrichAsync(request);
        if (auto) MaybePlay(finishedTrack: false);
        return auto ? "Pedido adicionado à fila." : "Pedido recebido e aguardando aprovação.";
    }

    private async Task EnrichAsync(SongRequest request)
    {
        var metadata = await fetchMetadata!(request.TrackId, closing.Token);
        if (disposed || metadata is null || Current is not { } session || session.Id != request.SessionId ||
            session.Requests.FirstOrDefault(r => r.Id == request.Id) is not { } current) return;
        var track = current.Track;
        var updated = current with { Uploader = metadata.Uploader, Track = new(request.TrackId,
            track?.Title ?? metadata.Title, track?.Artist, track?.Album, track?.ArtworkUrl ?? metadata.ArtworkUrl, current.Url) };
        var next = session with {
            Requests = session.Requests.Select(r => r.Id == request.Id ? updated : r).ToArray(),
            History = session.History.Select(entry => entry.RequestId == request.Id && entry.Track is null
                ? entry with { Track = updated.Track } : entry).ToArray()
        };
        try { Save(WithSession(data, next)); } catch (BridgeException) { }
    }

    private void Reorder(Guid id, string direction)
    {
        var queue = Queue.ToList();
        var r = Require(id);
        var index = queue.IndexOf(r);
        if (index < 0) throw Invalid("O pedido precisa estar na fila.");
        var target = direction switch {
            "up" => Math.Max(0,index-1), "down" => Math.Min(queue.Count-1,index+1), "first" => 0,
            "last" => queue.Count-1, _ => throw Invalid("Posição inválida.")
        };
        queue.RemoveAt(index); queue.Insert(target,r);
        var s = RequireSession();
        Save(WithSession(data, s with { Requests = [..s.Requests.Where(r => r.Status != "queued"), ..queue] }));
    }

    private async Task Play(Guid id, bool automatically = false, bool advance = false)
    {
        var r = Require(id);
        if (opening.HasValue || Playing is not null || r.Status != "queued") throw Invalid("Encerre o pedido atual ou selecione um pedido aprovado.");
        if (music.State.AdPlaying) throw Invalid("Aguarde o término do anúncio.");
        if (data.Tracks.Any(b => b.Key == r.TrackId) || r.RequestedBy is { } user && data.Users.Any(b => b.Key == Key(user)))
            throw Invalid("Pedido bloqueado.");
        opening = id;
        requestStartedWithIdleMain = IsIdle(music.State);
        advanceAfterRequest = advance;
        openingAutomatically = automatically;
        try
        {
            Update(r with { Status = "opening" });
            await music.OpenTrackAsync(r.TrackId);
            _ = ExpireAsync(id);
        }
        catch (Exception error)
        {
            DiagnosticLog.Record(DiagnosticEvent.Queue_PlaybackFailed, error);
            opening = null;
            advanceAfterRequest = false;
            if (Current?.Requests.FirstOrDefault(x => x.Id == id)?.Status == "opening")
                Update(Finish(r, "failed", error is BridgeException ? error.Message : "Player indisponível."));
            throw;
        }
    }

    private async Task ExpireAsync(Guid id)
    {
        await Task.Delay(TimeSpan.FromSeconds(60));
        if (disposed || opening != id) return;
        opening = null;
        DiagnosticLog.Record(DiagnosticEvent.Queue_PlaybackFailed);
        try { Update(Finish(Require(id), "failed", "O player não confirmou o início da faixa.")); }
        catch (BridgeException) { }
        await ReturnToMainAsync();
    }

    private void Observe(MusicState state)
    {
        if (Current is not { } s) return;
        try
        {
            if (opening is { } id && state.Track?.Id == Require(id).TrackId && state.IsPlaying == true && state.PositionMs > 0)
            {
                if (Playing is { } previous) s = Update(s, Finish(previous, "interrupted"));
                var existing = Require(id);
                var track = state.Track with { Title = state.Track.Title ?? existing.Track?.Title,
                    ArtworkUrl = state.Track.ArtworkUrl ?? existing.Track?.ArtworkUrl };
                var r = existing with { Status = "playing", Track = track, DurationMs = state.DurationMs, StartedAt = Now };
                Commit(WithSession(data, Update(s, r))); opening = null; manualStartRequired = recoveredNeedsActivation = false;
                lastTrack = state.Track.Id; Changed?.Invoke();
            }
            else if (opening is { } attempt && state.Error is not null &&
                (state.Status == "error" || state.Track?.Id == Require(attempt).TrackId))
            {
                Update(Finish(Require(attempt), "unavailable", state.Error)); opening = null;
                _ = CloseRequestAfterEventAsync();
            }
            else if (Playing is { } failed && state.Error is not null &&
                (state.Status == "error" || state.Track?.Id == failed.TrackId))
            {
                Update(Finish(failed, "failed", state.Error));
                _ = CloseRequestAfterEventAsync();
            }
            else if (state.IsPlaying == true && state.Track?.Id is { } track && track != lastTrack)
            {
                if (Playing is { } request && request.TrackId != track)
                {
                    s = Update(s, Finish(request, "interrupted", "Troca de faixa"));
                    _ = CloseRequestAfterEventAsync();
                }
                else if (opening is null && previousRequest is not null)
                {
                    if (returnedTrack is null) returnedTrack = track;
                    else if (returnedTrack != track) ForgetPrevious();
                }
                var entry = new RequestLog(Now, state.PlayingPlaylist is null ? "manual" : "playlist",
                    null, track, state.Track, null, null, state.DurationMs);
                Save(WithSession(data, s with { History = [..s.History, entry] })); lastTrack = track;
            }
            if (Playing is { } playing && state.IsConnected && !state.AdPlaying && !state.HasTrack)
            {
                if (missingMedia?.Id != playing.Id)
                {
                    var marker = (playing.Id, Now);
                    missingMedia = marker;
                    _ = CheckInterruptedAsync(marker);
                }
            }
            else missingMedia = null;
            if (state.IsConnected && IsIdle(state)) MaybePlay(finishedTrack: false);
        }
        catch (BridgeException) { }
    }

    private async Task CheckInterruptedAsync((Guid Id, DateTimeOffset At) marker)
    {
        await Task.Delay(TimeSpan.FromSeconds(8));
        if (disposed || missingMedia != marker || Playing is not { } request || request.Id != marker.Id) return;
        missingMedia = null;
        try { Update(Finish(request, "interrupted", "O player deixou de informar a faixa.")); }
        catch (BridgeException) { }
        await ReturnToMainAsync();
    }

    private void EndTrack(string track)
    {
        if (Current is not { } session || lastTrack != track) return;
        lastTrack = null;
        try
        {
            if (Playing is { } request && request.TrackId == track)
            {
                previousRequest = request;
                returnedTrack = null;
                Update(Finish(request, "played"));
                _ = CloseRequestAfterEventAsync(advanceAfterRequest, continueWhenIdle: true);
            }
            else
            {
                if (session.History.LastOrDefault(r => r.TrackId == track && r.Status is "playlist" or "manual") is { } entry)
                    Save(WithSession(data, session with { History = [..session.History, entry with { At = Now, Status = "track-ended" }] }));
                MaybePlay(finishedTrack: true);
            }
        }
        catch (BridgeException) { }
    }

    public string[] NavigationOverrides()
    {
        if (returning || music.State.AdPlaying) return [];
        if (opening is not null || Playing is not null) return ["next", "previous"];
        var controls = new List<string>(2);
        if (previousRequest is { } request && AllowedReplay(request)) controls.Add("previous");
        if (CanInterleave && Queue.Length > 0 && music.State.IsConnected) controls.Add("next");
        return [..controls];
    }

    private bool CanInterleave => data.Settings.AutoPlay && !recoveredNeedsActivation;
    private bool AllowedReplay(SongRequest request) =>
        !data.Tracks.Any(b => b.Key == request.TrackId) &&
        (request.RequestedBy is not { } user || !data.Users.Any(b => b.Key == Key(user)));

    private void ForgetPrevious()
    {
        if (previousRequest is null) return;
        previousRequest = null;
        returnedTrack = null;
        Changed?.Invoke();
    }

    private async Task NavigateAsync(string operation)
    {
        if (returning) throw Invalid("Aguarde o retorno ao player principal.");
        if (music.State.AdPlaying) throw Invalid("Aguarde o término do anúncio.");
        var request = Playing;
        if (request is not null || opening is not null)
        {
            var current = request ?? Require(opening!.Value);
            if (operation == "previous" && requestStartedWithIdleMain)
            {
                if (previousRequest is { } earlier && AllowedReplay(earlier))
                {
                    opening = null;
                    var queued = current with { Status = "queued", StartedAt = null, FinishedAt = null, Reason = null };
                    var session = Update(RequireSession(), queued);
                    Save(WithSession(data, session with {
                        Requests = [queued, ..session.Requests.Where(item => item.Id != queued.Id)]
                    }));
                    await ReturnToMainAsync();
                    await ReplayAsync(earlier);
                }
                else if (request is not null && music.State.Capabilities?.Contains("seek") == true)
                    await music.SeekToStartAsync();
                return;
            }
            var advance = operation == "next" && advanceAfterRequest;
            opening = null;
            if (request is not null && operation == "next") { previousRequest = request; returnedTrack = null; }
            Update(Finish(current, operation == "next" ? "skipped" : "interrupted"));
            await ReturnToMainAsync(advance, continueWhenIdle: operation == "next");
            return;
        }
        if (operation == "previous" && previousRequest is { } previous && AllowedReplay(previous))
        {
            await ReplayAsync(previous);
            return;
        }
        if (operation == "next" && CanInterleave && Queue.FirstOrDefault() is { } next)
        {
            ForgetPrevious();
            await Play(next.Id, advance: true);
            return;
        }
        await music.PlaybackAsync(operation);
        ForgetPrevious();
    }

    private async Task ReplayAsync(SongRequest previous)
    {
        var session = RequireSession();
        var replay = new SongRequest(Guid.NewGuid(), previous.TrackId, previous.RequestedBy, "queued", Now,
            previous.Track, previous.DurationMs, ApprovedAt: Now, SessionId: session.Id, Uploader: previous.Uploader);
        Save(WithSession(data, session with { Requests = [..session.Requests, replay],
            History = [..session.History, Log(replay) with { Status = "replayed" }] }));
        ForgetPrevious();
        await Play(replay.Id);
    }

    private Task Skip() => NavigateAsync("next");

    private async Task CloseRequestAfterEventAsync(bool advance = false, bool continueWhenIdle = false)
    {
        returning = true;
        await Task.Yield();
        if (!disposed) await ReturnToMainAsync(advance, continueWhenIdle);
    }

    private async Task ReturnToMainAsync(bool advance = false, bool continueWhenIdle = false)
    {
        var session = active;
        returning = true;
        advanceAfterRequest = false;
        try { await music.CloseRequestAsync(advance); }
        finally { returning = false; if (!disposed) Changed?.Invoke(); }
        if (!disposed && active == session && continueWhenIdle) MaybePlay(finishedTrack: false);
    }

    private void RequestPlayBlocked()
    {
        if (!openingAutomatically || opening is not { } id) return;
        opening = null;
        manualStartRequired = true;
        try { Update(Require(id) with { Status = "queued", Reason = "O navegador pediu um clique para iniciar." }); }
        catch (BridgeException) { }
        _ = CloseRequestAfterEventAsync();
    }

    private void MaybePlay(bool finishedTrack)
    {
        if (active is not { } session || returning || autoScheduled || manualStartRequired || recoveredNeedsActivation || !data.Settings.AutoPlay ||
            (!music.State.IsConnected && music.State.Status != "not_initialized") || music.State.AdPlaying ||
            (!finishedTrack && !IsIdle(music.State)) || Queue.Length == 0 || Playing is not null || opening is not null) return;
        autoScheduled = true;
        _ = PlayApprovedAsync(session, finishedTrack);
    }

    private static bool IsIdle(MusicState state) =>
        !state.HasTrack || state.IsEnded && state.Capabilities?.Contains("next") != true;

    private async Task PlayApprovedAsync(Guid session, bool finishedTrack)
    {
        await Task.Yield();
        autoScheduled = false;
        if (disposed || returning || active != session || !data.Settings.AutoPlay || opening is not null ||
            (!finishedTrack && !IsIdle(music.State)) ||
            Playing is not null || Queue.FirstOrDefault() is not { } next) return;
        try { await Play(next.Id, automatically: true); }
        catch (Exception error) when (error is BridgeException or InvalidOperationException or System.Runtime.InteropServices.COMException) { }
    }


    private void Clear()
    {
        Save(WithSession(data, UpdateMatching(RequireSession(), Pending, r => Finish(r, "removed", "Fila limpa"))));
    }

    private void Block(string key, string name, string? reason, bool user, bool remove, string by = "streamer")
    {
        var block = new MusicBlock(key, Clean(name, 100) ?? key, Now, Clean(reason, 160), by);
        var next = user ? data with { Users = [..data.Users.Where(b => b.Key != key), block] } :
            data with { Tracks = [..data.Tracks.Where(b => b.Key != key), block] };
        if (remove && Current is { } s)
        {
            next = WithSession(next, UpdateMatching(s, r => Pending(r) &&
                (user ? r.RequestedBy is { } u && Key(u) == key : r.TrackId == key),
                r => Finish(r, "blocked", block.Reason) with { ModeratedBy = by }));
        }
        Save(next);
    }

    private static string UserKey(string? key)
    {
        var parts = key?.Split(':');
        return parts is { Length: 2 } && parts[0] is "twitch" or "kick" && UserIdPattern().IsMatch(parts[1])
            ? key! : throw Invalid("Use um ID no formato twitch:123 ou kick:123.");
    }
    private static void OpenLink(SongRequest request)
    {
        using var process = Process.Start(new ProcessStartInfo(request.Url) { UseShellExecute = true });
    }

    public void Register(BridgeMethodRegistry methods)
    {
        void Map(string name, Func<JsonElement, object?> action) =>
            methods.Register("music." + name, (p, _) => ValueTask.FromResult<object?>(JsonSerializer.SerializeToElement(action(p), MusicService.Json)));
        void Act(string name, Action<Input> action) => Map(name, p => { action(Read<Input>(p)); return Overview(); });
        Map("requests.list", _ => Overview());
        Map("requests.getSettings", _ => data.Settings);
        Map("sessions.getCurrent", _ => Current);
        Map("sessions.list", _ => Overview());
        Map("history.list", p => data.Sessions.FirstOrDefault(s => s.Id == Read<Input>(p).Id)?.History ?? []);
        void DeleteSession(Input p) {
            if (active == p.Id) throw Invalid("Encerre a sessão antes de excluí-la.");
            if (!data.Sessions.Any(s => s.Id == p.Id)) throw Invalid("Sessão não encontrada.");
            Save(data with { Sessions = data.Sessions.Where(s => s.Id != p.Id).ToArray() });
        }
        Act("history.delete", DeleteSession);
        Act("sessions.delete", DeleteSession);
        Act("sessions.start", p =>
        {
            Start(p.Text);
            DiagnosticLog.Record(DiagnosticEvent.Queue_SessionStarted);
        });
        Act("sessions.end", _ =>
        {
            End();
            DiagnosticLog.Record(DiagnosticEvent.Queue_SessionEnded);
        });
        Act("sessions.recover", p => Recover(p.Id));
        Act("requests.add", p => Add(p.Text, null));
        Act("requests.approve", p => {
            var r = Require(p.Id);
            if (r.Status != "pending") throw Invalid("Pedido fora da aprovação.");
            if (data.Settings.MaxMinutes > 0 && (p.DurationSeconds is not > 0 ||
                p.DurationSeconds.Value > data.Settings.MaxMinutes * 60))
                throw Invalid("Informe a duração verificada dentro do limite para aprovar.");
            Update(r with { Status = "queued", ApprovedAt = Now, ModeratedBy = "streamer",
                DurationMs = p.DurationSeconds is > 0 and <= 86400 ? p.DurationSeconds.Value * 1000L : null });
            MaybePlay(finishedTrack: false);
        });
        Act("requests.reject", p => { var r = Require(p.Id); if (r.Status != "pending") throw Invalid("Pedido fora da aprovação.");
            Update(Finish(r, "rejected", Clean(p.Text, 160)) with { ModeratedBy = "streamer" }); });
        Act("requests.remove", p => { var r = Require(p.Id); if (!Pending(r)) throw Invalid("Pedido fora da fila.");
            Update(Finish(r, "removed", Clean(p.Text, 160)) with { ModeratedBy = "streamer" }); });
        Act("requests.reorder", p => Reorder(p.Id, p.Text ?? ""));
        Act("requests.playNext", p => Reorder(p.Id, "first"));
        Act("requests.clear", _ => Clear());
        Act("requests.open", p => OpenLink(Require(p.Id)));
        methods.Register("music.requests.playNow", async (p, _) => { await Play(Read<Input>(p).Id); return null; });
        methods.Register("music.requests.skip", async (_, _) => { await Skip(); return null; });
        methods.Register("music.requests.return", async (_, _) => {
            var request = Playing ?? (opening is { } id ? Require(id) : null);
            if (request is not null)
            {
                if (returning) throw Invalid("Aguarde o retorno ao player principal.");
                if (music.State.AdPlaying) throw Invalid("Aguarde o término do anúncio.");
                opening = null;
                Update(Finish(request, "interrupted"));
                await ReturnToMainAsync();
            }
            return null;
        });
        Map("requests.updateSettings", p => {
            var settings = Read<RequestSettings>(p);
            if (settings.QueueLimit is < 0 or > 500 || settings.UserLimit is < 0 or > 100 ||
                settings.Cooldown is < 0 or > 3600 || settings.MaxMinutes is < 0 or > 1440) throw Invalid("Limites inválidos.");
            if (settings.AutoApproveUsers is { } users)
            {
                if (users.Length > 100) throw Invalid("Use até 100 IDs de aprovação automática.");
                foreach (var user in users) _ = UserKey(user);
            }
            if (settings.AutoPlay && !data.Settings.AutoPlay) manualStartRequired = recoveredNeedsActivation = false;
            Save(data with { Settings = settings }); return settings;
        });
        Map("moderation.listBlockedUsers", _ => data.Users);
        Map("moderation.listBlockedTracks", _ => data.Tracks);
        Act("moderation.blockUser", p => Block(UserKey(p.Text), p.Name ?? "", p.Reason, true, p.Remove));
        Act("moderation.unblockUser", p => Save(data with { Users = data.Users.Where(b => b.Key != UserKey(p.Text)).ToArray() }));
        Act("moderation.blockTrack", p => { var id = Normalize(p.Text); Block(id, p.Name ?? id, p.Reason, false, true); });
        Act("moderation.unblockTrack", p => Save(data with { Tracks = data.Tracks.Where(b => b.Key != p.Text).ToArray() }));
        methods.Register("music.requests.chat", async (p, _) => await Chat(Read<ChatInput>(p)));
    }

    private async Task<string> Chat(ChatInput p)
    {
        if (p.Command is not ("addmusic" or "music"))
            throw Invalid("Este comando musical está suspenso no chat.");
        if (p.User is null || p.User.Id is null || p.User.Username is not { Length: > 0 and <= 100 })
            throw Invalid("Identidade do chat indisponível.");
        var user = p.User;
        _ = UserKey(Key(user));
        if (p.Roles is not { Length: <= 16 } || p.AllowedRoles is not { Length: <= 4 } ||
            p.AllowedUsers is not { Length: <= 1000 } ||
            (!p.AllowedRoles.Contains("everyone") && !p.AllowedRoles.Intersect(p.Roles).Any() &&
             !p.AllowedUsers.Contains(Key(user)))) throw Invalid("Usuário sem permissão para este comando.");
        if (p.Text is { Length: > 2048 }) throw Invalid("Argumento muito longo.");
        switch (p.Command)
        {
            case "addmusic": return Add(p.Text, user, p.Roles);
            case "music":
                if (music.State.Track is not { } t) return "Nenhuma faixa.";
                NowPlayingRequested?.Invoke();
                return string.Join(" · ", new[] { t.Title, t.Artist }.Where(x => x is not null));
            case "queue": return Queue.Length == 0 ? "Fila vazia." : $"{Queue.Length} na fila. Próxima: {Queue[0].Track?.Title ?? Queue[0].TrackId}.";
            case "cancelmusic":
                var r = RequireSession().Requests.Where(r => Pending(r) && r.RequestedBy is { } u && Key(u) == Key(user))
                    .OrderByDescending(r => r.RequestedAt).FirstOrDefault() ?? throw Invalid("Nenhum pedido seu está pendente.");
                Update(Finish(r, "cancelled")); return "Pedido cancelado.";
            case "skip": await Skip(); break;
            case "pause": case "play": await music.PlaybackAsync(p.Command); break;
            case "volume":
                if (!int.TryParse(p.Text, out var volume) || volume is < 0 or > 100) throw Invalid("Use um volume entre 0 e 100.");
                await music.ChangeVolumeAsync(volume); break;
            case "removemusic":
                var target = Guid.TryParse(p.Text, out var id) ? Require(id) : throw Invalid("Informe o ID do pedido.");
                if (!Pending(target)) throw Invalid("Pedido fora da fila.");
                Update(Finish(target, "removed") with { ModeratedBy = Key(user) }); break;
            case "blockmusic": Block(UserKey(p.Text), p.Text!, null, true, true, Key(user)); break;
            case "unblockmusic":
                var key = UserKey(p.Text);
                Save(data with { Users = data.Users.Where(b => b.Key != key).ToArray() }); break;
            case "clearqueue":
                var session = RequireSession();
                if (clearConfirmation is { } confirmation && confirmation.Session == session.Id &&
                    confirmation.User == Key(user) && confirmation.Expires >= Now)
                {
                    clearConfirmation = null;
                    Clear();
                    return "Fila limpa.";
                }
                clearConfirmation = (session.Id, Key(user), Now.AddSeconds(15));
                return "Repita !clearqueue em até 15 segundos para confirmar.";
            case "sr":
                if (p.Text is not ("on" or "off")) throw Invalid("Use !sr on ou !sr off.");
                _ = RequireSession();
                Save(data with { Settings = data.Settings with { Enabled = p.Text == "on" } }); break;
            default: throw Invalid("Comando musical desconhecido.");
        }
        return "Comando executado.";
    }

    private static T Read<T>(JsonElement p)
    {
        try { return p.Deserialize<T>(MusicService.Json) ?? throw Invalid("Parâmetros obrigatórios."); }
        catch (JsonException) { throw Invalid("Parâmetros inválidos."); }
    }
    private sealed record Input(Guid Id = default, string? Text = null, string? Name = null, string? Reason = null, bool Remove = false,
        int? DurationSeconds = null);
    private sealed record ChatInput(string Command, string? Text, RequestUser User,
        string[] Roles, string[] AllowedRoles, string[] AllowedUsers);
    public void Dispose()
    {
        disposed = true;
        closing.Cancel();
        closing.Dispose();
        music.StateChanged -= Observe;
        music.TrackEnded -= EndTrack;
        music.RequestPlayBlocked -= RequestPlayBlocked;
        music.QueueNavigation = null;
    }
}

