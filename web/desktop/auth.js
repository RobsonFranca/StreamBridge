(() => {
  const bridge = window.StreamBridge;
  const page = document.getElementById("connections-page");
  const platforms = ["twitch", "kick"];
  const states = new Map();
  const twitchScopeLabels = new Map([
    ["channel:read:redemptions", "Resgates de pontos"],
    ["channel:read:subscriptions", "Inscrições e inscrições de presente"],
    ["moderator:read:followers", "Seguidores"],
    ["bits:read", "Bits"],
    ["channel:read:hype_train", "Hype Train"]
  ]);
  const kickScopeLabels = new Map([
    ["user:read", "Perfil"],
    ["channel:read", "Dados do canal"],
    ["channel:rewards:read", "Recompensas e resgates"]
  ]);
  let pending = null;
  let disconnecting = false;
  let revision = 0;
  let refreshing = false;

  function render(platform) {
    const card = page.querySelector('[data-oauth="' + platform + '"]');
    const find = name => card.querySelector('[data-auth-' + name + ']');
    const view = states.get(platform);
    const account = view?.account;
    const waiting = pending === platform;
    find("status").textContent = waiting && disconnecting ? "Desconectando…" : waiting ?
      "Aguardando retorno do navegador…" : view?.message ?? "Consultando sessão…";
    find("name").textContent = account?.name ?? "";
    find("channel").textContent = account?.channel ? "Canal da conta: @" + account.channel : "";
    const scopeLabel = scope => platform === "twitch" ? twitchScopeLabels.get(scope) ?? scope : kickScopeLabels.get(scope) ?? scope;
    const granted = account?.scopes?.map(scopeLabel) ?? [];
    const missing = view?.missingScopes?.map(scopeLabel) ?? [];
    find("scopes").textContent = [
      granted.length ? (platform === "twitch" ? "Permissões concedidas: " : "Permissões: ") + granted.join(", ") : "",
      missing.length ? "Permissões faltantes: " + missing.join(", ") : ""
    ].filter(Boolean).join(". ");
    const image = find("avatar");
    image.hidden = !account?.avatar;
    if (account?.avatar && image.getAttribute("src") !== account.avatar) image.src = account.avatar;
    if (!account?.avatar) image.removeAttribute("src");

    const configured = document.getElementById(platform + "-channel").value.trim().replace(/^#/, "").toLowerCase();
    find("warning").textContent = account?.channel && configured && account.channel.toLowerCase() !== configured
      ? "A conta autenticada é diferente do canal configurado no Chat (@" + configured + ")." : "";

    const reconnect = ["expired", "limited", "unavailable", "error"].includes(view?.state);
    find("connect").hidden = Boolean(account) && !reconnect;
    find("connect").disabled = Boolean(pending) || !view || view.state === "unconfigured";
    find("connect").textContent = view?.state === "limited" ? "Reautorizar" : reconnect ? "Reconectar" : "Conectar";
    find("disconnect").hidden = !account && !["limited", "unavailable"].includes(view?.state);
    find("disconnect").disabled = Boolean(pending);
    find("cancel").hidden = !waiting || disconnecting;
  }

  async function refresh() {
    if (refreshing || page.hidden) return;
    refreshing = true;
    const version = revision;
    try {
      const result = await bridge.invoke("auth.status");
      if (version === revision) for (const platform of platforms) if (pending !== platform) {
        states.set(platform, result[platform]);
        render(platform);
      }
    } catch { /* Keep the current status if the bridge is temporarily unavailable. */ }
    finally { refreshing = false; }
  }

  async function change(platform, operation) {
    if (pending) return;
    revision++;
    disconnecting = operation === "disconnect";
    pending = platform;
    platforms.forEach(render);
    try {
      states.set(platform, await bridge.invoke("auth." + operation, { platform }, { timeoutMs: 200000 }));
    } catch (error) {
      states.set(platform, { ...states.get(platform), state: "error", message: error.message });
    } finally {
      revision++;
      pending = null;
      platforms.forEach(render);
    }
  }

  void bridge.ready().then(() => {
    if (!bridge.hasCapability("auth.status")) {
      for (const label of page.querySelectorAll("[data-auth-status]"))
        label.textContent = "Atualize o Desktop para gerenciar a autenticação.";
      return;
    }
    for (const platform of platforms) {
      const card = page.querySelector('[data-oauth="' + platform + '"]');
      card.querySelector("[data-auth-logo]").src = document.getElementById(platform + "-icon").src;
      card.querySelector("[data-auth-connect]").onclick = () => change(platform, "connect");
      card.querySelector("[data-auth-disconnect]").onclick = () => change(platform, "disconnect");
      card.querySelector("[data-auth-cancel]").onclick = () => {
        void bridge.invoke("auth.cancel", { platform }).catch(() => {});
      };
      document.getElementById(platform + "-channel").addEventListener("input", () => render(platform));
      render(platform);
    }
    new MutationObserver(refresh).observe(page, { attributes: true, attributeFilter: ["hidden"] });
    setInterval(refresh, 4000);
    void refresh();
  }, () => {});
})();
