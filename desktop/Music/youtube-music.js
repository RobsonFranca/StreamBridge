(() => {
  if (location.origin !== "https://music.youtube.com" || window !== window.top || !window.chrome?.webview) return;
  const selectors = {
    bar: "ytmusic-player-bar",
    title: ".title",
    artist: ".byline a",
    next: ".next-button, #next-button",
    previous: ".previous-button, #previous-button",
    playlist: "ytmusic-playlist-shelf-renderer, ytmusic-detail-header-renderer, ytmusic-responsive-header-renderer",
    playlistTitle: "ytmusic-detail-header-renderer .title, ytmusic-responsive-header-renderer .title",
    ad: "ytmusic-player .ad-showing, #movie_player.ad-showing"
  };
  let timer;
  let previous = "";
  let observedBar;
  let holdingForRequest = false;
  let preferredVolume;
  const volumeSources = new WeakMap();
  const mediaTracks = new WeakMap();
  const playlistNames = new Map();
  const queueActions = { previous: "previoustrack", next: "nexttrack" };
  const sessionHandlers = new Map();
  const mediaSession = navigator.mediaSession;
  const queueObserver = new MutationObserver(schedule);
  const post = message => window.chrome.webview.postMessage(message);
  if (typeof mediaSession?.setActionHandler === "function") {
    const setActionHandler = mediaSession.setActionHandler;
    // Keep the site's own Media Session registrations available when its toolbar is hidden.
    mediaSession.setActionHandler = function (action, handler) {
      const result = setActionHandler.apply(this, arguments);
      if (this === mediaSession && (action === "previoustrack" || action === "nexttrack")) {
        if (typeof handler === "function") sessionHandlers.set(action, handler);
        else sessionHandlers.delete(action);
        schedule();
      }
      return result;
    };
  }
  const mediaElement = () => Array.from(document.querySelectorAll("video, audio"))
    .filter(media => media.currentSrc && media.readyState > 0)
    .sort((left, right) => Number(left.paused) - Number(right.paused))[0] ?? null;
  function restoreVolume(media) {
    if (preferredVolume === undefined || !media || volumeSources.get(media) === media.currentSrc) return;
    volumeSources.set(media, media.currentSrc);
    media.volume = preferredVolume;
  }
  function text(value) {
    return typeof value === "string" && value.trim() ? value.trim().slice(0, 400) : null;
  }
  function mediaNumber(value) { return Number.isFinite(value) ? value : null; }
  function controlButton(bar, operation) {
    if (!bar) return null;
    const disabled = ":disabled, [disabled], [aria-disabled='true'], [hidden], [inert]";
    for (const control of bar.querySelectorAll(selectors[operation])) {
      if (control.closest(disabled)) continue;
      const button = control.matches("button, [role='button']")
        ? control : control.querySelector("button, [role='button']") ?? control;
      if (!button.closest(disabled)) return button;
    }
    return null;
  }

  function playerBar() {
    const bar = document.querySelector(selectors.bar);
    if (bar !== observedBar) {
      queueObserver.disconnect();
      observedBar = bar;
      if (bar) queueObserver.observe(bar, { subtree: true, childList: true, attributes: true,
        attributeFilter: ["disabled", "aria-disabled", "hidden", "inert"] });
    }
    return bar;
  }

  function queueControl(bar, operation) {
    const button = controlButton(bar, operation);
    if (button) return () => button.click();
    const action = queueActions[operation];
    const handler = sessionHandlers.get(action);
    return handler ? () => handler({ action }) : null;
  }

  function snapshot() {
    const url = new URL(location.href);
    const app = document.querySelector("ytmusic-app");
    const bar = playerBar();
    const media = mediaElement();
    const ad = Boolean(document.querySelector(selectors.ad));
    if (!ad) restoreVolume(media);
    const metadata = navigator.mediaSession?.metadata;
    const titleLink = bar?.querySelector(selectors.title);
    const trackHref = titleLink?.closest("a")?.getAttribute("href");
    const playingUrl = trackHref ? new URL(trackHref, location.origin) : url;
    const trackId = playingUrl.origin === location.origin && (trackHref || playingUrl.pathname === "/watch")
      ? playingUrl.searchParams.get("v") : null;
    if (media) {
      if (ad) mediaTracks.delete(media);
      else if (trackId && !media.paused && !media.ended) mediaTracks.set(media, trackId);
    }
    const list = url.searchParams.get("list");
    const opened = url.pathname === "/playlist" && list && document.querySelector(selectors.playlist)
      ? { id: list, name: text(document.querySelector(selectors.playlistTitle)?.textContent) } : null;
    if (opened?.name) {
      playlistNames.set(opened.id, opened.name);
      if (playlistNames.size > 32) playlistNames.delete(playlistNames.keys().next().value);
    }
    const playingId = media && playingUrl.pathname === "/watch" && trackId
      ? playingUrl.searchParams.get("list") ?? (url.pathname === "/watch" && url.searchParams.get("v") === trackId ? list : null)
      : null;
    const playing = playingId && !playingId.startsWith("RD") ? { id: playingId, name: playlistNames.get(playingId) ?? null } : null;
    const capabilities = [];
    if (media && !ad) {
      capabilities.push("play", "pause", "togglePlayback", "setVolume", "setMuted");
      if (Number.isFinite(media.duration) && media.duration > 0 && media.seekable.length) capabilities.push("seek");
    }
    if (!ad) for (const action of Object.keys(queueActions)) if (queueControl(bar, action)) capabilities.push(action);
    const artworks = metadata?.artwork ?? [];
    return {
      ready: Boolean(app), trackId: ad ? null : trackId,
      title: ad ? null : text(metadata?.title) ?? text(titleLink?.textContent),
      artist: ad ? null : text(metadata?.artist) ?? text(bar?.querySelector(selectors.artist)?.textContent),
      album: ad ? null : text(metadata?.album),
      artwork: ad ? null : artworks.at(-1)?.src?.slice(0, 2048) ?? null,
      duration: ad ? null : mediaNumber(media?.duration), position: ad ? null : mediaNumber(media?.currentTime),
      paused: ad ? null : media ? media.paused || media.ended : null,
      ended: !ad && media?.ended === true,
      buffering: ad || !media ? null : !media.paused && !media.ended && media.readyState < 3,
      volume: ad ? null : mediaNumber(media?.volume), muted: ad ? null : media?.muted ?? null,
      rate: ad ? null : mediaNumber(media?.playbackRate), opened, playing: ad ? null : playing,
      capabilities, adPlaying: ad, mediaError: Boolean(media?.error || document.querySelector("video, audio")?.error)
    };
  }

  function report() {
    const state = snapshot();
    const signature = JSON.stringify(state);
    if (signature === previous) return;
    previous = signature;
    post({ type: "state", state });
  }

  function schedule() {
    if (timer) return;
    timer = setTimeout(() => { timer = undefined; report(); }, 85);
  }

  // Capture media events at document level so a replacement media element needs no new listeners.
  for (const name of ["play", "pause", "playing", "waiting", "seeked", "loadedmetadata",
    "durationchange", "ended", "volumechange", "ratechange", "error"]) {
    document.addEventListener(name, event => {
      if (!(event.target instanceof HTMLMediaElement)) return;
      if (holdingForRequest && (name === "play" || name === "playing")) event.target.pause();
      if (name === "ended" && !document.querySelector(selectors.ad)) {
        const id = mediaTracks.get(event.target);
        mediaTracks.delete(event.target);
        if (id) post({ type: "ended", trackId: id });
      }
      schedule();
    }, true);
  }
  document.addEventListener("yt-navigate-finish", schedule);
  document.addEventListener("DOMContentLoaded", schedule, { once: true });
  document.addEventListener("visibilitychange", schedule);
  setInterval(report, 2000);

  Object.defineProperty(window, "streamBridgeYtmControl", { value(operation, value) {
    if (location.origin !== "https://music.youtube.com") return false;
    if (operation === "releasePlayback" || operation === "advanceAfterRequest") {
      holdingForRequest = false;
      // The desktop ignored snapshots while this tab was in the background.
      previous = "";
      schedule();
      if (document.querySelector(selectors.ad)) return false;
      if (operation === "advanceAfterRequest" || value === true && mediaElement()?.ended) {
        const next = queueControl(playerBar(), "next");
        if (next) { next(); schedule(); return true; }
        if (mediaElement()?.ended) return false;
      }
      if (value !== true) return true;
      operation = "play";
    }
    if (operation === "restoreVolume") {
      if (!Number.isInteger(value) || value < 0 || value > 100) return false;
      preferredVolume = value / 100;
      const media = mediaElement();
      volumeSources.delete(media);
      if (!document.querySelector(selectors.ad)) restoreVolume(media);
      schedule();
      return true;
    }
    if (document.querySelector(selectors.ad)) return false;
    if (operation === "pauseForRequest") {
      holdingForRequest = true;
      const media = [...document.querySelectorAll("video, audio")];
      const playback = media.some(element => !element.paused && !element.ended) ? "playing" :
        media.some(element => element.ended) ? "ended" : "paused";
      for (const element of media) element.pause();
      schedule();
      return playback;
    }
    if (Object.hasOwn(queueActions, operation)) {
      const control = queueControl(playerBar(), operation);
      try {
        control?.();
        return Boolean(control);
      } finally {
        schedule();
      }
    }
    const media = mediaElement();
    if (!media) return false;
    const play = () => {
      void media.play().catch(() => post({ type: "playBlocked", state: null }));
    };
    switch (operation) {
      case "play": play(); break;
      case "pause": media.pause(); break;
      case "togglePlayback": if (media.paused || media.ended) play(); else media.pause(); break;
      case "seek":
        if (!Number.isFinite(value) || value < 0 || !Number.isFinite(media.duration) ||
            value > media.duration * 1000 || !media.seekable.length) return false;
        media.currentTime = value / 1000;
        break;
      case "setVolume":
        if (!Number.isInteger(value) || value < 0 || value > 100) return false;
        preferredVolume = value / 100;
        volumeSources.set(media, media.currentSrc);
        media.volume = preferredVolume;
        break;
      case "setMuted":
        if (typeof value !== "boolean") return false;
        media.muted = value;
        break;
      default: return false;
    }
    schedule();
    return true;
  } });
})();
