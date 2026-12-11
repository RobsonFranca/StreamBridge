(() => {
  const form = document.getElementById("connect-form");
  const channelInputs = {
    twitch: document.getElementById("twitch-channel"),
    kick: document.getElementById("kick-channel")
  };
  for (const [platform, input] of Object.entries(channelInputs)) {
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
  const connectButton = document.getElementById("connect-button");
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
  }

  function refreshControls() {
    const platforms = Object.keys(sources);
    const connecting = platforms.some((platform) => sources[platform].status === "connecting");
    const connectedCount = platforms.filter((platform) => sources[platform].status === "connected").length;
    expandChat.hidden = connectedCount === 0;
    if (expandChat.hidden && main.classList.contains("chat-expanded")) setChatExpanded(false);
    const requestedPlatforms = platforms.filter((platform) => channelInputs[platform].value.trim());
    const allRequestedConnected = requestedPlatforms.length > 0
      && requestedPlatforms.every((platform) =>
        sources[platform].status === "connected"
          && sources[platform].channel === channelInputs[platform].value.trim().toLowerCase()
      );

    for (const platform of platforms) {
      channelInputs[platform].disabled =
        sources[platform].status === "connecting" || sources[platform].status === "connected";
    }

    if (connecting) {
      connectButton.textContent = "Cancelar";
      connectButton.classList.add("disconnect");
    } else if (connectedCount > 0 && allRequestedConnected) {
      connectButton.textContent = connectedCount === 1 ? "Desconectar" : "Desconectar ambos";
      connectButton.classList.add("disconnect");
    } else if (connectedCount > 0) {
      connectButton.textContent = "Conectar o restante";
      connectButton.classList.remove("disconnect");
    } else {
      connectButton.textContent = "Conectar";
      connectButton.classList.remove("disconnect");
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

  function appendMessageContent(row, platform, text, emoteTag) {
    const parts = platform === "twitch"
      ? twitchMessageParts(text, emoteTag)
      : kickMessageParts(text);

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
    if (rewardTitle) row.classList.add("event-highlight");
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
        appendMessageContent(preview, platform, reply.text);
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
    appendMessageContent(row, platform, text, emoteTag);
    empty.hidden = true;
    messageList.appendChild(row);
    messageCount += 1;

    while (messages.querySelectorAll(".message").length > maxMessages) {
      messages.querySelector(".message").remove();
    }

    count.textContent = messageCount + (messageCount === 1 ? " mensagem" : " mensagens");
    if (followingChat) scrollChatToBottom();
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

  function addHighlightedRaid(platform, login, displayName, viewers, text) {
    if (typeof login !== "string" || !isHighlightedUser(login)) return;
    const viewerCount = /^\d+$/.test(String(viewers)) ? Number(viewers) : null;
    const label = platform === "twitch" ? "Raid" : "Host";
    const eventLabel = viewerCount === null ? label
      : label + " de " + viewerCount + (viewerCount === 1 ? " espectador" : " espectadores");
    addMessage(platform, displayName || login, null, typeof text === "string" ? text : "",
      null, null, null, null, { highlighted: true, eventLabel });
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

  const { connectTwitch, stopTwitchRewards, setTwitchRewardSession } = createTwitchChat({
    sources,
    setSourceStatus,
    refreshControls,
    startConnectionTimeout,
    failSource,
    finishSource,
    addMessage,
    removeMessage,
    addHighlightedRaid,
    isHighlightedUser,
    maxMessages,
    twitchRewardStatus
  });

  const { connectKick } = createKickChat({
    sources,
    setSourceStatus,
    refreshControls,
    startConnectionTimeout,
    failSource,
    finishSource,
    addMessage,
    removeMessage,
    addHighlightedRaid,
    isHighlightedUser,
    maxMessages
  });

  initializeTwitchLogin({
    captureChat() {
      return Object.fromEntries(Object.keys(sources).map((platform) => [
        platform, { input: channelInputs[platform].value, channel: sources[platform].channel,
          active: ["connecting", "connected"].includes(sources[platform].status) }
      ]));
    },
    restoreChat(chat) {
      for (const [platform, connect] of [["twitch", connectTwitch], ["kick", connectKick]]) {
        const previous = chat[platform];
        channelInputs[platform].value = previous.input;
        if (previous.active) connect(previous.channel);
      }
      refreshControls();
    },
    setSession: setTwitchRewardSession
  });

  form.addEventListener("submit", (event) => {
    event.preventDefault();
    if (chatSoundEnabled.checked && alertAudio?.state !== "running") void enableAlertAudio();

    const platforms = Object.keys(sources);
    const connecting = platforms.filter((platform) => sources[platform].status === "connecting");
    if (connecting.length > 0) {
      connecting.forEach(disconnectSource);
      return;
    }

    const channels = {
      twitch: channelInputs.twitch.value.trim().replace(/^#/, "").toLowerCase(),
      kick: channelInputs.kick.value.trim().replace(/^#/, "").toLowerCase()
    };
    const requestedPlatforms = platforms.filter((platform) => channels[platform]);
    if (requestedPlatforms.length === 0) {
      setSourceStatus("twitch", "informe ao menos um canal", "error");
      setSourceStatus("kick", "informe ao menos um canal", "error");
      return;
    }

    const allRequestedConnected = requestedPlatforms.every((platform) =>
      sources[platform].status === "connected"
        && sources[platform].channel === channels[platform]
    );
    if (allRequestedConnected) {
      requestedPlatforms.forEach(disconnectSource);
      return;
    }

    if (!platforms.some((platform) => sources[platform].status === "connected")) {
      resetMessages();
    }

    for (const platform of requestedPlatforms) {
      const source = sources[platform];
      const validChannel = platform === "kick"
        ? /^[a-z0-9_-]{1,25}$/.test(channels[platform])
        : /^[a-z0-9_]{1,25}$/.test(channels[platform]);
      if (!validChannel) {
        setSourceStatus(platform, "nome de canal inválido", "error");
        continue;
      }
      if (source.status === "connected" && source.channel === channels[platform]) {
        continue;
      }
      if (source.status === "connected") {
        setSourceStatus(platform, "desconecte para trocar de canal", "error");
        continue;
      }

      channelInputs[platform].value = channels[platform];
      if (platform === "kick") {
        connectKick(channels[platform]);
      } else {
        connectTwitch(channels[platform]);
      }
    }
  });
})();
