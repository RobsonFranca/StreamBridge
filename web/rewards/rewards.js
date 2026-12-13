(() => {
  const bridge = window.StreamBridge;
  const page = document.querySelector("#rewards-page");
  const button = page.querySelector("[data-rewards-refresh]");
  const platforms = ["twitch", "kick"];
  const states = new Map();
  let actions = [];
  const updateActions = next => {
    actions = next;
    for (const [platform, state] of states) render(platform, state);
  };
  const amounts = new Intl.NumberFormat("pt-BR");
  const timestamps = new Intl.DateTimeFormat("pt-BR", { dateStyle: "short", timeStyle: "short" });
  const availability = {
    available: "Disponível", disabled: "Desativada", paused: "Pausada",
    outOfStock: "Esgotada", unknown: "Disponibilidade não informada"
  };

  function configured(platform) {
    return document.getElementById(platform + "-channel").value.trim().replace(/^#/, "").toLowerCase();
  }

  function rewardCard(reward, snapshot) {
    const item = document.createElement("li");
    if (/^#[a-f0-9]{6}$/i.test(reward.color ?? "")) item.style.setProperty("--reward-color", reward.color);
    if (reward.image) {
      try {
        const url = new URL(reward.image);
        if (url.protocol === "https:" && !url.username && !url.password && !url.port &&
            ["static-cdn.jtvnw.net", "files.kick.com", "cdn.kick.com", "images.kick.com", "ext.cdn.kick.com"].includes(url.hostname)) {
          const image = document.createElement("img");
          image.src = url.href;
          image.alt = "";
          image.loading = "lazy";
          image.referrerPolicy = "no-referrer";
          image.addEventListener("error", () => image.remove(), { once: true });
          item.append(image);
        }
      } catch { /* The reward remains readable if the image URL is invalid. */ }
    }
    const content = document.createElement("div");
    const title = document.createElement("h3");
    title.textContent = reward.title || reward.type || "Recompensa sem título";
    content.append(title);
    if (reward.description) {
      const description = document.createElement("p");
      description.textContent = reward.description;
      content.append(description);
    }
    const meta = document.createElement("p");
    meta.className = "hint";
    const cost = reward.cost == null ? "Custo não informado" : amounts.format(reward.cost) + " pontos";
    meta.textContent = cost + " · " + (availability[reward.availability] ?? availability.unknown);
    content.append(meta);
    if (bridge.hasCapability("rewards.actions")) {
      const controls = document.createElement("div");
      controls.className = "action-row";
      window.rewardActions.catalogLink(controls, snapshot, reward, actions, updateActions);
      content.append(controls);
    }
    item.append(content);
    return item;
  }

  function render(platform, state) {
    const panel = page.querySelector('[data-rewards-platform="' + platform + '"]');
    const displayName = state.snapshot?.channelName;
    panel.querySelector("[data-rewards-channel]").textContent =
      displayName && displayName.toLowerCase() !== state.channel ? displayName + " · @" + state.channel :
      state.channel ? "@" + state.channel : "";
    const status = panel.querySelector("[data-rewards-status]");
    const list = panel.querySelector("[data-rewards-list]");
    const visible = (state.snapshot?.rewards ?? []).filter(reward => reward.availability !== "disabled" && reward.availability !== "paused");
    status.classList.toggle("editor-error", Boolean(state.error));
    const messages = [];
    if (!state.channel) messages.push("Configure um canal na tela Chat.");
    if (state.busy) messages.push(state.refresh ? "Consultando recompensas…" : "Carregando a lista salva…");
    if (state.error) messages.push(state.error);
    if (state.source === "cache" && state.snapshot) {
      const date = new Date(state.snapshot.updatedAt);
      messages.push("Dados do cache" + (Number.isNaN(date.valueOf()) ? "." : " · " + timestamps.format(date) + "."));
    }
    if (state.snapshot && !visible.length) messages.push("Nenhuma recompensa para exibir.");
    if (state.channel && !state.busy && !state.error && !state.snapshot) messages.push("Clique em Atualizar lista para consultar.");
    status.textContent = messages.join(" ");
    list.replaceChildren(...visible.map(reward => rewardCard(reward, state.snapshot)));
  }

  async function query(platform, refresh) {
    const channel = configured(platform);
    const previous = states.get(platform);
    if (!refresh && previous?.channel === channel) return;
    const state = {
      channel, refresh, busy: Boolean(channel), error: "",
      snapshot: previous?.channel === channel ? previous.snapshot : null,
      source: previous?.channel === channel ? previous.source : null
    };
    states.set(platform, state);
    render(platform, state);
    if (!channel) return;
    try {
      const result = await bridge.invoke("rewards.list", { platform, channel, refresh }, { timeoutMs: 30000 });
      state.error = result.error;
      if (result.snapshot) {
        state.snapshot = result.snapshot;
        state.source = result.source;
      } else if (state.error && state.snapshot) state.source = "cache";
    } catch (error) {
      state.error = error.message;
      if (state.snapshot) state.source = "cache";
    } finally {
      state.busy = false;
      if (states.get(platform) === state) render(platform, state);
    }
  }

  bridge.ready().then(() => {
    if (!bridge.hasCapability("rewards.list")) {
      button.disabled = true;
      page.querySelector("[data-rewards-feedback]").textContent = "A consulta de resgates precisa desta versão do Desktop.";
      return;
    }
    document.querySelector('[data-module="rewards"]').addEventListener("click", () => {
      for (const platform of platforms) void query(platform, false);
      if (bridge.hasCapability("rewards.actions")) void window.rewardActions.list().then(updateActions, () => {});
    });
    button.addEventListener("click", async () => {
      button.disabled = true;
      try { await Promise.all(platforms.map(platform => query(platform, true))); }
      finally { button.disabled = false; }
    });
  }, () => {
    button.disabled = true;
    page.querySelector("[data-rewards-feedback]").textContent = "Comunicação com o Desktop indisponível.";
  });
})();
