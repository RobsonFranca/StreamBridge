namespace StreamBridge.Desktop.Music;

internal sealed record MusicTrack(string? Id, string? Title, string? Artist, string? Album, string? ArtworkUrl, string? Url);
internal sealed record MusicPlaylist(string Id, string? Name, string Url);
internal sealed record RequestMetadata(string? Title, string? Uploader, string? ArtworkUrl);
internal sealed record MusicState(string Provider = "youtube_music", string Status = "not_initialized",
    MusicTrack? Track = null, long? DurationMs = null, long? PositionMs = null,
    bool? IsPlaying = null, bool? IsPaused = null, bool? IsBuffering = null, int? Volume = null,
    bool? IsMuted = null, double? PlaybackRate = null, DateTimeOffset? UpdatedAt = null,
    MusicPlaylist? OpenedPlaylist = null, MusicPlaylist? PlayingPlaylist = null,
    string[]? Capabilities = null, string? Error = null, bool AdPlaying = false, bool RequestTabOpen = false,
    bool IsEnded = false)
{
    public bool IsConnected => Status == "ready";
    public bool HasTrack => Track is not null;
    public object? RequestedBy => null;
}

internal sealed record MusicPreferences(MusicPlaylist? SelectedPlaylist = null, int PanelWidth = 292,
    bool PanelCollapsed = false, string MiniPlayer = "compact", int? Volume = null);

internal sealed record MusicBounds(bool Visible = false, double X = 0, double Y = 0, double Width = 0,
    double Height = 0, double Scale = 1);

internal interface IMusicProvider : IDisposable
{
    event Action<MusicState>? Changed;
    event Action<string>? Error;
    event Action<string>? TrackEnded;
    event Action? RequestPlayBlocked;
    MusicState State { get; }
    int? PreferredVolume { set; }
    Task InitializeAsync();
    Task ControlAsync(string operation, object? value = null);
    bool IsValidPlaylist(MusicPlaylist playlist);
    void SetBounds(MusicBounds bounds);
    void Navigate();
    Task OpenTrackAsync(string id);
    Task CloseRequestAsync(bool advance = false);
    void Reload();
    void OpenInBrowser();
}
