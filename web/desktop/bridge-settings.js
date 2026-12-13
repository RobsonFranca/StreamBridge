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
    origin.textContent = bridge.info.webOrigin === "bundled" ? "Arquivos locais incluídos no Desktop" : "Não informada";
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
