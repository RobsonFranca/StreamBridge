using System.Text.Json.Serialization;

namespace StreamBridge.Desktop.Overlays;

internal sealed record MusicVisibility(bool? Artwork = null, bool? Artist = null, bool? Album = null,
    bool? Progress = null, bool? Duration = null, bool? Requester = null, bool? Platform = null, bool? Queue = null,
    bool? Next = null, bool? Playback = null, bool? Transparent = null, bool? HideEmpty = null,
    bool? HidePaused = null, int? PauseSeconds = null, bool? OnlyRequests = null,
    int? DisplaySeconds = null, string? Entrance = null)
{
    [JsonIgnore] public bool IsValid => PauseSeconds is null or (>= 0 and <= 3600) &&
        DisplaySeconds is null or (>= 0 and <= 3600) &&
        Entrance is null or "none" or "fade" or "up" or "down" or "left" or "right";
    public MusicVisibility Apply(MusicVisibility g) => new(
        Artwork ?? g.Artwork ?? true, Artist ?? g.Artist ?? true, Album ?? g.Album ?? true, Progress ?? g.Progress ?? true,
        Duration ?? g.Duration ?? true, Requester ?? g.Requester ?? true, Platform ?? g.Platform ?? true, Queue ?? g.Queue ?? true,
        Next ?? g.Next ?? true, Playback ?? g.Playback ?? true, Transparent ?? g.Transparent ?? true,
        HideEmpty ?? g.HideEmpty ?? true, HidePaused ?? g.HidePaused ?? false, PauseSeconds ?? g.PauseSeconds ?? 0,
        OnlyRequests ?? g.OnlyRequests ?? false, DisplaySeconds ?? g.DisplaySeconds ?? 0,
        Entrance ?? g.Entrance ?? "fade");
}

internal static class MusicTemplates
{
    public static readonly HashSet<string> Variables =
        ("title artist album artworkUrl trackId trackUrl provider providerIcon hasTrack isPlaying isPaused isBuffering " +
        "duration durationMs position positionMs progress volume isMuted isRequested isPlaylistTrack isManualTrack playlistName " +
        "requestedBy requestedPlatform requestedPlatformIcon queueCount pendingApprovalCount nextTitle nextArtist nextArtworkUrl " +
        "nextRequestedBy nextRequestedPlatform hasNextTrack sessionActive sessionName requestsEnabled playbackMode showArtwork " +
        "showArtist showAlbum showProgress showDuration showRequester showPlatform showQueue showNext showPlayback showIdle transparent")
        .Split(' ').ToHashSet(StringComparer.Ordinal);

    public static readonly ChatTemplate Default = new("""
        {{#if hasTrack}}
        <div class="music-card">
          {{#if artworkUrl}}<img src="{{artworkUrl}}" alt="" />{{/if}}
          <div class="music-info">
            <strong>{{title}}</strong>
            {{#if artist}}<div class="secondary">{{artist}}</div>{{/if}}
            {{#if album}}<div class="secondary">{{album}}</div>{{/if}}
            {{#if showProgress}}<div class="progress"><div style="width: {{progress}}%"></div></div>{{/if}}
            {{#if showDuration}}<div class="times"><span>{{position}}</span><span>{{duration}}</span></div>{{/if}}
            {{#if showPlayback}}{{#if isPaused}}<div class="secondary">Pausada</div>{{/if}}{{#if isBuffering}}<div class="secondary">Carregando</div>{{/if}}{{/if}}
            {{#if requestedBy}}<div class="secondary">Pedido de {{requestedBy}} {{requestedPlatformIcon}}</div>{{/if}}
            {{#if queueCount}}<div class="secondary">{{queueCount}} na fila</div>{{/if}}
            {{#if nextTitle}}<div class="secondary">Próxima: {{nextTitle}}</div>{{/if}}
          </div>
        </div>
        {{/if}}
        {{#if showIdle}}<div class="music-card secondary">Nenhuma música em reprodução</div>{{/if}}
        """, "", """
        .music-card { display:flex; gap:14px; align-items:center; width: min(100%, 640px); padding:14px;
          box-sizing:border-box; border:1px solid #383838; border-radius:14px; background:#151515;
          color:#fff; font:16px/1.4 'Segoe UI',sans-serif; }
        .music-card img { width:clamp(38px, 22vw, 100px); aspect-ratio:1; object-fit:cover; border-radius:8px; }
        .music-info { flex:1; min-width:0; overflow-wrap:anywhere; }
        .music-info strong { font-size:1.2em; }
        .secondary,.times { color:#bdbdbd; font-size:.85em; }
        .progress { height:5px; margin-top:8px; background:#494949; border-radius:12px; overflow:hidden; }
        .progress div { height:100%; background:white; transition:width .2s linear; }
        .times { display:flex; justify-content:space-between; font-variant-numeric:tabular-nums; }
        """);
}

