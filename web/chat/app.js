(() => {
  const connections = Object.fromEntries([...document.querySelectorAll("[data-chat-source]")].map(form => [
    form.dataset.chatSource, { form, input: form.querySelector("input"), button: form.querySelector("button") }
  ]));
  for (const [platform, { input }] of Object.entries(connections)) {
    const storageKey = "chatLive.channel." + platform;
    try {
      input.value = localStorage.getItem(storageKey) ?? input.value;
    } catch {
      // Keep the default when local storage is unavailable.
    }
    input.addEventListener("input", () => {
      try {
        localStorage.setItem(storageKey, input.value.trim());
      } catch {
        // The channel is still available for the current session.
      }
    });
  }
  document.addEventListener("click", event => {
    const button = event.target.closest("button");
    if (button?.id === "open-reward-monitor") {
      refreshControls();
      document.getElementById("reward-monitor").showModal();
    } else if (button?.id === "inspect-kick-redemptions") {
      void inspectKickRedemptions(button);
    } else if (button?.id === "clear-reward-monitor") {
      document.getElementById("reward-monitor-log").replaceChildren();
    } else if (button?.dataset.monitorSource) {
      connections[button.dataset.monitorSource].form.requestSubmit();
    }
  });


  const expandChat = document.getElementById("expand-chat");
  const main = expandChat.closest("main");
  const twitchRewardStatus = document.getElementById("twitch-reward-status");
  const messages = document.getElementById("messages");
  const messageList = document.getElementById("message-list");
  const resumeChat = document.getElementById("resume-chat");
  const chatAlertEnabled = document.getElementById("chat-alert-enabled");
  const chatSoundEnabled = document.getElementById("chat-sound-enabled");
  const chatSoundTest = document.getElementById("chat-sound-test");
  const chatSoundStatus = document.getElementById("chat-sound-status");
  const chatSoundVolume = document.getElementById("chat-sound-volume");
  const chatSoundVolumeValue = document.getElementById("chat-sound-volume-value");
  const chatSettings = document.getElementById("chat-settings");
  const customHighlights = document.getElementById("custom-highlights");
  const highlightUsers = document.getElementById("highlight-users");
  const chatWindowAlert = document.getElementById("chat-window-alert");
  const alertTitle = document.getElementById("chat-window-alert-title");
  const alertAuthor = document.getElementById("chat-window-alert-author");
  const empty = document.getElementById("empty");
  const count = document.getElementById("count");
  const maxMessages = 300;
  let messageCount = 0;
  const chatAlertIdleTime = 60_000;
  let lastChatActivity = null;
  let alertAudio;
  let visualAlertTimer;
  let alertedRow;
  const highlightStorageKey = "chatLive.highlightUsers";
  const alertSettingsKey = "chatLive.alertSettings";
  try {
    highlightUsers.value = localStorage.getItem(highlightStorageKey) || "";
  } catch {
    // Some browsers disable storage for local HTML files.
  }
  highlightUsers.addEventListener("input", () => {
    try {
      localStorage.setItem(highlightStorageKey, highlightUsers.value);
    } catch {
      // The list still works for the current session.
    }
  });

  function isHighlightedUser(login) {
    if (customHighlights.hidden || !login) return false;
    const name = login.toLowerCase();
    return highlightUsers.value.toLowerCase().split(/[\s,;]+/)
      .some((entry) => entry.replace(/^@/, "") === name);
  }

  try {
    const saved = JSON.parse(localStorage.getItem(alertSettingsKey));
    if (saved) {
      chatAlertEnabled.checked = saved.visual === true;
      chatSoundEnabled.checked = saved.sound === true;
      if (Number.isInteger(saved.volume) && saved.volume >= 0 && saved.volume <= 100) {
        chatSoundVolume.value = String(saved.volume);
      }
    }
  } catch {
    // Keep the form defaults when saved settings are unavailable.
  }
  chatSoundVolumeValue.value = chatSoundVolume.value + "%";

  function saveAlertSettings() {
    try {
      localStorage.setItem(alertSettingsKey, JSON.stringify({
        visual: chatAlertEnabled.checked,
        sound: chatSoundEnabled.checked,
        volume: chatSoundVolume.valueAsNumber
      }));
    } catch {
      // Settings still apply for the current session.
    }
  }

  if (chatSoundEnabled.checked) {
    document.addEventListener("click", () => {
      if (chatSoundEnabled.checked && !alertAudio) void enableAlertAudio();
    }, { once: true });
  }

  chatAlertEnabled.addEventListener("change", () => {
    if (!chatAlertEnabled.checked && !alertedRow?.classList.contains("priority-alert")) clearVisualAlert();
    saveAlertSettings();
  });

  document.getElementById("open-chat-settings").addEventListener("click", () => {
    chatSettings.showModal();
  });

  chatSoundVolume.addEventListener("input", () => {
    chatSoundVolumeValue.value = chatSoundVolume.value + "%";
    saveAlertSettings();
  });

  async function enableAlertAudio() {
    chatSoundStatus.textContent = "";
    try {
      const AudioContext = window.AudioContext || window.webkitAudioContext;
      alertAudio ??= new AudioContext();
      await alertAudio.resume();
      return true;
    } catch {
      chatSoundStatus.textContent = "O navegador não conseguiu ativar o som.";
      return false;
    }
  }

  chatSoundEnabled.addEventListener("change", async () => {
    saveAlertSettings();
    if (chatSoundEnabled.checked) await enableAlertAudio();
    else chatSoundStatus.textContent = "";
  });

  chatSoundTest.addEventListener("click", async () => {
    if (await enableAlertAudio()) playChatAlert();
  });

  function playChatAlert() {
    const level = chatSoundVolume.valueAsNumber / 100;
    if (alertAudio?.state !== "running" || level === 0) return;
    const oscillator = alertAudio.createOscillator();
    const volume = alertAudio.createGain();
    const now = alertAudio.currentTime;
    oscillator.frequency.setValueAtTime(660, now);
    oscillator.frequency.setValueAtTime(880, now + 0.12);
    volume.gain.setValueAtTime(0, now);
    volume.gain.linearRampToValueAtTime(0.12 * level, now + 0.02);
    volume.gain.linearRampToValueAtTime(0, now + 0.28);
    oscillator.connect(volume);
    volume.connect(alertAudio.destination);
    oscillator.addEventListener("ended", () => {
      oscillator.disconnect();
      volume.disconnect();
    }, { once: true });
    oscillator.start(now);
    oscillator.stop(now + 0.28);
  }

  function clearVisualAlert() {
    window.clearTimeout(visualAlertTimer);
    alertedRow?.classList.remove("chat-alert", "priority-alert");
    alertedRow = null;
    chatWindowAlert.hidden = true;
  }

  function showVisualAlert(row, priority) {
    if (!priority && alertedRow?.classList.contains("priority-alert")) return;
    clearVisualAlert();
    const divider = document.createElement("span");
    divider.className = "new-chat-divider";
    divider.textContent = priority ? "Aviso prioritário" : "Novas mensagens";
    row.append(divider);
    row.classList.add("chat-alert");
    row.classList.toggle("priority-alert", Boolean(priority));
    alertedRow = row;
    alertTitle.textContent = priority?.argumentText ?? "Nova mensagem no chat";
    alertAuthor.textContent = priority ? priority.author + " · " + sources[priority.platform].label : "";
    chatWindowAlert.hidden = false;
    visualAlertTimer = window.setTimeout(clearVisualAlert, 3000);
  }

  commandManager.register({
    name: "force", description: "Exibe um aviso prioritário no chat.", syntax: "!force [mensagem]",
    handler(context) {
      showVisualAlert(context.row, context);
      if (chatSoundEnabled.checked) playChatAlert();
    }
  });
  commandManager.register({
    name: "note", description: "Adiciona uma anotação privada que você pode dispensar.",
    syntax: "!note [mensagem]", aliases: ["fixed"], handler: initializePrivateNotes()
  });
  if (window.StreamBridge?.isDesktop) registerMusicCommands();
  commandManager.restore();
  let followingChat = true;
  let lastScrollTop = messages.scrollTop;

  function scrollChatToBottom() {
    if (main.hidden) return;
    messages.scrollTop = messages.scrollHeight;
    lastScrollTop = messages.scrollTop;
  }

  function followChat() {
    if (main.hidden) return;
    const scrollTop = messages.scrollTop;
    const atBottom = messages.scrollHeight - messages.clientHeight - scrollTop <= 4;
    if (atBottom || scrollTop < lastScrollTop) followingChat = atBottom;
    if (followingChat) {
      scrollChatToBottom();
    } else {
      lastScrollTop = scrollTop;
    }
    resumeChat.hidden = followingChat;
  }

  resumeChat.addEventListener("click", () => {
    followingChat = true;
    scrollChatToBottom();
    messages.focus({ preventScroll: true });
    resumeChat.hidden = true;
  });
  messages.addEventListener("scroll", followChat, { passive: true });
  const chatResizeObserver = new ResizeObserver(followChat);
  chatResizeObserver.observe(messages);
  chatResizeObserver.observe(messageList);

  function setChatExpanded(expanded) {
    main.classList.toggle("chat-expanded", expanded);
    expandChat.textContent = expanded ? "Sair da tela cheia" : "Tela cheia";
    if (followingChat) scrollChatToBottom();
  }

  expandChat.addEventListener("click", () => {
    setChatExpanded(!main.classList.contains("chat-expanded"));
  });
  document.addEventListener("keydown", (event) => {
    if (event.key === "Escape" && !document.querySelector("dialog[open]") && main.classList.contains("chat-expanded")) {
      setChatExpanded(false);
    }
  });
  const sources = {
    twitch: createSource("Twitch"),
    kick: createSource("Kick")
  };

  function setSourceStatus(platform, text, state) {
    const status = document.getElementById(platform + "-status");
    status.textContent = sources[platform].label + ": " + text;
    status.dataset.state = state;
    window.streamBridgeDiagnostics?.chat(platform, state);
  }

  for (const platform of Object.keys(sources)) window.streamBridgeDiagnostics?.chat(platform, "idle");

  function refreshControls() {
    expandChat.hidden = !Object.values(sources).some(source => source.status === "connected");
    if (expandChat.hidden && main.classList.contains("chat-expanded")) setChatExpanded(false);
    for (const [platform, { input, button }] of Object.entries(connections)) {
      const { status, label } = sources[platform];
      const action = status === "connecting" ? "Cancelar" : status === "connected" ? "Desconectar" : "Conectar";
      input.disabled = status === "connecting" || status === "connected";
      button.textContent = action;
      button.setAttribute("aria-label", action + " " + label);
      button.classList.toggle("disconnect", input.disabled);
    }
    for (const button of document.querySelectorAll("[data-monitor-source]")) {
      const { status, label, channel } = sources[button.dataset.monitorSource];
      const input = connections[button.dataset.monitorSource].input;
      const action = status === "connecting" ? "Cancelar conexão" : status === "connected" ? "Desconectar" : "Conectar";
      const name = status === "connected" || status === "connecting" ? channel : input.value.trim();
      button.textContent = [label, name, action].filter(Boolean).join(" · ");
    }
  }

  function resetMessages() {
    clearVisualAlert();
    messages.querySelectorAll(".message").forEach((message) => message.remove());
    messageCount = 0;
    lastChatActivity = null;
    count.textContent = "0 mensagens";
    empty.hidden = false;
    followingChat = true;
    scrollChatToBottom();
    resumeChat.hidden = true;
  }

  function messageParts(platform, text, emoteTag) {
    return platform === "twitch" ? twitchMessageParts(text, emoteTag) : kickMessageParts(text);
  }

  function appendMessageContent(row, parts) {
    for (const part of parts) {
      if (part.type === "text") {
        row.appendChild(document.createTextNode(part.value));
        continue;
      }

      const image = document.createElement("img");
      image.className = "emote";
      image.src = part.url;
      image.alt = part.alt;
      image.title = part.alt;
      image.loading = "lazy";
      image.decoding = "async";
      image.addEventListener("error", () => {
        image.replaceWith(document.createTextNode(part.fallback));
      }, { once: true });
      row.appendChild(image);
    }
  }

  function addMessage(platform, nickname, color, text, timestamp, emoteTag, id, rewardTitle,
    { reply, highlighted, eventLabel, author } = {}) {
    followChat();
    let sentAt = timestamp ? new Date(timestamp) : new Date();
    if (Number.isNaN(sentAt.getTime())) {
      sentAt = new Date();
    }

    const row = document.createElement("p");
    row.className = "message";
    if (highlighted) row.classList.add("user-highlight");
    if (rewardTitle || eventLabel) row.classList.add("event-highlight");
    if (!rewardTitle && !eventLabel) {
      const now = performance.now();
      const executed = author && commandManager.dispatch({
        platform, channel: sources[platform].channel, author: nickname, text, eventId: id, row,
        userId: author.userId, roles: author.roles
      });
      if (executed !== "force" && lastChatActivity !== null && now - lastChatActivity >= chatAlertIdleTime) {
        if (chatAlertEnabled.checked) showVisualAlert(row);
        if (chatSoundEnabled.checked) playChatAlert();
      }
      lastChatActivity = now;
    }
    row.dataset.platform = platform;
    row.dataset.channel = sources[platform].channel;
    if (id != null) row.dataset.messageId = String(id);

    if (reply) {
      const preview = document.createElement("span");
      preview.className = "reply-preview";
      if (reply.id != null) preview.dataset.parentId = String(reply.id);
      preview.textContent = reply.name ? "Respondendo a @" + reply.name : "Respondendo a uma mensagem";
      if (reply.text) {
        preview.append(document.createTextNode(" — "));
        appendMessageContent(preview, messageParts(platform, reply.text));
      }
      row.append(preview);
    }

    const time = document.createElement("time");
    time.className = "time";
    time.dateTime = sentAt.toISOString();
    time.textContent = sentAt.toLocaleTimeString();

    const icon = document.createElement("img");
    icon.className = "platform-icon";
    icon.src = document.getElementById(platform + "-icon").src;
    icon.alt = sources[platform].label;
    icon.title = sources[platform].label;

    const name = document.createElement("span");
    name.className = "name";
    name.textContent = nickname;
    if (author?.userId != null) name.title = platform + ":" + author.userId;
    if (/^#[0-9a-f]{6}$/i.test(color || "")) {
      name.style.color = color;
    }

    row.append(time, icon, name, document.createTextNode(": "));
    if (rewardTitle || eventLabel) {
      const reward = document.createElement("strong");
      reward.textContent = eventLabel || "Resgate · " + rewardTitle;
      row.append(reward);
      if (text) row.append(document.createTextNode(" — "));
    }
    const parts = messageParts(platform, text, emoteTag);
    appendMessageContent(row, parts);
    empty.hidden = true;
    messageList.appendChild(row);
    messageCount += 1;

    while (messages.querySelectorAll(".message").length > maxMessages) {
      messages.querySelector(".message").remove();
    }

    count.textContent = messageCount + (messageCount === 1 ? " mensagem" : " mensagens");
    if (followingChat) scrollChatToBottom();
    if (author && !rewardTitle && !eventLabel) {
      window.publishOverlayChat?.({ platform, channel: sources[platform].channel, id, name: nickname,
        userId: author.userId, login: author.login, roles: author.roles, isBot: author.isBot,
        color, text, timestamp: sentAt.toISOString(), parts, badges: author.badges, reply });
    }
  }

  function removeMessage(platform, id) {
    if (id == null || id === "") return;
    for (const row of messages.querySelectorAll(".message")) {
      if (row.dataset.platform !== platform || row.dataset.channel !== sources[platform].channel) continue;
      if (row.dataset.messageId === String(id)) {
        row.remove();
        messageCount -= 1;
      } else {
        const preview = row.querySelector(".reply-preview");
        if (preview?.dataset.parentId === String(id)) {
          preview.textContent = "Respondendo a uma mensagem excluída";
        }
      }
    }
    count.textContent = messageCount + (messageCount === 1 ? " mensagem" : " mensagens");
    empty.hidden = Boolean(messages.querySelector(".message"));
  }

  function addChatEvent(platform, { name, label, text, timestamp, id, emotes }) {
    addMessage(platform, typeof name === "string" && name.trim() ? name : "Usuário",
      null, typeof text === "string" ? text : "", timestamp, emotes, id, null, { eventLabel: label });
  }

  function disconnectSource(platform) {
    const source = sources[platform];
    source.attempt += 1;
    if (platform === "twitch") stopTwitchRewards();
    clearTimeoutFor(source);
    if (source.requestController) {
      source.requestController.abort();
      source.requestController = null;
    }
    if (source.socket) {
      const currentSocket = source.socket;
      source.socket = null;
      currentSocket.close();
    }
    source.status = "idle";
    source.channel = "";
    setSourceStatus(platform, "desconectado", "idle");
    refreshControls();
  }

  function failSource(platform, attempt, message) {
    const source = sources[platform];
    if (source.attempt !== attempt) return;
    source.attempt += 1;
    if (platform === "twitch") stopTwitchRewards();
    clearTimeoutFor(source);
    if (source.requestController) {
      source.requestController.abort();
      source.requestController = null;
    }
    if (source.socket) {
      const currentSocket = source.socket;
      source.socket = null;
      currentSocket.close();
    }
    source.status = "error";
    setSourceStatus(platform, message, "error");
    refreshControls();
  }

  function finishSource(platform, attempt) {
    const source = sources[platform];
    if (source.attempt !== attempt) return;
    clearTimeoutFor(source);
    if (lastChatActivity === null) lastChatActivity = performance.now();
    source.status = "connected";
    setSourceStatus(platform, "conectado: " + source.channel, "connected");
    refreshControls();
  }

  function startConnectionTimeout(platform, attempt) {
    const source = sources[platform];
    clearTimeoutFor(source);
    source.timeout = window.setTimeout(() => {
      if (source.attempt === attempt && source.status === "connecting") {
        failSource(platform, attempt, "tempo esgotado ao conectar");
      }
    }, 20000);
  }

  function appendRewardMonitorRow(row) {
    const log = document.getElementById("reward-monitor-log");
    const follow = log.scrollHeight - log.scrollTop - log.clientHeight < 24;
    log.append(row);
    if (log.childElementCount > 100) log.firstElementChild.remove();
    if (follow) log.scrollTop = log.scrollHeight;
  }

  function redactMonitorCredentials(key, value) {
    const credentialKey = /authorization|auth$|authentication|token|password|passwd|secret|cookie|apikey|accesskey|privatekey|credential|signature|sessionid|^session$|^code$/i;
    const hidden = "[oculto]";
    const redactText = value => value
      .replace(/\b(?:Bearer|Basic|OAuth)\s+[^\s,;"']+/gi, scheme => scheme.split(/\s/)[0] + " " + hidden)
      .replace(/([?&](?:[^&#=\s]*(?:token|secret|password|api[-_]?key|credential|signature)|auth|code)=)[^&#\s]+/gi, "$1" + hidden);
    if (credentialKey.test(key.replace(/[^a-z0-9]/gi, ""))) return hidden;
    if (typeof value !== "string") return value;

    if (/^\s*[{[]/.test(value)) {
      try {
        const parsed = JSON.parse(value);
        const sanitized = JSON.stringify(parsed, redactMonitorCredentials);
        return sanitized === JSON.stringify(parsed) ? value : sanitized;
      } catch {
        // Keep non-JSON strings readable.
      }
    }
    return redactText(value);
  }

  function showKickRedemptionFrame(raw, envelope, data, room, eventName) {
    if (!document.getElementById("reward-monitor")?.open) return;

    const sanitizedEnvelope = JSON.stringify(envelope, redactMonitorCredentials);
    const safeRaw = sanitizedEnvelope === JSON.stringify(envelope) ? raw : sanitizedEnvelope;
    let decoded = data;
    if (typeof data === "string") {
      try { decoded = JSON.parse(data); }
      catch { decoded = data; }
    }

    const row = document.createElement("li");
    const details = document.createElement("details");
    const summary = document.createElement("summary");
    summary.textContent = [
      new Date().toLocaleTimeString(), "Kick", eventName, room || "Canal Pusher ausente no frame"
    ].join(" · ");
    const text = document.createElement("pre");
    text.textContent = [
      "Envelope recebido", safeRaw, "", "Conteúdo de data",
      decoded === undefined ? "(campo ausente)" : JSON.stringify(decoded, redactMonitorCredentials, 2)
    ].join("\n");
    details.append(summary, text);
    row.append(details);
    appendRewardMonitorRow(row);
  }

  async function inspectKickRedemptions(button) {
    const method = "rewards.kick.inspectRedemptions";
    const bridge = window.StreamBridge;
    const status = document.getElementById("kick-redemptions-status").value;
    const row = document.createElement("li");
    const details = document.createElement("details");
    const summary = document.createElement("summary");
    const output = document.createElement("pre");
    summary.textContent = [new Date().toLocaleTimeString(), "Kick API", "GET redemptions", "status=" + status].join(" · ");
    output.textContent = "Consultando a primeira página…";
    details.open = true;
    details.append(summary, output);
    row.append(details);
    appendRewardMonitorRow(row);

    button.disabled = true;
    try {
      if (!bridge?.hasCapability(method)) {
        output.textContent = "Consulta indisponível nesta versão do Desktop.";
        return;
      }
      const response = await bridge.invoke(method, { status }, { timeoutMs: 30000 });
      output.textContent = JSON.stringify(response, redactMonitorCredentials, 2);
    } catch (error) {
      output.textContent = redactMonitorCredentials("", error.message || "A consulta falhou.");
    } finally {
      button.disabled = false;
    }
  }

  function relayRedemption(platform, event) {
    const bridge = window.StreamBridge;
    const method = "rewards." + platform + ".redeemed";
    let resultLine;
    if (document.getElementById("reward-monitor")?.open) {

      const row = document.createElement("li");
      const details = document.createElement("pre");
      const eventName = platform === "kick" ? "RewardRedeemedEvent" : event.type || "Resgate de pontos";
      details.textContent = [
        new Date().toLocaleTimeString(), sources[platform].label, eventName,
        JSON.stringify({
          canal: event.channel, recompensa: event.reward?.slice(0, 200), idRecompensa: event.rewardId,
          idResgate: event.id, custo: event.cost
        }, null, 2)
      ].join("\n");
      resultLine = document.createElement("p");
      resultLine.textContent = "Encaminhando ao Desktop…";
      row.append(details, resultLine);
      appendRewardMonitorRow(row);
    }
    if (!bridge?.hasCapability(method)) {
      if (resultLine) resultLine.textContent = "Encaminhamento indisponível nesta versão do Desktop.";
      return;
    }
    const options = platform === "kick" && !event.rewardId ? { timeoutMs: 30000 } : undefined;
    void bridge.invoke(method, event, options).then(result => {
      if (!resultLine) return;
      if (result?.status === "unresolved") {
        resultLine.textContent = "A Kick não enviou o ID e o catálogo não identificou uma recompensa única.";
        return;
      }
      const outcome = result?.status === "published" || result === true
        ? "Alerta enviado ao servidor de overlays."
        : "Resgate recebido sem disparar alerta. Verifique o vínculo e se a ação está ativa. Resgates repetidos são ignorados.";
      resultLine.textContent = result?.resolvedId ? "ID encontrado no catálogo: " + result.resolvedId + " · " + outcome : outcome;
    }).catch(error => {
      if (resultLine) resultLine.textContent = "Falha no encaminhamento (" + (error.code || "erro desconhecido") + ").";
      console.warn("Não foi possível encaminhar o resgate de " + platform + ".", error.code);
    });
  }

  const { connectTwitch, stopTwitchRewards, setTwitchRewardSession } = createTwitchChat({
    onRedemption: event => relayRedemption("twitch", event),
    sources,
    setSourceStatus,
    refreshControls,
    startConnectionTimeout,
    failSource,
    finishSource,
    addMessage,
    removeMessage,
    addChatEvent,
    isHighlightedUser,
    maxMessages,
    twitchRewardStatus
  });

  const { connectKick } = createKickChat({
    onRedemption: event => relayRedemption("kick", event),
    onRedemptionFrame: showKickRedemptionFrame,
    sources,
    setSourceStatus,
    refreshControls,
    startConnectionTimeout,
    failSource,
    finishSource,
    addMessage,
    removeMessage,
    addChatEvent,
    isHighlightedUser,
    maxMessages
  });
  const platforms = {
    twitch: { connect: connectTwitch, pattern: /^[a-z0-9_]{1,25}$/ },
    kick: { connect: connectKick, pattern: /^[a-z0-9_-]{1,25}$/ }
  };

  if (!window.StreamBridge?.isDesktop) initializeTwitchLogin({
    captureChat() {
      return Object.fromEntries(Object.keys(sources).map((platform) => [
        platform, { input: connections[platform].input.value, channel: sources[platform].channel,
          active: ["connecting", "connected"].includes(sources[platform].status) }
      ]));
    },
    restoreChat(chat) {
      for (const [platform, { connect }] of Object.entries(platforms)) {
        const previous = chat?.[platform];
        if (!previous) continue;
        connections[platform].input.value = previous.input;
        if (previous.active) connect(previous.channel);
      }
      refreshControls();
    },
    setSession: setTwitchRewardSession
  });

  for (const [platform, { form, input }] of Object.entries(connections)) {
    form.addEventListener("submit", event => {
      event.preventDefault();
      if (chatSoundEnabled.checked && alertAudio?.state !== "running") void enableAlertAudio();
      const source = sources[platform];
      if (source.status === "connecting" || source.status === "connected") {
        disconnectSource(platform);
        return;
      }
      const channel = input.value.trim().replace(/^#/, "").toLowerCase();
      const { connect, pattern } = platforms[platform];
      if (!pattern.test(channel)) {
        setSourceStatus(platform, channel ? "nome de canal inválido" : "informe o canal", "error");
        input.focus();
        return;
      }
      if (!Object.values(sources).some(item => item.status === "connecting" || item.status === "connected")) resetMessages();
      input.value = channel;
      connect(channel);
    });
  }
  refreshControls();
})();
