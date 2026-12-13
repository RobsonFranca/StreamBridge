(() => {
  const main = document.querySelector("main");
  const root = "/overlays/rewards";

  if (!document.body.dataset.action) {
    const frames = new Map();
    let size = { width: 1920, height: 1080 };
    function resize() {
      const scale = Math.min(innerWidth / size.width, innerHeight / size.height);
      main.style.width = size.width + "px";
      main.style.height = size.height + "px";
      main.style.transformOrigin = "top left";
      main.style.transform = "translate(" + (innerWidth - size.width * scale) / 2 + "px," +
        (innerHeight - size.height * scale) / 2 + "px) scale(" + scale + ")";
    }

    function display(frame) {
      size = frame;
      resize();
      const keep = new Set(frame.runs.map(run => run.id));
      for (const [id, element] of frames) if (!keep.has(id)) { element.remove(); frames.delete(id); }
      for (const run of frame.runs) {
        if (frames.has(run.id)) continue;
        const element = document.createElement("iframe");
        element.title = "Alerta de resgate";
        element.setAttribute("sandbox", "allow-scripts allow-same-origin");
        element.setAttribute("allow", "autoplay");
        element.src = root + "/action/" + run.id + "/";
        Object.assign(element.style, {
          left: run.x + "px", top: run.y + "px", width: run.width + "px", height: run.height + "px"
        });
        frames.set(run.id, element);
        main.append(element);
      }
    }

    let delay = 300;
    function connect() {
      const socket = new WebSocket("ws://" + location.host + root + "/ws");
      socket.onopen = () => { delay = 300; };
      socket.onmessage = event => {
        try { display(JSON.parse(event.data)); } catch { /* Wait for the next snapshot. */ }
      };
      socket.onclose = () => {
        display({ ...size, runs: [] });
        setTimeout(connect, delay);
        delay = Math.min(delay * 2, 5000);
      };
    }
    addEventListener("resize", resize);
    connect();
    return;
  }

  const animations = {
    fade: [{ opacity: 0 }, { opacity: 1 }],
    zoom: [{ opacity: 0, transform: "scale(.68)" }, { opacity: 1, transform: "scale(1)" }],
    slide: [{ opacity: 0, transform: "translateY(38px)" }, { opacity: 1, transform: "translateY(0)" }]
  };
  const tokens = /\{\{\s*(user|reward|platform|cost|userInput|actionName|message)\s*\}\}/g;
  const media = [];
  let exitTimer, stopTimer;
  function stop() {
    clearTimeout(exitTimer);
    clearTimeout(stopTimer);
    for (const item of media) {
      item.pause();
      item.removeAttribute("src");
      item.load();
    }
    main.replaceChildren();
  }
  addEventListener("pagehide", stop, { once: true });

  void fetch("frame.json").then(response => {
    if (!response.ok) throw Error();
    return response.json();
  }).then(frame => {
    const effect = frame.effect;
    const elapsed = frame.started ? Math.max(0, Date.now() - Date.parse(frame.started)) : 0;
    const duration = effect.duration * 1000;
    if (elapsed >= duration) return;
    const volume = frame.volume / 100;
    function addMedia(type, file, level) {
      if (!file) return;
      const node = document.createElement(type);
      if (type === "img") node.alt = "";
      if (type === "video" || type === "audio") {
        node.playsInline = true;
        node.volume = frame.muted ? 0 : level / 100 * volume;
        node.muted = node.volume === 0;
        node.loop = effect.loop;
        if (elapsed > 0) node.addEventListener("loadedmetadata", () => {
          if (Number.isFinite(node.duration) && node.duration > 0) {
            const point = elapsed / 1000;
            node.currentTime = node.loop ? point % node.duration : Math.min(point, node.duration);
          }
        }, { once: true });
        media.push(node);
      }
      node.src = "assets/" + encodeURIComponent(file);
      node.className = "reward-media";
      if (type !== "audio") {
        Object.assign(node.style, { position: "absolute", inset: "0", width: "100%", height: "100%",
          objectFit: effect.keepRatio ? "contain" : "fill", opacity: effect.opacity / 100 });
      }
      main.append(node);
      if (type !== "img" && !frame.muted) void node.play().catch(() => {});
    }

    if (!frame.audioOnly && effect.visual)
      addMedia(/\.(mp4|webm)$/i.test(effect.visual) ? "video" : "img", effect.visual, effect.videoVolume);
    if (effect.audio && !frame.muted) addMedia("audio", effect.audio, effect.audioVolume);

    if (!frame.audioOnly) {
      const values = {
        user: effect.showUser ? frame.user : "", reward: frame.reward,
        platform: effect.showPlatform ? frame.platform : "", cost: frame.cost, userInput: frame.userInput,
        actionName: frame.name
      };
      values.message = effect.showMessage ? effect.message.replace(tokens, (_, key) => String(values[key] ?? "")) : "";
      const text = document.createElement("div");
      text.className = "reward-content";
      Object.assign(text.style, { position: "relative", zIndex: "1" });
      if (effect.html) text.append(createOverlayTemplate(location.pathname.replace(/\/$/, ""))(effect.html, values));
      else {
        Object.assign(text.style, {
          color: "white", font: "bold clamp(16px, 6vw, 32px)/1.25 system-ui", padding: "8px",
          textAlign: "center", textShadow: "0 1px 5px black", whiteSpace: "pre-wrap", overflowWrap: "anywhere"
        });
        if (values.message) text.append(Object.assign(document.createElement("div"), { textContent: values.message }));
        const detail = [values.user, values.platform].filter(Boolean).join(" · ");
        if (detail) text.append(Object.assign(document.createElement("div"), { textContent: detail }));
      }
      main.append(text);
    }
    if (frame.muted) return;
    const ms = Math.min(effect.animationMs, duration / 2);
    if (elapsed < ms && animations[effect.entrance]) main.animate(animations[effect.entrance], { duration: ms });
    if (ms && animations[effect.exit]) exitTimer = setTimeout(() =>
      main.animate([...animations[effect.exit]].reverse(), { duration: ms, fill: "forwards" }),
      Math.max(0, duration - elapsed - ms));
    stopTimer = setTimeout(stop, duration - elapsed);
  }).catch(stop);
})();
