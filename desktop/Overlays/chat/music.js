(() => {
  const base = location.pathname.replace(/\/$/, "");
  const gallery = base.startsWith("/overlays/music/gallery/");
  const preview = gallery || base.startsWith("/overlays/music/preview/");
  const target = document.getElementById("music-overlay");
  const css = document.createElement("link");
  css.rel = "stylesheet";
  document.head.append(css);
  let template, settings = {}, state = {}, bindings = [], signature, revision;
  let connected = false, receivedAt = performance.now(), pausedAt, generation = 0;
  let sample = 0, sampleTimer, retry = 400;
  let trackKey, shownAt, manualShownAt, lastReveal = 0;
  const samples = [
    { isPlaylistTrack: true, playlistName: "Trilha da live" },
    { isRequested: true, requestedBy: "Alice", requestedPlatform: "twitch", queueCount: 2 },
    { isRequested: true, requestedBy: "Rui", requestedPlatform: "kick", queueCount: 4 },
    { isPlaying: false, isPaused: true }, { isPlaying: false, isBuffering: true }, { artworkUrl: null }, { artist: null },
    { title: "Um título mais longo para testar a quebra de linha no overlay e o redimensionamento" },
    { queueCount: 0 }, { queueCount: 8, nextTitle: "Próxima faixa" }, { hasTrack: false, isPlaying: false }
  ];
  const platform = value => ({ twitch: "Twitch", kick: "Kick" })[value] ?? "";
  function time(milliseconds) {
    if (!Number.isFinite(milliseconds)) return "—:—";
    const seconds = Math.floor(milliseconds / 1000);
    return Math.floor(seconds / 60) + ":" + String(seconds % 60).padStart(2, "0");
  }
  function render() {
    if (!template) return;
    const elapsed = Math.max(0, performance.now() - receivedAt);
    const positionMs = Number.isFinite(state.positionMs)
      ? Math.min(state.durationMs ?? Infinity, state.positionMs + ((connected || preview) && state.isPlaying
        ? elapsed * (state.playbackRate ?? 1) : 0)) : null;
    const show = (key, fallback = true) => settings[key] ?? fallback;
    const values = { ...state, providerIcon: "YouTube Music", requestedPlatformIcon: platform(state.requestedPlatform),
      positionMs, position: time(positionMs), duration: time(state.durationMs),
      progress: state.durationMs > 0 ? Math.max(0, Math.min(100, (positionMs ?? 0) / state.durationMs * 100)) : 0,
      showArtwork: show("artwork"), showArtist: show("artist"), showAlbum: show("album"),
      showProgress: show("progress"), showDuration: show("duration"), showRequester: show("requester"),
      showPlatform: show("platform"), showQueue: show("queue"), showNext: show("next"),
      showPlayback: show("playback"), showIdle: !state.hasTrack && !show("hideEmpty"), transparent: show("transparent") };
    if (!values.showArtwork) values.artworkUrl = values.nextArtworkUrl = null;
    if (!values.showArtist) values.artist = null;
    if (!values.showAlbum) values.album = null;
    if (!values.showRequester) values.requestedBy = values.nextRequestedBy = null;
    if (!values.showPlatform) values.requestedPlatform = values.requestedPlatformIcon = values.nextRequestedPlatform = null;
    if (!values.showQueue) values.queueCount = values.pendingApprovalCount = 0;
    if (!values.showNext) {
      values.nextTitle = values.nextArtist = values.nextArtworkUrl = values.nextRequestedBy = values.nextRequestedPlatform = null;
      values.hasNextTrack = false;
    }
    if (!values.showProgress) values.progress = 0;
    if (!values.showDuration) values.position = values.duration = "";
    const now = performance.now();
    const windowMs = 1000 * (settings.displaySeconds ?? 0);
    const revealed = windowMs > 0 && manualShownAt !== undefined && now - manualShownAt < windowMs;
    const expired = state.hasTrack && windowMs > 0 && !revealed &&
      (shownAt === undefined || now - shownAt >= windowMs);
    const hidden = expired || (!state.hasTrack && show("hideEmpty")) || (show("onlyRequests", false) && !state.isRequested) ||
      (!revealed && state.isPaused && show("hidePaused", false) && pausedAt !== undefined &&
        now - pausedAt >= 1000 * (settings.pauseSeconds ?? 0));
    const visible = String(!hidden);
    if (target.dataset.entrance !== settings.entrance) target.dataset.entrance = settings.entrance ?? "fade";
    if (target.dataset.visible !== visible) {
      target.dataset.visible = visible;
      target.setAttribute("aria-hidden", String(hidden));
    }
    document.body.style.background = hidden || values.transparent ? "transparent" : "#151515";
    const { position, positionMs: ignored, progress, ...structure } = values;
    const conditions = ["position", "positionMs", "progress"].filter(name =>
      template.layout.includes("#if " + name)).map(name => Boolean(values[name]));
    const key = JSON.stringify([structure, conditions]);
    if (key !== signature) {
      signature = key; bindings = [];
      target.replaceChildren(createOverlayTemplate(base, true)(template.layout, values, {}, bindings));
    }
    for (const bind of bindings) bind(values);
  }
  function update(data, reveal = 0, revealedAtMs = 0) {
    const nextTrack = data.hasTrack ? data.trackId || `${data.title ?? ""}:${data.artist ?? ""}` : null;
    if (nextTrack !== trackKey) {
      trackKey = nextTrack;
      shownAt = manualShownAt = undefined;
    }
    if (nextTrack && data.isPlaying && shownAt === undefined) shownAt = performance.now();
    if (reveal && reveal !== lastReveal) {
      lastReveal = reveal;
      const age = Math.max(0, Date.now() - revealedAtMs);
      if (nextTrack && age < 1000 * (settings.displaySeconds ?? 0)) manualShownAt = performance.now() - age;
    }
    pausedAt = data.isPaused ? (pausedAt ?? performance.now()) : undefined;
    receivedAt = performance.now();
    state = data;
    render();
  }
  async function load() {
    const current = ++generation;
    const response = await fetch(base + "/template.json");
    if (!response.ok) throw Error("Template indisponível");
    const result = await response.json();
    if (current !== generation) return;
    template = result.template;
    if (preview) settings = result.settings;
    css.href = base + "/style.css?v=" + current;
    signature = undefined;
    render();
  }
  function renderSample(overrides = {}) {
    const data = { provider: "youtube_music", hasTrack: true, isPlaying: true, durationMs: 212000,
      artworkUrl: "https://i.ytimg.com/vi/CJeGZaKESQs/hqdefault.jpg",
      positionMs: 56000, title: "Faixa de teste", artist: "Artista de teste", album: "Álbum de teste", volume: 50,
      sessionActive: true, requestsEnabled: true, playbackMode: "manual", ...samples[sample], ...overrides };
    shownAt = manualShownAt = undefined;
    update(data);
  }
  async function previewFont(name) {
    if (!/^(?:[a-z0-9_-]{1,64}\/)*[a-z0-9_-]{1,64}\.(woff2?|ttf|otf)$/i.test(name)) return;
    const font = new FontFace("StreamBridgeMusicPreview", "url(" + base + "/assets/" + name + ")");
    try {
      await font.load();
      document.fonts.add(font);
      const sample = document.createElement("p");
      sample.style.cssText = "font: 24px StreamBridgeMusicPreview; color: white; background: #151515; padding: 8px";
      sample.textContent = "Prévia da fonte · Aa Bb Cc 0123";
      target.after(sample);
      setTimeout(() => { sample.remove(); document.fonts.delete(font); }, 3500);
    } catch { /* The draft asset can have been removed since the preview opened. */ }
  }
  function connect() {
    const socket = new WebSocket("ws://" + location.host + base + "/ws");
    socket.onopen = () => { connected = true; retry = 400; };
    socket.onmessage = ({ data }) => {
      const frame = JSON.parse(data);
      if (frame.type === "deleted") { template = null; target.replaceChildren(); return; }
      if (frame.type !== "music.stateChanged") return;
      settings = frame.settings;
      if (revision !== frame.revision || !template) {
        revision = frame.revision;
        void load().catch(() => {});
      }
      update(frame.state, frame.reveal, frame.revealedAtMs);
    };
    socket.onclose = () => {
      if (connected && state.isPlaying && Number.isFinite(state.positionMs))
        state.positionMs = Math.min(state.durationMs ?? Infinity, state.positionMs + (performance.now() - receivedAt) * (state.playbackRate ?? 1));
      connected = false;
      setTimeout(connect, retry);
      retry = Math.min(5000, retry * 2);
    };
  }
  if (!gallery) setInterval(render, 250);
  if (preview) {
    renderSample();
    if (gallery) { void load().catch(() => {}); return; }
    void load().then(() => parent.postMessage({ type: "streambridge-overlay-preview", ready: true }, "https://streambridge.example")).catch(() => {});
    addEventListener("message", event => {
      if (event.source !== parent || event.origin !== "https://streambridge.example") return;
      switch (event.data?.action) {
        case "refresh": void load().catch(() => {}); break;
        case "font": void previewFont(event.data.name); break;
        case "add": sample = (sample + 1) % samples.length; renderSample(); break;
        case "clear": sample = 0; renderSample({ hasTrack: false, isPlaying: false }); break;
        case "sample": if (Number.isInteger(event.data.sample) && samples[event.data.sample]) {
          sample = event.data.sample; renderSample();
        } break;
        case "progress": if (Number.isFinite(event.data.value))
          update({ ...state, positionMs: Math.max(0, Math.min(100, event.data.value)) * state.durationMs / 100 });
          break;
        case "toggle": update({ ...state, isPlaying: !state.isPlaying, isPaused: state.isPlaying }); break;
        case "reveal": manualShownAt = performance.now(); render(); break;
        case "continuous": clearInterval(sampleTimer);
          if (event.data.enabled === true) sampleTimer = setInterval(() => { sample = (sample + 1) % samples.length; renderSample(); }, 4500);
          break;
      }
    });
  } else connect();
})();

