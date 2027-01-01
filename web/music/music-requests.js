(() => {
  const bridge = window.StreamBridge;
  const panel = document.getElementById("music-panel");
  const card = document.createElement("section");
  card.className = "request-panel";
  card.innerHTML = `
    <h3>Pedidos musicais</h3>
    <p data-session class="hint"></p>
    <form data-start class="action-row"><input name="name" aria-label="Nome da sessão" maxlength="80" placeholder="Nome da sessão (opcional)">
      <button>Iniciar sessão</button></form>
    <div class="action-row"><button type="button" data-action="end">Encerrar sessão</button></div>
    <label class="module-field">Gerenciar pedidos <select data-view></select></label>
    <form data-add class="action-row"><input name="link" type="url" aria-label="Link do YouTube" required placeholder="Link do YouTube">
      <button>Adicionar</button></form>
    <div data-controls class="action-row"></div>
    <ol data-items class="request-list"></ol>
    <form data-settings hidden><div class="request-settings-checks" data-checks></div><div class="request-settings-limits" data-fields></div><button>Salvar configurações</button></form>
    <p role="status" data-feedback class="hint"></p>`;
  panel.append(card);
  const pick = selector => card.querySelector(selector);
  const tabs = { queue: "Fila", approval: "Aprovação", history: "Histórico da sessão", blocked: "Bloqueados", settings: "Configurações" };
  const labels = {
    pending: "Aguardando aprovação", queued: "Na fila", opening: "Abrindo no player", playing: "Reproduzindo",
    played: "Reproduzida", skipped: "Pulada", removed: "Removida", rejected: "Rejeitada", cancelled: "Cancelada",
    blocked: "Bloqueada", unavailable: "Indisponível", failed: "Falha", interrupted: "Interrompida",
    received: "Recebida", replayed: "Pedido revisitado", manual: "Música avulsa", playlist: "Faixa da playlist", "track-ended": "Faixa concluída"
  };
  const boolFields = {
    autoPlay: "Intercalar pedidos com a fila original",
    autoApprove: "Aprovação automática", autoApproveModerators: "Aprovar streamer e mods automaticamente",
    noDuplicates: "Impedir duplicados na fila",
    noCurrent: "Impedir repetir a faixa atual", noRepeats: "Impedir repetir faixas já reproduzidas nesta sessão",
    twitch: "Aceitar Twitch", kick: "Aceitar Kick", manual: "Aceitar adição manual",
    clearOnEnd: "Limpar fila ao encerrar", keepHistory: "Guardar histórico ao encerrar"
  };
  const numberFields = { queueLimit: ["Limite da fila", 500], userLimit: ["Limite por usuário", 100],
    cooldown: ["Intervalo por usuário (s)", 3600], maxMinutes: ["Duração para revisão (min)", 1440] };
  let data, tab = "queue", historyId, loadedHistoryId, past = [], historyFilter = "";
  let historyVersion = 0;
  let musicState;
  const status = pick("[data-feedback]");
  const mini = document.querySelector(".music-mini");
  const requestNotice = document.createElement("section");
  requestNotice.className = "chat-music-request";
  requestNotice.hidden = true;
  requestNotice.setAttribute("aria-label", "Pedido de música");
  requestNotice.innerHTML = `
    <div class="chat-music-request-info" aria-live="polite">
      <p class="hint" data-request-count></p>
      <strong data-request-title></strong>
      <p class="hint" data-request-author></p>
    </div>
    <div class="action-row" data-request-actions></div>`;
  document.getElementById("chat-accessories").append(requestNotice);
  let pendingRequest;
  const miniRequests = document.createElement("div");
  miniRequests.className = "music-request-mini";
  const counts = document.createElement("span");
  miniRequests.append(counts);
  mini.querySelector(".music-controls").append(miniRequests);
  const source = document.createElement("p");
  source.className = "hint";
  panel.querySelector("#music-controls").after(source);

  function button(title, action) {
    const element = document.createElement("button");
    element.type = "button"; element.className = "secondary"; element.textContent = title;
    element.onclick = action;
    return element;
  }
  const acceptRequest = button("Aceitar", () => reviewNotice(true));
  const rejectRequest = button("Recusar", () => reviewNotice(false));
  acceptRequest.classList.remove("secondary");
  requestNotice.querySelector("[data-request-actions]").append(acceptRequest, rejectRequest);

  async function reviewNotice(accepted) {
    const request = pendingRequest;
    if (!request || acceptRequest.disabled) return;
    acceptRequest.disabled = rejectRequest.disabled = true;
    try { await review(request, accepted); }
    finally { acceptRequest.disabled = rejectRequest.disabled = false; }
  }

  function renderNotice() {
    pendingRequest = data.current?.requests.find(request => request.status === "pending");
    requestNotice.hidden = !pendingRequest;
    if (!pendingRequest) return;
    const count = data.pendingApprovalCount;
    const { requestedBy, track, trackId } = pendingRequest;
    requestNotice.querySelector("[data-request-count]").textContent =
      count === 1 ? "Pedido de música" : count + " pedidos aguardando aprovação";
    requestNotice.querySelector("[data-request-title]").textContent = track?.title || trackId;
    requestNotice.querySelector("[data-request-author]").textContent = requestedBy
      ? requestedBy.username + " · " + (requestedBy.platform === "twitch" ? "Twitch" : "Kick") : "Pedido manual";
  }
  function feedback(value) { status.textContent = value; }
  async function run(method, input, message) {
    try {
      const result = await bridge.invoke("music." + method, input);
      if (message) feedback(message);
      else if (typeof result === "string") feedback(result);
      return result ?? true;
    } catch (error) {
      if (document.getElementById("music-page").hidden) window.musicCommandFeedback?.(error.message);
      else feedback(error.message);
      return false;
    }
  }
  async function refresh() {
    const next = await run("requests.list");
    if (!next) return;
    if (next.current?.id !== data?.current?.id && next.current) {
      historyId = null;
      historyFilter = "";
      past = [];
      ++historyVersion;
      loadedHistoryId = null;
    }
    if (tab === "history") loadedHistoryId = null;
    data = next; render();
  }
  async function loadHistory(id) {
    const version = ++historyVersion;
    loadedHistoryId = id;
    past = [];
    if (!id) return;
    const result = await run("history.list", { id });
    if (version !== historyVersion || !Array.isArray(result)) return;
    past = result;
    if (tab === "history") render();
  }
  function openQueue() {
    document.querySelector('[data-module="music"]').click();
    if (panel.hidden) document.getElementById("music-collapse").click();
    tab = "queue"; render();
    card.scrollIntoView({ block: "nearest" });
  }
  miniRequests.append(button("Fila", openQueue), button("Pular", () => run("requests.skip")));

  const view = pick("[data-view]");
  for (const [key, title] of Object.entries(tabs)) view.add(new Option(title, key));
  view.onchange = () => { tab = view.value; render(true); };
  pick("[data-action=end]").onclick = async () => {
    if (await appDialogs.confirm("Encerrar a sessão musical?", { accept: "Encerrar sessão" })) await run("sessions.end");
  };
  pick("[data-start]").onsubmit = event => {
    event.preventDefault();
    void run("sessions.start", { text: event.currentTarget.elements.name.value });
  };
  pick("[data-add]").onsubmit = async event => {
    event.preventDefault();
    const form = event.currentTarget;
    if (await run("requests.add", { text: form.elements.link.value }, "Pedido recebido.")) form.reset();
  };
  const settings = pick("[data-settings]");
  for (const [key, title] of Object.entries(boolFields)) field(key, title, "checkbox");
  for (const [key, [title, max]] of Object.entries(numberFields)) field(key, title + " · 0 desativa", "number", max);
  field("autoApproveUsers", "IDs de aprovação automática (plataforma:id)", "text");
  function field(key, title, type, max) {
    const label = document.createElement("label");
    label.className = type === "checkbox" ? "check-field" : "module-field";
    const input = document.createElement("input");
    input.type = type; input.name = key;
    if (max) { input.min = 0; input.max = max; input.required = true; }
    if (type === "checkbox") { label.append(input, title); pick("[data-checks]").append(label); }
    else { label.append(title, input); pick("[data-fields]").append(label); }
  }
  settings.onsubmit = event => {
    event.preventDefault();
    void run("requests.updateSettings", { enabled: data.settings.enabled, ...Object.fromEntries([...settings.querySelectorAll("input")].map(input =>
      [input.name, input.type === "checkbox" ? input.checked : input.type === "number" ? input.valueAsNumber :
        input.value.split(/[\s,]+/).filter(Boolean)])) }, "Configurações salvas.");
  };

  async function review(request, accepted) {
    const id = request.id;
    if (!accepted) {
      const reason = await appDialogs.prompt("Motivo da rejeição (opcional)", { title: "Rejeitar pedido", accept: "Recusar" });
      if (reason !== null) await run("requests.reject", { id, text: reason });
      return;
    }
    if (!data.settings.maxMinutes) { await run("requests.approve", { id }); return; }
    const verified = await appDialogs.prompt("Duração verificada da faixa, em segundos", {
      title: "Aprovar pedido", accept: "Aprovar", type: "number", min: 1, required: true
    });
    if (verified === null) return;
    const durationSeconds = Number(verified);
    if (!Number.isInteger(durationSeconds) || durationSeconds <= 0) {
      window.musicCommandFeedback?.("Informe a duração em segundos inteiros.");
      return;
    }
    await run("requests.approve", { id, durationSeconds });
  }

  function requestActions(actions, r, approval) {
    const id = r.id;
    const add = (title, method, text) => actions.append(button(title, () => run("requests." + method, { id, text })));
    if (approval) {
      actions.append(button("Aprovar", () => review(r, true)), button("Rejeitar", () => review(r, false)));
    } else {
      add("Reproduzir agora", "playNow"); add("Próxima na fila", "playNext");
      for (const [title, move] of [["Subir", "up"], ["Descer", "down"], ["Final", "last"]]) add(title, "reorder", move);
      add("Remover", "remove");
    }
    add("Abrir link", "open");
  }

  function moderation(actions, r) {
    if (r.trackId) actions.append(button("Bloquear faixa", async () => {
      const reason = await appDialogs.prompt("Motivo do bloqueio (opcional)", { title: "Bloquear faixa", accept: "Bloquear" });
      if (reason !== null) void run("moderation.blockTrack", { text: link(r.trackId), name: r.track?.title, reason });
    }));
    const user = r.requestedBy;
    if (user) actions.append(button("Bloquear usuário", async () => {
      const result = await appDialogs.ask("Bloquear os pedidos de " + user.username + "?", {
        title: "Bloquear usuário", accept: "Bloquear", input: { label: "Motivo do bloqueio (opcional)" },
        check: "Remover também os pedidos pendentes"
      });
      if (result) void run("moderation.blockUser", { text: user.platform + ":" + user.id,
        name: user.username, reason: result.value, remove: result.checked });
    }));
  }
  const link = id => "https://music.youtube.com/watch?v=" + id;
  const date = value => value ? new Date(value).toLocaleString("pt-BR") : "";
  const duration = ms => ms == null ? "" : Math.floor(ms / 60000) + ":" + String(Math.floor(ms / 1000) % 60).padStart(2, "0");
  function row(list, r, index) {
    const item = document.createElement("li");
    const title = document.createElement("strong");
    title.textContent = (tab === "queue" ? (index + 1) + ". " : "") + (r.track?.title || r.trackId);
    const detail = document.createElement("p"); detail.className = "hint";
    detail.textContent = [r.track?.artist || (r.uploader && "Canal: " + r.uploader), duration(r.durationMs), r.requestedBy?.username, r.requestedBy?.platform,
      date(r.requestedAt ?? r.at), labels[r.status], r.reason, !r.track && "Metadados indisponíveis", r.id && "ID: " + r.id].filter(Boolean).join(" · ");
    item.append(title, detail);
    if (r.track?.artworkUrl) {
      const img = document.createElement("img"); img.src = r.track.artworkUrl; img.alt = ""; img.referrerPolicy = "no-referrer"; item.prepend(img);
    }
    const actions = document.createElement("div"); actions.className = "action-row";
    if (tab === "history") actions.append(button("Adicionar à sessão atual", () => run("requests.add", { text: link(r.trackId) })));
    else requestActions(actions, r, tab === "approval");
    moderation(actions, r);
    item.append(actions); list.append(item);
  }
  function render(reset = false) {
    if (!data) return;
    renderNotice();
    const current = data.current;
    const list = pick("[data-items]");
    const controls = pick("[data-controls]");
    list.replaceChildren(); controls.replaceChildren();
    pick("[data-start]").hidden = Boolean(current);
    pick("[data-action=end]").hidden = !current;
    pick("[data-add]").hidden = !current || !data.settings.manual || tab !== "queue";
    pick("[data-session]").textContent = current
      ? (current.name || "Sessão ativa") + " · " + current.requestCount + " pedidos · " +
        (data.settings.autoPlay ? "Intercalado" : "Manual") + (data.settings.enabled ? "" : " · Pedidos pausados")
      : "Sessão musical encerrada";
    const recover = !current && data.sessions.find(s => !s.endedAt);
    if (recover) controls.append(button("Recuperar " + (recover.name || "sessão anterior"), () => run("sessions.recover", { id: recover.id })));
    counts.textContent = data.queueCount + " na fila · " + data.pendingApprovalCount + " em aprovação";
    view.value = tab;
    settings.hidden = tab !== "settings";
    if (tab === "settings" && (reset || !settings.contains(document.activeElement))) {
      for (const input of settings.querySelectorAll("input")) {
        if (input.type === "checkbox") input.checked = data.settings[input.name];
        else if (input.type === "text") input.value = (data.settings[input.name] ?? []).join(", ");
        else input.value = data.settings[input.name];
      }
    }
    if (tab === "queue") {
      if (data.opening) {
        const waiting = document.createElement("p");
        waiting.className = "hint";
        waiting.textContent = "Aguardando o player iniciar a faixa. Se ela estiver pausada, clique em Reproduzir no YouTube Music.";
        controls.append(waiting);
      }
      if (data.opening || data.playing)
        controls.append(button("Voltar ao player principal", () => run("requests.return")));
      if (data.manualStartRequired && !data.opening)
        controls.append("O YouTube Music pediu um clique. Use Reproduzir agora para abrir o pedido.");
      else if (data.recoveredNeedsActivation && data.settings.autoPlay && !data.opening)
        controls.append("Sessão recuperada. Reproduza um pedido para voltar a intercalar a fila.");
      if (data.queueCount || data.pendingApprovalCount) controls.append(button("Limpar fila", async () => {
        if (await appDialogs.confirm("Remover todos os pedidos da fila e da aprovação?", { accept: "Limpar fila" })) void run("requests.clear");
      }));
      current?.requests.filter(r => r.status === "queued").forEach((r, i) => row(list, r, i));
    } else if (tab === "approval") current?.requests.filter(r => r.status === "pending").forEach((r, i) => row(list, r, i));
    else if (tab === "history") {
      const select = document.createElement("select");
      select.setAttribute("aria-label", "Sessão do histórico");
      select.replaceChildren(...data.sessions.map(s => new Option(s.name || date(s.startedAt), s.id)));
      if (historyId && !data.sessions.some(session => session.id === historyId)) historyId = null;
      select.value = historyId ?? current?.id ?? data.sessions[0]?.id ?? "";
      select.onchange = () => { historyId = select.value; render(); };
      controls.append(select);
      if (select.value !== loadedHistoryId) void loadHistory(select.value);
      const search = document.createElement("input");
      search.placeholder = "Filtrar música, usuário, plataforma ou estado";
      search.setAttribute("aria-label", "Filtrar histórico"); search.value = historyFilter;
      controls.append(search);
      const entries = past;
      const draw = () => {
        list.replaceChildren();
        const filter = historyFilter.trim().toLowerCase();
        entries.slice().reverse().filter(r => [r.trackId, r.track?.title, r.track?.artist, r.requestedBy?.username,
          r.requestedBy?.platform, labels[r.status]].some(value => value?.toLowerCase().includes(filter))).forEach((r, i) => row(list, r, i));
      };
      search.oninput = () => { historyFilter = search.value; draw(); };
      draw();
      const played = entries.filter(r => r.status === "played");
      const users = new Set(entries.filter(r => r.status === "received" && r.requestedBy).map(r => r.requestedBy.platform + ":" + r.requestedBy.id));
      const totals = document.createElement("p"); totals.className = "hint";
      totals.textContent = [entries.filter(r => r.status === "received").length + " recebidos", played.length + " pedidos concluídos",
        entries.filter(r => r.status === "rejected").length + " rejeitados", entries.filter(r => r.status === "removed").length + " removidos",
        users.size + " solicitantes", entries.filter(r => ["played","playlist","manual"].includes(r.status)).length + " faixas registradas",
        duration(entries.filter(r => r.status === "played" || r.status === "track-ended")
          .reduce((sum, r) => sum + (r.durationMs ?? 0), 0)) + " em faixas concluídas"].join(" · ");
      controls.append(totals);
      if (select.value && select.value !== current?.id) controls.append(button("Excluir sessão", async () => {
        if (await appDialogs.confirm("Excluir esta sessão e todo o histórico dela?", { accept: "Excluir sessão" })) {
          historyId = null; past = []; await run("sessions.delete", { id: select.value });
        }
      }));
    } else if (tab === "blocked") {
      controls.append(button("Bloquear usuário", async () => {
        const result = await appDialogs.ask("", { title: "Bloquear usuário", accept: "Bloquear",
          input: { label: "ID no formato twitch:123 ou kick:123", required: true }, check: "Remover também os pedidos pendentes" });
        if (result?.value) void run("moderation.blockUser", { text: result.value, remove: result.checked });
      }), button("Bloquear faixa atual", async () => {
        const state = await run("getState");
        if (state?.track?.url) await run("moderation.blockTrack", { text: state.track.url, name: state.track.title });
        else feedback("Nenhuma faixa identificada.");
      }));
      for (const [items, method] of [[data.blockedUsers, "unblockUser"], [data.blockedTracks, "unblockTrack"]]) {
        for (const entry of items) {
          const item = document.createElement("li");
          item.textContent = [entry.name, entry.key, date(entry.at), entry.reason].filter(Boolean).join(" · ");
          item.append(button("Desbloquear", () => run("moderation." + method, { text: entry.key }))); list.append(item);
        }
      }
    }
    renderSource();
  }
  function renderSource() {
    const playing = data?.playing?.trackId === musicState?.track?.id ? data?.playing : null;
    const request = playing?.requestedBy;
    const requester = request && ("Pedido: " + request.username + " · " + request.platform);
    source.textContent = requester || (playing ? "Pedido manual" : musicState?.playingPlaylist ? "Faixa da playlist" :
      musicState?.hasTrack ? "Faixa escolhida manualmente" : "");
    mini.querySelector(".music-track-info").dataset.requester = requester || "";
  }
  const chatFeedback = document.createElement("p");
  chatFeedback.className = "music-command-feedback hint";
  chatFeedback.setAttribute("role", "status");
  chatFeedback.hidden = true;
  document.querySelector("#chat-page .connection-info").after(chatFeedback);
  let feedbackTimer;
  window.musicCommandFeedback = message => {
    feedback(message);
    chatFeedback.textContent = message; chatFeedback.hidden = false;
    clearTimeout(feedbackTimer);
    feedbackTimer = setTimeout(() => { chatFeedback.hidden = true; }, 5500);
  };
  bridge.on("music.requests.changed", refresh);
  bridge.on("music.stateChanged", next => { musicState = next; renderSource(); });
  void bridge.ready().then(async () => {
    await refresh();
    musicState = await run("getState");
    renderSource();
  });
})();

