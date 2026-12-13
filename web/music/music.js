(() => {
  const bridge = window.StreamBridge;
  const get = id => document.getElementById(id);
  const musicPage = get("music-page");
  const chatPage = get("chat-page");
  const surface = get("music-surface");
  const panel = get("music-panel");
  const divider = get("music-divider");
  const start = get("music-start");
  const errorDisplay = get("music-error");
  const mode = get("music-mini-mode");
  const collapse = get("music-collapse");
  const mini = document.createElement("section");
  mini.className = "music-mini";
  mini.hidden = true;
  mini.setAttribute("aria-label", "Mini player do YouTube Music");
  get("chat-accessories").prepend(mini);
  const showMini = document.createElement("button");
  showMini.type = "button";
  showMini.className = "music-show-mini";
  showMini.textContent = "Mostrar mini player";
  showMini.hidden = true;
  chatPage.querySelector(".connection-info").append(showMini);

  const states = {
    not_initialized: "Player fechado", loading: "Carregando YouTube Music…",
    ready: "Player conectado", sign_in: "Login do Google aberto",
    error: "Player indisponível"
  };
  const sources = ["expanded", "compact", "hidden"];
  let state = { status: "not_initialized" };
  let previousStatus;
  let preferences = { panelWidth: 292, panelCollapsed: false, miniPlayer: "compact" };
  let requested = false;
  let enabled = false;
  let lastBounds;
  let frame;
  let dragging;
  let latestUpdate = 0;
  let progressTimer;

  function openMusic() { document.querySelector('#module-nav [data-module="music"]').click(); }
  get("music-connections-open").onclick = openMusic;
  showMini.onclick = () => savePreferences({ miniPlayer: "compact" });

  function displayError(message) {
    errorDisplay.textContent = message || "";
    errorDisplay.hidden = !message;
    for (const controls of players) {
      if (!controls.feedback) continue;
      controls.feedback.textContent = message || "";
      controls.feedback.hidden = !message;
    }
    scheduleBounds();
  }

  async function action(method, parameters = {}) {
    try {
      displayError("");
      return await bridge.invoke("music." + method, parameters);
    } catch (error) {
      displayError(error.message);
      return undefined;
    }
  }

  const glyph = {
    previous: "M5 5v14m14-14-10 7 10 7V5Z", next: "M19 5v14M5 5l10 7-10 7V5Z",
    play: "m8 5 11 7-11 7V5Z", pause: "M9 5v14m6-14v14",
    sound: "M3 9h4l5-4v14l-5-4H3zm13 0a4 4 0 0 1 0 6m3-9a8 8 0 0 1 0 12",
    silent: "M3 9h4l5-4v14l-5-4H3zm13 0 5 6m0-6-5 6"
  };
  function icon(button, shape, title) {
    const ns = "http://www.w3.org/2000/svg";
    if (button.dataset.shape !== shape) {
      const svg = document.createElementNS(ns, "svg");
      svg.setAttribute("viewBox", "0 0 24 24");
      svg.setAttribute("aria-hidden", "true");
      svg.setAttribute("class", "ui-icon");
      const path = document.createElementNS(ns, "path");
      path.setAttribute("d", glyph[shape]);
      svg.append(path);
      button.replaceChildren(svg);
      button.dataset.shape = shape;
    }
    if (button.getAttribute("aria-label") !== title) button.setAttribute("aria-label", title);
    button.title = button.disabled ? title + " · indisponível" : title;
  }

  function mountPlayer(root, inChat) {
    const card = document.createElement("div");
    card.className = "music-controls";
    card.innerHTML = `
      <div class="music-track">
        <${inChat ? 'button type="button" data-open-art aria-label="Abrir Músicas" title="Abrir Músicas"' : "div"} class="music-artwork"><img alt="" referrerpolicy="no-referrer" hidden><span aria-hidden="true">♫</span></${inChat ? "button" : "div"}>
        <div class="music-track-info">
          <strong data-track></strong><p class="hint" data-artist></p>
          <p class="hint music-extra" data-album></p>
        </div>
        <div class="music-transport" role="group" aria-label="Reprodução">
          <button class="secondary" type="button" data-previous disabled></button>
          <button class="secondary" type="button" data-play disabled></button>
          <button class="secondary" type="button" data-next disabled></button>
        </div>
      </div>
      <div class="music-extra">
        <div class="music-progress">
          <input data-position type="range" aria-label="Posição na faixa" min="0" max="1" value="0" disabled>
          <div class="track-time"><span data-elapsed>—:—</span><span data-duration>—:—</span></div>
        </div>
        <div class="music-sound">
          <label>Volume <input data-volume type="range" min="0" max="100" value="0" disabled></label>
          <button data-muted class="secondary" type="button" disabled>Silenciar</button>
        </div>
        <p class="hint" data-playback></p>
        <p class="hint" data-playing></p>
      </div>
      ${inChat ? `<div class="action-row music-mini-actions">
        <button type="button" class="secondary" data-open-music>Músicas</button>
        <label class="module-field music-mini-picker">
          <select data-mode aria-label="Exibição do mini player">
            <option value="expanded">Expandido</option>
            <option value="compact">Compacto</option>
            <option value="hidden">Oculto</option>
          </select>
        </label>
      </div><p class="hint music-error" data-error hidden role="status"></p>` : ""}
    `;
    root.append(card);
    const find = key => card.querySelector("[data-" + key + "]");
    const ui = {
      root, inChat, track: find("track"), artist: find("artist"), album: find("album"), play: find("play"),
      previous: find("previous"), next: find("next"), position: find("position"), elapsed: find("elapsed"),
      duration: find("duration"), volume: find("volume"), muted: find("muted"), playing: find("playing"),
      playback: find("playback"), art: card.querySelector("img"), artworkPlaceholder: card.querySelector(".music-artwork span"),
      feedback: find("error")
    };
    ui.art.addEventListener("error", () => {
      ui.art.hidden = true;
      ui.artworkPlaceholder.hidden = false;
    });
    for (const command of ["previous", "next"]) ui[command].onclick = () => void action(command);
    ui.play.onclick = () => void action("togglePlayback");
    ui.position.oninput = () => updatePosition(ui, ui.position.valueAsNumber * 1000);
    ui.position.onchange = () => void action("seek", { positionMs: Math.round(ui.position.valueAsNumber * 1000) });
    ui.volume.onchange = () => void action("setVolume", { volume: ui.volume.valueAsNumber });
    ui.muted.onclick = () => void action("setMuted", { muted: state.isMuted !== true });
    if (inChat) {
      find("open-art").onclick = openMusic;
      find("open-music").onclick = openMusic;
      ui.mode = find("mode");
      ui.mode.onchange = () => void savePreferences({ miniPlayer: ui.mode.value });
    }
    icon(ui.previous, "previous", "Anterior");
    icon(ui.next, "next", "Próxima");
    icon(ui.play, "play", "Reproduzir");
    return ui;
  }

  const players = [mountPlayer(get("music-controls"), false), mountPlayer(mini, true)];
  let queueNavigation = [];
  function renderNavigation(ui, capabilities) {
    for (const command of ["previous", "next"]) {
      ui[command].disabled = state.adPlaying === true || (!capabilities.includes(command) && !queueNavigation.includes(command));
      icon(ui[command], command, command === "previous" ? "Anterior" : "Próxima");
    }
  }
  function formatTime(ms) {
    if (!Number.isFinite(ms)) return "—:—";
    const seconds = Math.max(0, Math.floor(ms / 1000));
    return Math.floor(seconds / 60) + ":" + String(seconds % 60).padStart(2, "0");
  }
  function playlistLabel(playlist) { return playlist ? playlist.name || playlist.id : "—"; }
  function assign(element, value) { if (element.textContent !== value) element.textContent = value; }
  function updatePosition(ui, position) {
    assign(ui.elapsed, formatTime(position));
    ui.position.value = String((position ?? 0) / 1000);
    const fill = ui.position.valueAsNumber / Number(ui.position.max) * 100;
    ui.position.style.setProperty("--music-progress-fill", (Number.isFinite(fill) ? fill : 0) + "%");
  }

  function renderTrack() {
    const track = state.track;
    const cap = new Set(state.capabilities);
    for (const ui of players) {
      assign(ui.track, track?.title ?? "Nenhuma faixa em reprodução");
      ui.track.title = track?.title ?? "";
      assign(ui.artist, track?.artist ?? "");
      assign(ui.album, track?.album ?? "");
      if (ui.art.dataset.url !== (track?.artworkUrl ?? "")) {
        ui.art.dataset.url = track?.artworkUrl ?? "";
        if (track?.artworkUrl) ui.art.src = track.artworkUrl;
        else ui.art.removeAttribute("src");
        ui.art.hidden = !track?.artworkUrl;
        ui.artworkPlaceholder.hidden = Boolean(track?.artworkUrl);
      }
      renderNavigation(ui, state.capabilities ?? []);
      ui.play.disabled = !cap.has("togglePlayback");
      icon(ui.play, state.isPaused === false ? "pause" : "play", state.isPaused === false ? "Pausar" : "Reproduzir");
      ui.position.disabled = !cap.has("seek");
      ui.position.max = Number.isFinite(state.durationMs) ? String(state.durationMs / 1000) : "1";
      ui.position.step = "0.1";
      ui.volume.disabled = !cap.has("setVolume");
      if (ui.volume !== document.activeElement) ui.volume.value = String(state.volume ?? 0);
      ui.muted.disabled = !cap.has("setMuted");
      const muteLabel = state.isMuted ? "Restaurar som" : "Silenciar";
      if (ui.inChat) icon(ui.muted, state.isMuted ? "silent" : "sound", muteLabel);
      else assign(ui.muted, muteLabel);
      assign(ui.playback, state.isBuffering ? "Carregando faixa…" :
        state.isPlaying ? "Reproduzindo" : state.isPaused ? "Pausado" : "");
      assign(ui.playing, state.playingPlaylist ? "Em reprodução: " + playlistLabel(state.playingPlaylist) : "");
      ui.playing.hidden = !state.playingPlaylist;
      assign(ui.duration, formatTime(state.durationMs));
    }
    tick();
  }

  function tick() {
    if ((!requested || musicPage.hidden) && (mini.hidden || chatPage.hidden)) return;
    const position = Number.isFinite(state.positionMs) ? Math.min(state.durationMs ?? Infinity,
      state.positionMs + (state.isPlaying ? (performance.now() - latestUpdate) * (state.playbackRate ?? 1) : 0)) : null;
    for (const ui of players) {
      if (ui.position !== document.activeElement) {
        updatePosition(ui, position);
      }
    }
  }


  function accept(next) {
    state = next;
    latestUpdate = performance.now();
    requested ||= next.status !== "not_initialized";
    const requestTabOpen = next.requestTabOpen === true;
    get("music-browser-tabs").hidden = !requested;
    get("music-request-tab").hidden = !requestTabOpen;
    get("music-main-tab").setAttribute("aria-current", requestTabOpen ? "false" : "true");
    get("music-request-tab").setAttribute("aria-current", requestTabOpen ? "true" : "false");
    const tabTitle = next.track?.title ? "Pedido · " + next.track.title : "Pedido musical";
    assign(get("music-request-tab-title"), tabTitle);
    get("music-request-tab-title").title = tabTitle;
    const message = next.error || states[next.status] || "Player indisponível";
    assign(get("music-connection"), message);
    assign(get("music-connection-card"), message);
    if (next.status !== previousStatus || next.error) {
      assign(get("music-start-status"), next.status === "not_initialized" ? "Abra o player para pesquisar e ouvir músicas." : message);
      previousStatus = next.status;
    }
    start.disabled = !enabled || next.status === "loading";
    for (const id of ["music-home", "music-reload"]) {
      get(id).disabled = !requested;
    }
    renderTrack();
    showPreferences();
    if (requested && !progressTimer) progressTimer = setInterval(tick, 1000);
    scheduleBounds();
  }

  function showPreferences() {
    musicPage.style.setProperty("--music-panel-width", (dragging?.latest ?? preferences.panelWidth) + "px");
    divider.setAttribute("aria-valuenow", preferences.panelWidth);
    panel.hidden = divider.hidden = preferences.panelCollapsed;
    collapse.setAttribute("aria-expanded", String(!preferences.panelCollapsed));
    collapse.textContent = preferences.panelCollapsed ? "Mostrar painel" : "Recolher painel";
    mode.value = preferences.miniPlayer;
    players[1].mode.value = preferences.miniPlayer;
    mini.dataset.mode = preferences.miniPlayer;
    mini.hidden = !requested || preferences.miniPlayer === "hidden";
    showMini.hidden = !requested || preferences.miniPlayer !== "hidden";
  }

  async function savePreferences(changes) {
    if (!enabled) return;
    const original = preferences;
    const next = { ...preferences, ...changes };
    preferences = next;
    showPreferences();
    scheduleBounds();
    const saved = await action("setPreferences", { panelWidth: next.panelWidth, panelCollapsed: next.panelCollapsed,
      miniPlayer: next.miniPlayer });
    if (!saved && preferences === next) {
      preferences = original;
      showPreferences();
      scheduleBounds();
    }
  }

  function scheduleBounds() {
    if (frame || !enabled) return;
    frame = requestAnimationFrame(() => {
      frame = undefined;
      const entry = surface.getBoundingClientRect();
      const visible = requested && !musicPage.hidden && !dragging &&
        !document.querySelector("dialog[open]") && ["loading", "ready", "sign_in"].includes(state.status);
      const bounds = visible ? { visible: true, x: entry.left, y: entry.top, width: entry.width,
        height: entry.height, scale: devicePixelRatio } : { visible: false };
      const key = JSON.stringify(bounds);
      if (key === lastBounds) return;
      lastBounds = key;
      void bridge.invoke("music.setBounds", bounds).catch(() => { lastBounds = undefined; });
    });
  }

  start.onclick = async () => {
    start.disabled = true;
    const next = await action("initialize");
    if (next) accept(next);
    else start.disabled = false;
  };
  get("music-close-request-tab").onclick = () => void action("requests.return");
  get("music-home").onclick = () => void action("navigate");
  get("music-reload").onclick = async () => {
    if (state.status === "error") {
      const restarted = await action("initialize");
      if (!restarted || restarted.status !== "error") return;
    }
    await action("reload");
  };
  get("music-external").onclick = () => void action("openInBrowser");
  collapse.onclick = () => void savePreferences({ panelCollapsed: !preferences.panelCollapsed });
  mode.onchange = () => { if (sources.includes(mode.value)) void savePreferences({ miniPlayer: mode.value }); };

  function clampWidth(width) { return Math.max(220, Math.min(600, width)); }
  divider.addEventListener("pointerdown", event => {
    if (event.button !== 0) return;
    dragging = { id: event.pointerId, startX: event.clientX, width: panel.offsetWidth, latest: preferences.panelWidth };
    divider.setPointerCapture(event.pointerId);
    scheduleBounds();
  });
  divider.addEventListener("pointermove", event => {
    if (dragging?.id !== event.pointerId) return;
    dragging.latest = clampWidth(dragging.width + dragging.startX - event.clientX);
    musicPage.style.setProperty("--music-panel-width", dragging.latest + "px");
  });
  function finishDrag(event) {
    if (dragging?.id !== event.pointerId) return;
    const panelWidth = dragging.latest;
    dragging = undefined;
    void savePreferences({ panelWidth });
    scheduleBounds();
  }
  divider.addEventListener("pointerup", finishDrag);
  divider.addEventListener("pointercancel", finishDrag);
  divider.addEventListener("keydown", event => {
    if (!["ArrowLeft", "ArrowRight"].includes(event.key)) return;
    event.preventDefault();
    void savePreferences({ panelWidth: clampWidth(preferences.panelWidth + (event.key === "ArrowLeft" ? 24 : -24)) });
  });

  const observer = new ResizeObserver(scheduleBounds);
  observer.observe(surface);
  const visibility = new MutationObserver(scheduleBounds);
  visibility.observe(musicPage, { attributes: true, attributeFilter: ["hidden"] });
  new MutationObserver(records => {
    if (musicPage.hidden) return;
    const hasDialog = node => node instanceof Element && (node.matches("dialog") || node.querySelector("dialog"));
    if (records.some(record => record.target instanceof HTMLDialogElement ||
        Array.from(record.addedNodes).some(hasDialog) || Array.from(record.removedNodes).some(hasDialog))) {
      scheduleBounds();
    }
  }).observe(document.body, { subtree: true, attributes: true, childList: true, attributeFilter: ["open"] });
  window.addEventListener("resize", scheduleBounds);
  document.addEventListener("scroll", scheduleBounds, { capture: true, passive: true });

  bridge.on("music.stateChanged", accept);
  bridge.on("music.navigationChanged", controls => {
    queueNavigation = controls;
    for (const ui of players) renderNavigation(ui, state.capabilities ?? []);
  });
  bridge.on("music.error", data => displayError(data.message));

  void bridge.ready().then(async () => {
    if (!bridge.hasCapability("music.initialize")) {
      assign(get("music-start-status"), "O player está indisponível nesta versão do desktop.");
      return;
    }
    const [stored, initial] = await Promise.all([bridge.invoke("music.getPreferences"), bridge.invoke("music.getState")]);
    preferences = stored;
    enabled = true;
    get("music-external").disabled = false;
    accept(initial);
  }).catch(() => assign(get("music-start-status"), "Comunicação com o aplicativo indisponível."));
})();
