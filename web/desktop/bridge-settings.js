(() => {
  const bridge = window.StreamBridge;
  const environment = document.getElementById("app-environment");
  const version = document.getElementById("app-version");
  const protocol = document.getElementById("app-protocol");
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
  }

  bridge.ready().then(() => {
    showInfo();
    status.textContent = "Conectada";
    test.disabled = !bridge.hasCapability("app.ping");
  }, (error) => {
    showInfo();
    status.textContent = error.message;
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
