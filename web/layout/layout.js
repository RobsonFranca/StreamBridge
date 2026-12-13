(() => {
  function showWebSettings() {
    const settings = document.getElementById("web-command-settings");
    mountCommandSettings(document.getElementById("web-command-controls"));
    settings.hidden = false;
  }

  function initializeWebFont() {
    const key = "chatLive.webChatFont";
    const setting = document.getElementById("web-font-setting");
    const input = document.getElementById("web-chat-font");
    const value = document.getElementById("web-chat-font-value");
    const chat = document.getElementById("chat-page");
    try {
      const saved = Number(localStorage.getItem(key));
      if (Number.isInteger(saved) && saved >= Number(input.min) && saved <= Number(input.max)) {
        input.value = String(saved);
      }
    } catch {
      // Use the default when storage is unavailable.
    }

    function applyFont() {
      const size = input.value + " px";
      value.value = size;
      chat.style.setProperty("--web-chat-font-size", input.value + "px");
    }

    chat.classList.add("web-chat-text");
    setting.hidden = false;
    applyFont();
    input.addEventListener("input", () => {
      applyFont();
      try {
        localStorage.setItem(key, input.value);
      } catch {
        // Keep the chosen size for this session.
      }
    });
  }

  function loadScript(file) {
    return new Promise((resolve, reject) => {
      const script = document.createElement("script");
      script.src = file;
      script.onload = resolve;
      script.onerror = reject;
      document.head.append(script);
    });
  }

  async function showDesktopLayout() {
    await loadScript("desktop/dialogs.js");
    await loadScript("layout/modules.js");
    mountCommandSettings(document.getElementById("desktop-command-controls"), { advanced: true });
    await Promise.all([loadScript("desktop/bridge-settings.js"), loadScript("layout/navigation.js"),
      loadScript("overlays/overlay-settings.js"), loadScript("overlays/overlay-feed.js"), loadScript("music/music.js")]);
    await loadScript("music/music-requests.js");
    await loadScript("rewards/actions.js");
    await loadScript("rewards/rewards.js");
    await loadScript("desktop/auth.js");
    document.getElementById("app-shell").classList.add("desktop-layout");
    document.querySelector(".sidebar").hidden = false;
    void initializeWebUpdates();
    void window.streamBridgeDiagnostics?.mount();
  }

  if (window.StreamBridge?.isDesktop) {
    void showDesktopLayout().catch(() => {
      window.streamBridgeDiagnostics?.error();
      showWebSettings();
    });
  } else {
    initializeWebFont();
    showWebSettings();
    const version = document.getElementById("web-version-info");
    void streamBridgeVersion.load().then(info => {
      version.textContent = "Versão Web " + info.version;
      version.hidden = false;
    }, () => {});
  }
})();
