(() => {
  const bridge = window.StreamBridge;
  const environment = document.getElementById("app-environment");
  const version = document.getElementById("app-version");
  const protocol = document.getElementById("app-protocol");
  const compatibility = document.getElementById("app-compatibility");
  const origin = document.getElementById("app-web-origin");
  const status = document.getElementById("app-bridge-status");
  const test = document.getElementById("app-ping");
  const result = document.getElementById("app-ping-result");

  if (!bridge.isDesktop) return;
  environment.textContent = "Desktop";
  status.textContent = "Iniciando…";
  test.hidden = false;

  function showInfo() {
    if (!bridge.info) return;
    version.textContent = bridge.info.version;
    protocol.textContent = String(bridge.info.protocolVersion);
    origin.textContent = bridge.info.webOrigin === "bundled" ? "Arquivos locais incluídos no Desktop" : bridge.info.webOrigin === "updated" ? "Atualização local validada" : "Não informada";
  }

  void streamBridgeVersion.load().then(info => {
    document.getElementById("app-web-version").textContent = info.version;
    document.getElementById("app-minimum-desktop").textContent = info.minimumDesktopVersion;
    document.getElementById("app-web-protocol").textContent = String(info.protocolVersion);
  }, () => { document.getElementById("app-web-version").textContent = "Indisponível"; });

  bridge.ready().then(() => {
    showInfo();
    compatibility.textContent = "Compatível";
    status.textContent = "Conectada";
    test.disabled = !bridge.hasCapability("app.ping");
  }, (error) => {
    showInfo();
    compatibility.textContent = error.message;
    status.textContent = "Indisponível";
  });

  test.addEventListener("click", async () => {
    test.disabled = true;
    result.hidden = false;
    result.textContent = "Aguardando resposta…";
    try {
      const response = await bridge.invoke("app.ping");
      result.textContent = response?.pong === true
        ? "O aplicativo respondeu ao teste."
        : "O aplicativo retornou uma resposta inesperada.";
    } catch (error) {
      result.textContent = error.message;
    } finally {
      test.disabled = false;
    }
  });
})();

async function initializeWebUpdates() {
  const bridge = window.StreamBridge;
  try { await bridge.ready(); } catch { return; }
  if (!bridge.hasCapability("updates.confirmStartup")) return;

  const panel = document.getElementById("web-updates");
  const find = name => panel.querySelector("[data-update-" + name + "]");
  const component = find("component");
  const status = find("status");
  const automatic = find("automatic");
  const check = find("check");
  const download = find("download");
  const restart = find("restart");
  const restore = find("restore");
  const notes = find("notes");
  const states = { web: {}, desktop: {} };
  const current = () => component.value;
  const hasDesktop = bridge.hasCapability("desktopUpdates.status");

  function render() {
    const isWeb = current() === "web";
    const { view, message, waiting } = states[current()];
    const busy = waiting || view?.busy;
    status.textContent = message ?? view?.status ?? "";
    check.disabled = !view?.enabled || busy;
    download.disabled = !view?.canDownload || busy;
    restart.hidden = !view?.pending;
    restart.disabled = busy;
    restore.hidden = !isWeb;
    restore.disabled = !view?.canRestore || busy;
    find("automatic-field").hidden = !isWeb;
    automatic.disabled = !view?.enabled || busy;
    automatic.checked = view?.automatic === true;
    find("installed").textContent = view?.installed ?? "—";
    find("available").textContent = view?.available ?? "—";
    notes.hidden = !view?.notes;
    notes.textContent = view?.notes ?? "";
  }

  async function run(target, method, parameters = {}, progress = "") {
    const state = states[target];
    if (state.waiting) return;
    state.waiting = true;
    state.message = progress;
    render();
    try {
      const namespace = target === "web" ? "updates" : "desktopUpdates";
      const next = await bridge.invoke(namespace + "." + method, parameters, { timeoutMs: 620000 });
      if (next) state.view = next;
      state.message = undefined;
    } catch (error) {
      state.message = error.message;
    } finally {
      state.waiting = false;
      render();
    }
  }

  panel.hidden = false;
  find("component-field").hidden = !hasDesktop;
  component.onchange = render;
  render();

  try {
    const version = await streamBridgeVersion.load();
    const startup = await bridge.invoke("updates.confirmStartup", { version: version.version });
    states.web.view = startup.view;
    render();
    if (startup.check) void run("web", "check", {}, "Consultando o canal beta…");
  } catch (error) {
    states.web.message = error.message;
    render();
  }

  if (hasDesktop) void run("desktop", "status");
  check.onclick = () => run(current(), "check", {}, "Consultando o canal beta…");
  download.onclick = () => run(current(), "download", {}, "Baixando e validando a atualização…");
  automatic.onchange = () => run("web", "automatic", { enabled: automatic.checked });
  restore.onclick = async () => {
    if (await appDialogs.confirm("A versão anterior será restaurada quando você reiniciar o Desktop.", { accept: "Preparar restauração" }))
      await run("web", "restore");
  };
  restart.onclick = async () => {
    const target = current();
    if (await appDialogs.confirm("O StreamBridge será fechado e aberto novamente. Reinicie quando puder interromper o chat.", { accept: "Reiniciar" }))
      await run(target, "restart", {}, "Preparando a reinicialização…");
  };
}
