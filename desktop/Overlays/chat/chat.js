(() => {
  const chat = document.getElementById("overlay-chat");
  const base = location.pathname.replace(/\/$/, "");
  const custom = base !== "/overlays/chat";
  const gallery = base.startsWith("/overlays/chat/gallery/");
  const preview = gallery || base.startsWith("/overlays/chat/preview/");
  let engine;
  let stylesheet;
  let templateRequest = 0;
  let samples = [];
  let sampleIndex = 0;
  let continuous;
  let assetPreview;
  let settings = { platforms: "both", fontSize: 24, showPlatform: true, showBadges: true,
    transparent: true, duration: 25, maxMessages: 12 };
  const entries = [];
  const imageHosts = new Set(["static-cdn.jtvnw.net", "cdn.betterttv.net",
    "files.kick.com", "cdn.kick.com", "images.kick.com", "assets.twitch.tv", "static.kick.com", "ext.cdn.kick.com"]);
  const platforms = {
    twitch: { label: "Twitch", icon: "https://assets.twitch.tv/assets/favicon-32-5c61aa63605bca4f740d.png" },
    kick: { label: "Kick", icon: "https://static.kick.com/kick-logo-k.svg" }
  };
  // A few defaults also cover old events without a version or custom subscriber art.
  const defaultTwitchBadges = {
    broadcaster: "5527c58c-fb7d-422d-b71b-f309dcb85cc1",
    moderator: "3267646d-33f0-4b17-b3df-f923a41db1d0",
    vip: "b817aba4-fad8-49e2-b88a-7cc744dfa6ec",
    founder: "511b78a9-ab37-472f-9569-457753bbe7d3",
    subscriber: "5d9f2208-5dd8-11e7-8513-2ff4adfae661",
    staff: "d97c37bd-a6f5-4c38-8f57-4e4bef88af34",
    partner: "d12a2e27-16f6-41d0-ab77-b780518f00a3",
    premium: "bbbe0db0-a598-423e-86d0-f9fb98ca1933"
  };
  let twitchBadgeCatalog = new Map();
  let retryDelay = 500;

  function textElement(tag, text, className) {
    const node = document.createElement(tag);
    node.className = className;
    node.textContent = text;
    return node;
  }

  function appendImage(parent, source, description, fallback, className) {
    let url;
    try { url = new URL(source); } catch { parent.append(fallback); return; }
    if (url.protocol !== "https:" || url.port || url.username || url.password || !imageHosts.has(url.hostname)) {
      parent.append(fallback);
      return;
    }
    const image = document.createElement("img");
    image.className = className;
    image.alt = description;
    image.title = description;
    image.referrerPolicy = "no-referrer";
    image.addEventListener("error", () => image.replaceWith(fallback), { once: true });
    image.src = url.href;
    parent.append(image);
  }

  function fragments(message) {
    return {
      reply() {
        const fragment = document.createDocumentFragment();
        if (message.reply) {
          fragment.append(textElement("span", "↳ " + (message.reply.name ?? "Resposta") +
            (message.reply.text ? " · " + message.reply.text : ""), "reply"));
        }
        return fragment;
      },
      platformIcon() {
        const fragment = document.createDocumentFragment();
        if (settings.showPlatform) {
          const platform = platforms[message.platform];
          const classes = "platform " + message.platform;
          const fallback = textElement("span", "", classes + " platform-fallback");
          fallback.setAttribute("role", "img");
          fallback.setAttribute("aria-label", platform.label);
          fallback.title = platform.label;
          appendImage(fragment, platform.icon, platform.label, fallback, classes + " platform-image");
        }
        return fragment;
      },
      badges() {
        const fragment = document.createDocumentFragment();
        if (settings.showBadges) {
          for (const badge of message.badges) {
            const label = badge.version ? badge.name + " · " + badge.version : badge.name;
            const fallback = textElement("span", "", "badge badge-fallback");
            fallback.dataset.badge = badge.name;
            fallback.dataset.platform = message.platform;
            fallback.title = label;
            fallback.setAttribute("role", "img");
            fallback.setAttribute("aria-label", label);
            const imageId = message.platform === "twitch" ? twitchBadgeCatalog.get(badge.name + "/" + badge.version)
              ?? (Object.hasOwn(defaultTwitchBadges, badge.name) ? defaultTwitchBadges[badge.name] : null) : null;
            const standard = imageId ? "https://static-cdn.jtvnw.net/badges/v1/" + imageId + "/2" : null;
            if (badge.url || standard) appendImage(fragment, badge.url || standard, label, fallback, "badge badge-image");
            else fragment.append(fallback);
          }
        }
        return fragment;
      },
      message() {
        const fragment = document.createDocumentFragment();
        if (!message.parts.length) fragment.append(message.text);
        for (const part of message.parts) {
          if (part.type === "text") fragment.append(part.value);
          else if (part.type === "emote") appendImage(fragment, part.url, part.alt ?? "", part.fallback ?? "", "emote");
        }
        return fragment;
      }
    };
  }

  function render(message) {
    const slots = fragments(message);
    if (custom) return engine.render(message, slots);
    const row = textElement("p", "", "message");
    const name = textElement("strong", message.name, "author");
    if (/^#[0-9a-f]{6}$/i.test(message.color ?? "")) name.style.color = message.color;
    row.append(slots.reply(), slots.platformIcon(), slots.badges(), name, ": ", slots.message());
    return row;
  }

  function update(rebuild = false) {
    const expiresBefore = performance.now() - settings.duration * 1000;
    while (entries.length && (entries.length > 100 || (settings.duration > 0 && entries[0].received <= expiresBefore))) {
      entries.shift().node?.remove();
    }
    if (custom && !engine) return;
    const visible = entries.filter(({ message }) => settings.platforms === "both" || settings.platforms === message.platform)
      .slice(-settings.maxMessages);
    const selected = new Set(visible);
    for (const entry of entries) {
      if (rebuild || !selected.has(entry)) {
        entry.node?.remove();
        entry.node = null;
      }
    }
    for (const entry of visible) {
      if (!entry.node) {
        entry.node = render(entry.message);
        (engine?.container ?? chat).append(entry.node);
      }
    }
  }

  function clear() {
    for (const entry of entries) entry.node?.remove();
    entries.length = 0;
  }

  async function previewFont(name) {
    if (!/^(?:[a-z0-9_-]{1,64}\/)*[a-z0-9_-]{1,64}\.(woff2?|ttf|otf)$/i.test(name)) return;
    const sample = textElement("p", "Aa Bb Cc 0123 — Prévia da fonte", "asset-font-preview");
    assetPreview?.remove();
    assetPreview = sample;
    chat.append(sample);
    const face = new FontFace("StreamBridgeAssetPreview", "url(" + base + "/assets/" + name + ")");
    try {
      await face.load();
      if (!sample.isConnected) return;
      document.fonts.add(face);
      sample.style.fontFamily = "StreamBridgeAssetPreview";
      setTimeout(() => { sample.remove(); document.fonts.delete(face); }, 4000);
    } catch { sample.textContent = "Não foi possível carregar a fonte."; }
  }

  function applySettings(next) {
    settings = next;
    document.documentElement.style.setProperty("--chat-font-size", settings.fontSize + "px");
    document.body.classList.toggle("solid", !settings.transparent);
    if (custom) document.body.style.setProperty("background", settings.transparent ? "transparent" : "#17171c", "important");
  }

  async function loadTemplate() {
    const request = ++templateRequest;
    try {
      const response = await fetch(base + "/template.json", { cache: "no-store" });
      if (!response.ok) return;
      const data = await response.json();
      if (request !== templateRequest) return;
      engine = createChatTemplate(base, data.template, chat);
      if (!stylesheet) {
        stylesheet = document.createElement("link");
        stylesheet.rel = "stylesheet";
        document.head.append(stylesheet);
      }
      stylesheet.href = base + "/style.css?v=" + request;
      if (preview) {
        applySettings(data.settings);
        samples = data.samples;
        clear();
        for (const sample of samples) entries.push({ message: sample, received: performance.now() });
        if (!gallery && window.parent !== window) {
          window.parent.postMessage({ type: "streambridge-overlay-preview", ready: true }, "https://streambridge.example");
        }
      }
      update(true);
    } catch { /* Preserve the connection and retry on the next settings update. */ }
  }

  function connect() {
    const socket = new WebSocket("ws://" + location.host + base + "/ws");
    let revision;
    let filterVersion;
    socket.addEventListener("open", () => { retryDelay = 500; });
    socket.addEventListener("message", ({ data }) => {
      let event;
      try { event = JSON.parse(data); } catch { return; }
      if (event.type === "deleted") {
        clear();
        socket.close();
        socket.addEventListener("close", () => clearTimeout(retryTimer), { once: true });
        return;
      }
      if (event.settings && event.revision !== revision) {
        revision = event.revision;
        if (event.filterVersion !== filterVersion) clear();
        filterVersion = event.filterVersion;
        applySettings(event.settings);
        if (custom) void loadTemplate();
        update(true);
      }
      if (event.type === "chat") {
        for (const message of event.messages) entries.push({ message, received: performance.now() });
        update();
      }
    });
    let retryTimer;
    socket.addEventListener("close", () => {
      retryTimer = setTimeout(connect, retryDelay);
      retryDelay = Math.min(retryDelay * 2, 8000);
    });
  }

  if (!gallery) setInterval(update, 500);
  fetch("/overlays/twitch-badges.json")
    .then(response => response.ok ? response.json() : null)
    .then(catalog => {
      if (!catalog?.badges) return;
      twitchBadgeCatalog = new Map(Object.entries(catalog.badges)
        .filter(([, id]) => typeof id === "string" && /^[0-9a-f-]{36}$/.test(id)));
      update(true);
    })
    .catch(() => { /* The authenticated catalog and standard symbols remain available. */ });
  if (custom) document.body.classList.add("custom");
  if (!preview) connect();
  else if (gallery) void loadTemplate();
  else {
    const addSample = () => {
      if (!samples.length) return;
      entries.push({ message: samples[sampleIndex++ % samples.length], received: performance.now() });
      update();
    };
    void loadTemplate();
    window.addEventListener("message", event => {
      if (event.source !== parent || event.origin !== "https://streambridge.example") return;
      switch (event.data?.action) {
        case "refresh": void loadTemplate(); break;
        case "add": addSample(); break;
        case "clear": clear(); break;
        case "font": void previewFont(event.data.name); break;
        case "continuous":
          clearInterval(continuous);
          if (event.data.enabled === true) continuous = setInterval(addSample, 1200);
          break;
      }
    });
  }
})();
