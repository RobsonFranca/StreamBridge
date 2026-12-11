function initializeTwitchLogin({ captureChat, restoreChat, setSession }) {
  const login = document.getElementById("twitch-login");
  const logout = document.getElementById("twitch-logout");
  const status = document.getElementById("twitch-login-status");
  const clientId = document.querySelector('meta[name="twitch-client-id"]').content.trim();
  const scope = "channel:read:redemptions";
  const pendingKey = "streamBridge.twitchAuthorization";
  const redirectUri = window.streamBridgeTwitchRedirect ?? new URL(location.pathname, location.origin === "null"
    ? location.href : location.origin).href;
  let session;
  let validationTimer;

  function base64Url(bytes) {
    return btoa(String.fromCharCode(...bytes)).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
  }

  function endSession(message) {
    window.clearTimeout(validationTimer);
    session = null;
    setSession(null);
    login.hidden = false;
    logout.hidden = true;
    status.textContent = message;
  }

  async function validate(token) {
    const response = await fetch("https://id.twitch.tv/oauth2/validate", {
      headers: { Authorization: "OAuth " + token }
    });
    if (!response.ok) throw new Error("A sessão da Twitch expirou ou não pôde ser validada.");
    const account = await response.json();
    if (account.client_id !== clientId || !account.login || !account.user_id ||
        !account.scopes?.includes(scope) || !(account.expires_in > 0)) {
      throw new Error("A Twitch não confirmou a permissão para ler resgates.");
    }
    return account;
  }

  function scheduleValidation(current, expiresIn) {
    validationTimer = window.setTimeout(async () => {
      try {
        const account = await validate(current.token);
        if (session === current) scheduleValidation(current, account.expires_in);
      } catch {
        if (session === current) endSession("Sessão da Twitch encerrada. Entre de novo para ver resgates.");
      }
    }, Math.min(expiresIn, 3600) * 1000);
  }

  login.addEventListener("click", async () => {
    if (location.protocol === "file:" || !window.isSecureContext) {
      status.textContent = "Abra o StreamBridge pelo localhost ou por um endereço HTTPS para entrar na Twitch.";
      return;
    }
    if (!clientId) {
      status.textContent = "Configure o Client ID do StreamBridge para liberar o login da Twitch.";
      return;
    }
    login.disabled = true;
    try {
      const state = base64Url(crypto.getRandomValues(new Uint8Array(32)));
      const verifier = base64Url(crypto.getRandomValues(new Uint8Array(32)));
      const digest = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(verifier));
      sessionStorage.setItem(pendingKey, JSON.stringify({
        state, verifier, chat: captureChat(), startedAt: Date.now()
      }));
      const url = new URL("https://id.twitch.tv/oauth2/authorize");
      url.search = new URLSearchParams({
        client_id: clientId, redirect_uri: redirectUri, response_type: "code",
        scope, state, code_challenge: base64Url(new Uint8Array(digest)), code_challenge_method: "S256"
      });
      location.assign(url.href);
    } catch {
      status.textContent = "Não deu para iniciar o login da Twitch. Tente novamente.";
      login.disabled = false;
    }
  });

  logout.addEventListener("click", () => endSession("Você saiu do login da Twitch. O chat continua disponível."));

  async function finishLogin() {
    const url = new URL(location.href);
    if (!url.searchParams.has("code") && !url.searchParams.has("error")) return;
    const { searchParams } = url;
    const state = searchParams.get("state");
    const code = searchParams.get("code");
    const errorCode = searchParams.get("error");
    for (const param of ["code", "state", "scope", "error", "error_description"]) {
      searchParams.delete(param);
    }
    history.replaceState(null, "", url);
    document.getElementById("twitch-reward-settings").parentElement.open = true;
    login.disabled = true;
    try {
      const pending = JSON.parse(sessionStorage.getItem(pendingKey));
      sessionStorage.removeItem(pendingKey);
      if (!pending || pending.state !== state || Date.now() - pending.startedAt > 30 * 60_000) {
        throw new Error("O pedido de login não pôde ser confirmado. Tente novamente.");
      }
      restoreChat(pending.chat);
      if (!code) {
        throw new Error(errorCode === "access_denied" ? "Login cancelado. Pode seguir com o chat."
          : errorCode === "desktop_login_failed" ? "O app não recebeu o retorno do navegador. Tente novamente."
            : "A Twitch não concluiu o login. Tente novamente.");
      }

      status.textContent = "Concluindo o login da Twitch…";
      const response = await fetch("https://id.twitch.tv/oauth2/token", {
        method: "POST",
        body: new URLSearchParams({
          client_id: clientId, code, code_verifier: pending.verifier,
          grant_type: "authorization_code", redirect_uri: redirectUri
        })
      });
      if (!response.ok) throw new Error("A Twitch não concluiu o login. Tente novamente.");
      const { access_token: token } = await response.json();
      const account = await validate(token);
      session = { token, account };
      setSession(session);
      scheduleValidation(session, account.expires_in);
      login.hidden = true;
      logout.hidden = false;
      status.textContent = "Conectado como @" + account.login + ".";
    } catch (error) {
      endSession(error.message || "Não deu para concluir o login da Twitch.");
    } finally {
      login.disabled = false;
    }
  }

  finishLogin();
}
