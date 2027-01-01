(() => {
  const transport = window.chrome?.webview;
  const defaultTimeoutMs = 5000;
  const maxMessageLength = 64 * 1024;
  const maxEditorMessageLength = 4 * 1024 * 1024;
  const pending = new Map();
  const listeners = new Map();
  let status = transport ? "connecting" : "web";
  let info = null;

  function bridgeError(code, message) {
    return Object.assign(new Error(message), { code });
  }

  function sendRequest(method, params, timeoutMs) {
    return new Promise((resolve, reject) => {
      if (typeof method !== "string" || !method.trim() || method.length > 100)
        throw bridgeError("INVALID_REQUEST", "Informe um método válido.");
      if (!params || typeof params !== "object" || Array.isArray(params))
        throw bridgeError("INVALID_PARAMS", "Os parâmetros devem ser um objeto JSON.");
      if (!Number.isInteger(timeoutMs) || timeoutMs < 1 || timeoutMs > 2_147_483_647)
        throw bridgeError("INVALID_TIMEOUT", "Informe um timeout válido em milissegundos.");

      const id = crypto.randomUUID();
      let json;
      try {
        // Capture a JSON snapshot and catch values that cannot be serialized.
        json = JSON.stringify({ type: "request", id, method, params });
      } catch {
        throw bridgeError("INVALID_PARAMS", "Os parâmetros devem ser serializáveis em JSON.");
      }
      const editor = /^overlay\.(?:chat|music)\.editor\.(?:validate|save)$/.test(method);
      if (json.length > (editor ? maxEditorMessageLength : maxMessageLength))
        throw bridgeError("REQUEST_TOO_LARGE", "A solicitação excede o tamanho permitido.");
      const message = JSON.parse(json);
      if (!message.params || typeof message.params !== "object" || Array.isArray(message.params))
        throw bridgeError("INVALID_PARAMS", "Os parâmetros devem ser um objeto JSON.");

      const timer = setTimeout(() => {
        pending.delete(id);
        reject(bridgeError("TIMEOUT", "O aplicativo não respondeu a tempo."));
      }, timeoutMs);
      pending.set(id, { resolve, reject, timer });
      try {
        transport.postMessage(message);
      } catch {
        clearTimeout(timer);
        pending.delete(id);
        reject(bridgeError("TRANSPORT_ERROR", "Não foi possível enviar a solicitação ao aplicativo."));
      }
    });
  }

  function onMessage({ data: message }) {
    if (message?.type === "response") {
      const request = pending.get(message.id);
      if (!request) return;
      pending.delete(message.id);
      clearTimeout(request.timer);
      if (message.success === true) request.resolve(message.result);
      else request.reject(bridgeError(
        message.error?.code ?? "INVALID_RESPONSE",
        message.error?.message ?? "O aplicativo retornou uma resposta inválida."
      ));
    } else if (message?.type === "event") {
      const subscriptions = listeners.get(message.event);
      if (!subscriptions) return;
      for (const entry of [...subscriptions]) {
        if (!subscriptions.has(entry)) continue;
        if (entry.once) entry.unsubscribe();
        try {
          entry.callback(message.data);
        } catch (error) {
          console.error("Erro em listener do StreamBridge.", error);
        }
      }
    }
  }

  function subscribe(event, callback, once) {
    if (typeof event !== "string" || !event || typeof callback !== "function")
      throw new TypeError("Informe um nome de evento e uma função.");
    const subscriptions = listeners.get(event) ?? new Set();
    const entry = { callback, once, unsubscribe() {
      subscriptions.delete(entry);
      if (subscriptions.size === 0 && listeners.get(event) === subscriptions) listeners.delete(event);
    } };
    subscriptions.add(entry);
    listeners.set(event, subscriptions);
    return entry.unsubscribe;
  }

  async function initialize() {
    if (!transport) return null;
    try {
      const result = await sendRequest("app.getInfo", {}, defaultTimeoutMs);
      if (!result || typeof result.version !== "string" || !Number.isInteger(result.protocolVersion) ||
          !Array.isArray(result.capabilities) || !result.capabilities.every(item => typeof item === "string"))
        throw bridgeError("INVALID_RESPONSE", "O aplicativo retornou informações inválidas.");

      info = Object.freeze({ ...result, capabilities: Object.freeze([...result.capabilities]) });
      let webVersion;
      try { webVersion = await streamBridgeVersion.load(); }
      catch { throw bridgeError("INVALID_WEB_VERSION", "Não foi possível validar a versão da interface Web."); }
      if (info.protocolVersion !== webVersion.protocolVersion)
        throw bridgeError("INCOMPATIBLE_PROTOCOL", "O protocolo do aplicativo é incompatível com esta interface.");
      let versionOrder;
      try { versionOrder = streamBridgeVersion.compare(info.version, webVersion.minimumDesktopVersion); }
      catch { throw bridgeError("INVALID_DESKTOP_VERSION", "A versão informada pelo aplicativo é inválida."); }
      if (versionOrder < 0)
        throw bridgeError("INCOMPATIBLE_DESKTOP", "Esta interface requer o Desktop " + webVersion.minimumDesktopVersion + " ou mais recente.");
      status = "connected";
      return info;
    } catch (error) {
      window.streamBridgeDiagnostics?.handshakeFailed();
      status = ["INCOMPATIBLE_PROTOCOL", "INCOMPATIBLE_DESKTOP"].includes(error.code) ? "incompatible" : "unavailable";
      throw error;
    }
  }

  transport?.addEventListener("message", onMessage);
  const initialization = initialize();
  // Consumers may never call ready, so handle initialization failures even when unused.
  void initialization.catch(() => {});

  window.StreamBridge = Object.freeze({
    isDesktop: Boolean(transport),
    get status() { return status; },
    get info() { return info; },
    ready: () => initialization,
    hasCapability: (method) => status === "connected" && info.capabilities.includes(method),
    async invoke(method, params = {}, { timeoutMs = defaultTimeoutMs } = {}) {
      if (!transport)
        throw bridgeError("DESKTOP_UNAVAILABLE", "Este recurso requer o aplicativo desktop.");
      await initialization;
      return sendRequest(method, params, timeoutMs);
    },
    reportDiagnostic(event) {
      if (transport) void sendRequest("diagnostics.report", { event }, defaultTimeoutMs).catch(() => {});
    },
    on: (event, callback) => subscribe(event, callback, false),
    once: (event, callback) => subscribe(event, callback, true),
    off(event, callback) {
      for (const entry of listeners.get(event) ?? []) {
        if (entry.callback === callback) entry.unsubscribe();
      }
    }
  });
  window.streamBridgeDiagnostics?.flush();
})();
