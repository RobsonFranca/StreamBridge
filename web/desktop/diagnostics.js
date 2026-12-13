(() => {
  if (!window.chrome?.webview) return;
  const queued = new Set();
  const last = new Map();
  const chatStates = new Map();
  function emit(event) {
    const now = Date.now();
    if (last.has(event) && now - last.get(event) < 5000 && !/^(?:twitch|kick)-/.test(event)) return;
    last.set(event, now);
    if (window.StreamBridge?.reportDiagnostic) window.StreamBridge.reportDiagnostic(event);
    else queued.add(event);
  }

  window.addEventListener("error", ({ target }) => {
    if (target === window) emit("js-error");
    else if (target instanceof HTMLScriptElement && target.src.startsWith(location.origin + "/"))
      emit("js-resource");
  }, true);
  window.addEventListener("unhandledrejection", () => emit("js-rejection"));

  window.streamBridgeDiagnostics = Object.freeze({
    error: () => emit("js-error"),
    handshakeFailed: () => emit("bridge-initialize"),
    chat(platform, state) {
      if (["twitch", "kick"].includes(platform) && ["connecting", "connected", "idle", "error"].includes(state) &&
          chatStates.get(platform) !== state) {
        chatStates.set(platform, state);
        emit(platform + "-" + state);
      }
    },

    async mount() {
      const bridge = window.StreamBridge;
      try { await bridge.ready(); } catch { return; }
      if (!bridge.hasCapability("diagnostics.status")) return;
      const panel = document.getElementById("diagnostics-panel");
      const page = document.getElementById("settings-page");
      const field = name => panel.querySelector("[data-diagnostic-" + name + "]");
      const chat = { idle: "Desconectado", connecting: "Conectando", connected: "Conectado", error: "Falha" };
      let checking = false;

      async function refresh() {
        if (page.hidden || checking) return;
        checking = true;
        try {
          const values = await bridge.invoke("diagnostics.status");
          const seconds = values.uptimeSeconds;
          const uptime = [Math.floor(seconds / 3600), Math.floor(seconds / 60) % 60, seconds % 60]
            .map(value => String(value).padStart(2, "0")).join(":");
          for (const [name, value] of Object.entries({
            desktop: values.desktop, web: values.web, protocol: values.protocol,
            windows: values.windows, webview: values.webView2, uptime,
            memory: values.memoryMiB + " MiB", twitch: chat[values.twitch], kick: chat[values.kick],
            overlays: values.overlays.running ? "Ativo (" + values.overlays.clients + " clientes)" : "Parado"
          })) field(name).textContent = value ?? "—";
        } catch {
          field("feedback").textContent = "Não foi possível consultar o diagnóstico.";
        } finally {
          checking = false;
        }
      }

      async function action(button, method) {
        button.disabled = true;
        field("feedback").textContent = "";
        try {
          const result = await bridge.invoke("diagnostics." + method, {}, { timeoutMs: 600000 });
          if (result?.exported) field("feedback").textContent = "ZIP de diagnóstico salvo.";
        } catch (error) {
          field("feedback").textContent = error.message || "Não foi possível concluir a ação.";
        } finally {
          button.disabled = false;
        }
      }

      field("logs").onclick = () => action(field("logs"), "openLogs");
      field("export").onclick = () => action(field("export"), "export");
      panel.hidden = false;
      new MutationObserver(refresh).observe(page, { attributes: true, attributeFilter: ["hidden"] });
      setInterval(refresh, 5000);
      void refresh();
    },
    flush() {
      for (const event of queued) window.StreamBridge.reportDiagnostic(event);
      queued.clear();
    }
  });
})();
