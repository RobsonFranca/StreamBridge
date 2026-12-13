using System.Text.Json;
using StreamBridge.Desktop.Bridge;
using StreamBridge.Desktop.Diagnostics;

namespace StreamBridge.Desktop.Music;

internal sealed class MusicService : IDisposable
{
    private readonly IMusicProvider provider;
    private readonly string file;
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };
    private MusicPreferences preferences;
    private MusicState previous = new();
    public event Action<string, object>? Event;
    public event Action<MusicState>? StateChanged;
    public MusicState State => provider.State;
    public event Action<string>? TrackEnded
    {
        add => provider.TrackEnded += value;
        remove => provider.TrackEnded -= value;
    }
    public event Action? RequestPlayBlocked
    {
        add => provider.RequestPlayBlocked += value;
        remove => provider.RequestPlayBlocked -= value;
    }

    public async Task OpenTrackAsync(string id)
    {
        await provider.InitializeAsync();
        await provider.OpenTrackAsync(id);
    }
    public Task CloseRequestAsync(bool advance = false) => provider.CloseRequestAsync(advance);
    public Func<string, Task>? QueueNavigation { get; set; }
    public Task PlaybackAsync(string operation) => provider.ControlAsync(operation);
    public Task SeekToStartAsync() => provider.ControlAsync("seek", 0);
    public async Task ChangeVolumeAsync(int volume)
    {
        if (volume is < 0 or > 100) throw Invalid("Volume deve estar entre 0 e 100.");
        await provider.ControlAsync("setVolume", volume);
        if (preferences.Volume != volume) Save(preferences with { Volume = volume });
        provider.PreferredVolume = volume;
    }

    public MusicService(IMusicProvider provider, string profile)
    {
        this.provider = provider;
        file = Path.Combine(profile, "music-settings.v1.json");
        preferences = Read();
        provider.PreferredVolume = preferences.Volume;
        provider.Changed += OnChanged;
        provider.Error += OnError;
    }

    private MusicPreferences Read()
    {
        try
        {
            var loaded = JsonSerializer.Deserialize<MusicPreferences>(File.ReadAllText(file), Json);
            if (loaded is null) return new();
            return loaded with {
                PanelWidth = Math.Clamp(loaded.PanelWidth, 220, 600),
                MiniPlayer = ValidMini(loaded.MiniPlayer) ? loaded.MiniPlayer : "compact",
                Volume = loaded.Volume is >= 0 and <= 100 ? loaded.Volume : null,
                SelectedPlaylist = loaded.SelectedPlaylist is { } list && provider.IsValidPlaylist(list) ? list : null
            };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            if (error is not (FileNotFoundException or DirectoryNotFoundException))
                DiagnosticLog.Record(DiagnosticEvent.Player_StorageFailed, error);
            return new();
        }
    }

    private void Save(MusicPreferences next)
    {
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(temp, JsonSerializer.Serialize(next, Json));
            File.Move(temp, file, overwrite: true);
            preferences = next;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            DiagnosticLog.Record(DiagnosticEvent.Player_StorageFailed, error);
            throw new BridgeException("MUSIC_SETTINGS_ERROR", "Não foi possível salvar as preferências de música.");
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private void OnChanged(MusicState state)
    {
        var last = previous;
        previous = state;
        StateChanged?.Invoke(state);
        Event?.Invoke("music.stateChanged", state);
        if (last.Track != state.Track) Event?.Invoke("music.trackChanged", state);
        if (last.IsPlaying != state.IsPlaying || last.IsPaused != state.IsPaused ||
            last.IsBuffering != state.IsBuffering || last.Volume != state.Volume || last.IsMuted != state.IsMuted)
            Event?.Invoke("music.playbackChanged", state);
        if (last.OpenedPlaylist != state.OpenedPlaylist || last.PlayingPlaylist != state.PlayingPlaylist)
            PublishPlaylist();
        if (last.Status != state.Status)
        {
            DiagnosticLog.Record(DiagnosticEvent.Player_ConnectionChanged);
            Event?.Invoke("music.connectionChanged", state);
        }
    }

    private void OnError(string message)
    {
        DiagnosticLog.Record(DiagnosticEvent.Player_Failed);
        Event?.Invoke("music.error", new { message });
    }
    private void PublishPlaylist() => Event?.Invoke("music.playlistChanged", new {
        provider.State.OpenedPlaylist, provider.State.PlayingPlaylist, preferences.SelectedPlaylist
    });

    public void Register(BridgeMethodRegistry methods)
    {
        methods.Register("music.initialize", async (p, _) => {
            RequireEmpty(p);
            await provider.InitializeAsync();
            return Wire(provider.State);
        });
        methods.Register("music.getState", (p, _) => Empty(p, () => provider.State));
        methods.Register("music.getCapabilities", (p, _) => Empty(p, () => provider.State.Capabilities ?? []));
        methods.Register("music.getOpenedPlaylist", (p, _) => Empty(p, () => provider.State.OpenedPlaylist));
        methods.Register("music.getSelectedPlaylist", (p, _) => Empty(p, () => preferences.SelectedPlaylist));
        methods.Register("music.getPreferences", (p, _) => Empty(p, () => preferences));
        methods.Register("music.selectPlaylist", (p, _) => Empty(p, () => {
            var opened = provider.State.OpenedPlaylist ?? throw Invalid("Abra uma playlist no YouTube Music primeiro.");
            Save(preferences with { SelectedPlaylist = opened });
            PublishPlaylist();
            return opened;
        }));
        methods.Register("music.clearSelectedPlaylist", (p, _) => Empty(p, () => {
            Save(preferences with { SelectedPlaylist = null });
            PublishPlaylist();
            return null;
        }));
        methods.Register("music.setPreferences", (p, _) => {
            var next = Read<PreferenceChange>(p);
            if (next.PanelWidth is < 220 or > 600 || !ValidMini(next.MiniPlayer))
                throw Invalid("Preferências de música inválidas.");
            Save(preferences with { PanelWidth = next.PanelWidth, PanelCollapsed = next.PanelCollapsed, MiniPlayer = next.MiniPlayer });
            return ValueTask.FromResult(Wire(preferences));
        });
        methods.Register("music.setBounds", (p, _) => {
            var bounds = Read<MusicBounds>(p);
            if (!double.IsFinite(bounds.X) || !double.IsFinite(bounds.Y) ||
                !double.IsFinite(bounds.Width) || !double.IsFinite(bounds.Height) || !double.IsFinite(bounds.Scale) ||
                bounds.X is < -12000 or > 12000 || bounds.Y is < -12000 or > 12000 ||
                bounds.Width is < 0 or > 12000 || bounds.Height is < 0 or > 12000 || bounds.Scale is < .25 or > 8)
                throw Invalid("Área de visualização inválida.");
            provider.SetBounds(bounds);
            return ValueTask.FromResult<object?>(null);
        });
        methods.Register("music.navigate", (p, _) => Empty(p, () => { provider.Navigate(); return null; }));
        methods.Register("music.reload", (p, _) => Empty(p, () => { provider.Reload(); return null; }));
        methods.Register("music.openInBrowser", (p, _) => Empty(p, () => { provider.OpenInBrowser(); return null; }));

        foreach (var operation in new[] { "play", "pause", "togglePlayback", "next", "previous" })
            methods.Register("music." + operation, async (p, _) => {
                RequireEmpty(p);
                if (operation is "next" or "previous" && QueueNavigation is { } navigate) await navigate(operation);
                else await provider.ControlAsync(operation);
                return null;
            });
        methods.Register("music.seek", async (p, _) => {
            var value = Read<SeekRequest>(p).PositionMs;
            if (value < 0 || provider.State.DurationMs is not { } duration || value > duration)
                throw Invalid("Posição fora da duração disponível.");
            await provider.ControlAsync("seek", value);
            return null;
        });
        methods.Register("music.setVolume", async (p, _) => {
            var volume = Read<VolumeRequest>(p).Volume;
            await ChangeVolumeAsync(volume);
            return null;
        });
        methods.Register("music.setMuted", async (p, _) => {
            await provider.ControlAsync("setMuted", Read<MuteRequest>(p).Muted);
            return null;
        });
    }

    private sealed record PreferenceChange(int PanelWidth, bool PanelCollapsed, string MiniPlayer);
    private sealed record SeekRequest([property: System.Text.Json.Serialization.JsonRequired] long PositionMs);
    private sealed record VolumeRequest([property: System.Text.Json.Serialization.JsonRequired] int Volume);
    private sealed record MuteRequest([property: System.Text.Json.Serialization.JsonRequired] bool Muted);

    private static bool ValidMini(string? mode) => mode is "compact" or "hidden";
    private static BridgeException Invalid(string message) => new("INVALID_PARAMS", message);
    private static T Read<T>(JsonElement parameters)
    {
        try { return parameters.Deserialize<T>(Json) ?? throw Invalid("Parâmetros inválidos."); }
        catch (JsonException) { throw Invalid("Parâmetros inválidos."); }
    }
    private static void RequireEmpty(JsonElement parameters)
    {
        if (parameters.EnumerateObject().Any()) throw Invalid("Este método não aceita parâmetros.");
    }
    private static ValueTask<object?> Empty(JsonElement parameters, Func<object?> action)
    {
        RequireEmpty(parameters);
        return ValueTask.FromResult(Wire(action()));
    }
    private static object? Wire(object? value) => value is null ? null : JsonSerializer.SerializeToElement(value, Json);

    public void Dispose()
    {
        provider.Changed -= OnChanged;
        provider.Error -= OnError;
        provider.Dispose();
    }
}
