function parseTags(rawTags) {
  const tags = {};
  for (const item of rawTags.split(";")) {
    const separator = item.indexOf("=");
    if (separator !== -1) {
      tags[item.slice(0, separator)] = item.slice(separator + 1);
    }
  }
  return tags;
}

function unescapeTag(value) {
  return value.replace(/\\([snr:\\])/g, (_, escaped) => ({
    s: " ",
    n: "\n",
    r: "\r",
    ":": ";",
    "\\": "\\"
  })[escaped]);
}

function twitchMessageParts(text, emoteTag) {
  const ranges = [];
  for (const group of (emoteTag || "").split("/")) {
    const separator = group.indexOf(":");
    if (separator < 1) continue;

    const emoteId = group.slice(0, separator);
    if (!/^[a-zA-Z0-9_-]+$/.test(emoteId)) continue;
    for (const position of group.slice(separator + 1).split(",")) {
      const match = position.match(/^(\d+)-(\d+)$/);
      if (!match) continue;
      const start = Number(match[1]);
      const end = Number(match[2]);
      if (start <= end && end < text.length) {
        ranges.push({ start, end, emoteId });
      }
    }
  }

  ranges.sort((left, right) => left.start - right.start);
  const parts = [];
  let cursor = 0;
  for (const range of ranges) {
    if (range.start < cursor) continue;
    if (range.start > cursor) {
      parts.push({ type: "text", value: text.slice(cursor, range.start) });
    }

    const fallback = text.slice(range.start, range.end + 1);
    parts.push({
      type: "emote",
      url: "https://static-cdn.jtvnw.net/emoticons/v2/"
        + encodeURIComponent(range.emoteId) + "/default/dark/1.0",
      alt: fallback,
      fallback
    });
    cursor = range.end + 1;
  }
  if (cursor < text.length || parts.length === 0) {
    parts.push({ type: "text", value: text.slice(cursor) });
  }
  return parts;
}

function createTwitchChat({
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
  onRedemption,
  twitchRewardStatus
}) {
  let badgeLookup;

  async function loadBadges(lookup, key) {
    if (lookup.catalogs.has(key)) return;
    const catalog = new Map();
    lookup.catalogs.set(key, catalog);
    const endpoint = key === "global" ? "/global" : "?broadcaster_id=" + encodeURIComponent(key);
    try {
      const response = await fetch("https://api.twitch.tv/helix/chat/badges" + endpoint, {
        headers: lookup.headers, signal: lookup.controller.signal
      });
      if (!response.ok) return;
      const { data } = await response.json();
      for (const set of data) {
        for (const version of set.versions) {
          const url = version.image_url_2x || version.image_url_1x;
          if (typeof url === "string" && url.startsWith("https://static-cdn.jtvnw.net/badges/")) {
            catalog.set(set.set_id + "/" + version.id, url);
          }
        }
      }
    } catch {
      // The overlay keeps its standard badge images and symbols when the catalog is unavailable.
    }
  }

  function addTwitchMessage(tags, prefix, text) {
    const login = prefix.split("!")[0];
    const room = tags["room-id"];
    if (badgeLookup && /^[0-9]+$/.test(room ?? "") && !badgeLookup.catalogs.has(room)) {
      if (badgeLookup.catalogs.size >= 12) {
        const stale = [...badgeLookup.catalogs.keys()].find(key => key !== "global");
        badgeLookup.catalogs.delete(stale);
      }
      void loadBadges(badgeLookup, room);
    }
    const chatBadges = (tags.badges || "").split(",").filter(Boolean).map(badge => {
      const [name, version] = badge.split("/");
      const url = badgeLookup?.catalogs.get(room)?.get(badge) ?? badgeLookup?.catalogs.get("global")?.get(badge);
      return { name, version, url };
    });
    const badges = chatBadges.map(badge => badge.name);
    const moderator = tags.mod === "1" || badges.includes("moderator");
    const roles = [];
    if (badges.includes("broadcaster")) roles.push("broadcaster");
    if (moderator) roles.push("moderator");
    if (tags.vip === "1" || badges.includes("vip")) roles.push("vip");
    if (tags.subscriber === "1" || badges.includes("subscriber")) roles.push("subscriber");
    if (badges.includes("founder")) roles.push("founder");
    const reply = tags["reply-parent-msg-id"] ? {
      id: tags["reply-parent-msg-id"],
      name: unescapeTag(tags["reply-parent-display-name"] || tags["reply-parent-user-login"] || ""),
      text: unescapeTag(tags["reply-parent-msg-body"] || "")
    } : null;
    addMessage(
      "twitch",
      unescapeTag(tags["display-name"] || login),
      tags.color,
      text,
      chatEventCount(tags["tmi-sent-ts"]) || undefined,
      tags.emotes,
      tags.id,
      null,
      { reply, highlighted: moderator || isHighlightedUser(login),
        author: { userId: tags["user-id"], login, roles, badges: chatBadges, isBot: badges.includes("bot") } }
    );
  }

  function addTwitchNotice(tags, text) {
    const displayName = unescapeTag(tags["display-name"] || tags.login || "");
    const sentAt = chatEventCount(tags["tmi-sent-ts"]) || undefined;
    const type = tags["msg-id"];
    let name = displayName;
    let label;
    if (type === "raid") {
      name = unescapeTag(tags["msg-param-displayName"] || tags["msg-param-login"] || "") || displayName;
      const viewers = chatEventCount(tags["msg-param-viewerCount"]);
      label = viewers ? "Raid · " + formatChatEventCount(viewers, "espectador", "espectadores") : "Raid";
    } else if (type === "sub" || type === "resub") {
      label = type === "sub" ? "Nova inscrição" : "Renovação de inscrição";
      const months = chatEventCount(tags["msg-param-cumulative-months"]);
      const streak = tags["msg-param-should-share-streak"] === "1"
        ? chatEventCount(tags["msg-param-streak-months"]) : 0;
      if (months) label += " · " + formatChatEventCount(months, "mês", "meses");
      if (streak) label += " · " + formatChatEventCount(streak, "mês seguido", "meses seguidos");
    } else if (type === "viewermilestone" && tags["msg-param-category"] === "watch-streak") {
      const streams = chatEventCount(tags["msg-param-value"]);
      label = "Sequência de lives";
      if (streams) label += " · " + formatChatEventCount(streams, "live seguida", "lives seguidas");
    } else {
      return;
    }

    addChatEvent("twitch", { name, label, text, timestamp: sentAt, id: tags.id, emotes: tags.emotes });
  }

  let twitchRewards;
  let rewardSession;

  function setTwitchRewardSession(session) {
    stopTwitchRewards();
    rewardSession = session;
    badgeLookup?.controller.abort();
    badgeLookup = null;
    if (session && window.StreamBridge?.isDesktop) {
      badgeLookup = {
        controller: new AbortController(), catalogs: new Map(),
        headers: { Authorization: "Bearer " + session.token, "Client-Id": session.account.client_id }
      };
      void loadBadges(badgeLookup, "global");
      if (/^[0-9]+$/.test(session.account.user_id)) void loadBadges(badgeLookup, session.account.user_id);
    }
    if (sources.twitch.status === "connected") connectTwitchRewards(sources.twitch.channel);
  }

  function stopTwitchRewards() {
    if (twitchRewards) {
      twitchRewards.abort();
      twitchRewards = null;
    }
    twitchRewardStatus.textContent = "";
  }

  async function connectTwitchRewards(channel) {
    if (!rewardSession) return;
    const { token, account } = rewardSession;
    if (account.login.toLowerCase() !== channel) {
      twitchRewardStatus.textContent = "Os resgates ficam disponíveis no canal de @" + account.login + ".";
      return;
    }

    const controller = new AbortController();
    twitchRewards = controller;
    const { signal } = controller;
    twitchRewardStatus.textContent = "Ativando resgates da Twitch…";

    try {
      const broadcaster = { broadcaster_user_id: account.user_id };
      const subscriptions = [
        ["channel.channel_points_custom_reward_redemption.add", "1", broadcaster],
        ["channel.channel_points_automatic_reward_redemption.add", "2", broadcaster]
      ];
      const seen = new Set();
      const endpoint = "wss://eventsub.wss.twitch.tv/ws";
      let activeSocket;
      let retryTimer;
      signal.addEventListener("abort", () => window.clearTimeout(retryTimer), { once: true });

      function openSocket(url, previousSocket) {
        const socket = new WebSocket(url);
        const close = () => socket.close();
        signal.addEventListener("abort", close, { once: true });
        socket.addEventListener("close", () => {
          signal.removeEventListener("abort", close);
          if (signal.aborted || (activeSocket && activeSocket !== socket)) return;
          activeSocket = null;
          if (socket.subscriptionFailed) return;
          twitchRewardStatus.textContent = "Reconectando aos eventos da Twitch…";
          retryTimer = window.setTimeout(() => openSocket(endpoint), 3000);
        });

        socket.addEventListener("message", async (frame) => {
          if (signal.aborted) return;
          try {
            const { metadata, payload } = JSON.parse(frame.data);
            switch (metadata.message_type) {
              case "session_welcome": {
                activeSocket = socket;
                if (previousSocket) {
                  previousSocket.close();
                  break;
                }
                const results = await Promise.all(subscriptions.map(([type, version, condition]) =>
                  fetch("https://api.twitch.tv/helix/eventsub/subscriptions", {
                    method: "POST",
                    headers: {
                      Authorization: "Bearer " + token,
                      "Client-Id": account.client_id,
                      "Content-Type": "application/json"
                    },
                    body: JSON.stringify({
                      type, version,
                      condition,
                      transport: { method: "websocket", session_id: payload.session.id }
                    }),
                    signal
                  })
                ));
                if (signal.aborted || activeSocket !== socket) return;
                if (results.every((result) => !result.ok)) {
                  socket.subscriptionFailed = true;
                  twitchRewardStatus.textContent = "Falha ao ativar eventos (HTTP "
                    + results.map((result) => result.status).join(" / ") + ").";
                  socket.close();
                } else {
                  twitchRewardStatus.textContent = results.every((result) => result.ok)
                    ? "Resgates da Twitch ativos."
                    : "Resgates da Twitch parcialmente ativos.";
                }
                break;
              }
              case "session_reconnect":
                if (activeSocket === socket) openSocket(payload.session.reconnect_url, socket);
                break;
              case "notification": {
                const event = payload.event;
                if (seen.has(metadata.message_id)) break;
                seen.add(metadata.message_id);
                if (seen.size > maxMessages) seen.delete(seen.values().next().value);
                const user = event.user_name || event.user_login || "Usuário";
                const input = event.user_input || event.message?.text || "";
                const reward = event.reward?.title || event.reward?.type?.replace(/_/g, " ") || "Pontos do canal";
                addMessage("twitch", user, null, input, event.redeemed_at, null, null, reward);
                const type = metadata.subscription_type ?? payload.subscription?.type;
                const broadcasterId = event.broadcaster_user_id;
                const automatic = type === "channel.channel_points_automatic_reward_redemption.add";
                const rewardId = automatic && typeof event.reward?.type === "string"
                  ? broadcasterId + ":" + event.reward.type.toUpperCase()
                  : type === "channel.channel_points_custom_reward_redemption.add" ? event.reward?.id : null;
                if (onRedemption && broadcasterId === account.user_id && typeof rewardId === "string" && rewardId) {
                  const cost = event.reward?.cost;
                  onRedemption({ type, channel: broadcasterId, rewardId, id: event.id || metadata.message_id,
                    user, reward, cost: Number.isSafeInteger(cost) && cost >= 0 ? cost : null, userInput: input });
                }
                break;
              }
              case "revocation":
                twitchRewardStatus.textContent = "A Twitch revogou uma assinatura de eventos.";
                break;
            }
          } catch {
            if (!signal.aborted) {
              twitchRewardStatus.textContent = "Erro na conexão de eventos da Twitch.";
            }
          }
        });
      }

      openSocket(endpoint);
    } catch (error) {
      if (!signal.aborted) twitchRewardStatus.textContent = error.message;
    }
  }

  function connectTwitch(channel) {
    const platform = "twitch";
    const source = sources[platform];
    const attempt = ++source.attempt;
    source.channel = channel;
    source.status = "connecting";
    setSourceStatus(platform, "conectando: " + channel + "...", "connecting");
    refreshControls();
    startConnectionTimeout(platform, attempt);

    try {
      source.socket = new WebSocket("wss://irc-ws.chat.twitch.tv:443");
    } catch (error) {
      failSource(platform, attempt, "erro ao iniciar conexão: " + error.message);
      return;
    }

    const currentSocket = source.socket;
    currentSocket.addEventListener("open", () => {
      if (source.socket !== currentSocket || source.attempt !== attempt) return;
      const guest = "justinfan" + String(Math.floor(Math.random() * 1000000)).padStart(6, "0");
      currentSocket.send("CAP REQ :twitch.tv/tags twitch.tv/commands\r\n");
      currentSocket.send("PASS SCHMOOPIIE\r\n");
      currentSocket.send("NICK " + guest + "\r\n");
      currentSocket.send("USER " + guest + " 8 * :" + guest + "\r\n");
      currentSocket.send("JOIN #" + channel + "\r\n");
    });

    currentSocket.addEventListener("message", (event) => {
      if (source.socket !== currentSocket || source.attempt !== attempt) return;
      for (const line of String(event.data).split("\r\n")) {
        if (!line) continue;

        if (line.startsWith("PING ")) {
          currentSocket.send(line.replace(/^PING/, "PONG") + "\r\n");
          continue;
        }

        if (source.status === "connecting" && line.includes(" 366 ")) {
          finishSource(platform, attempt);
          connectTwitchRewards(channel);
          continue;
        }

        const deletion = line.match(/^@([^ ]+) :[^ ]+ CLEARMSG /);
        if (deletion) {
          removeMessage(platform, parseTags(deletion[1])["target-msg-id"]);
          continue;
        }

        const match = line.match(/^@([^ ]+) :([^ ]+) PRIVMSG #[^ ]+ :(.*)$/);
        if (match) {
          addTwitchMessage(parseTags(match[1]), match[2], match[3]);
          continue;
        }

        const notice = line.match(/^@([^ ]+) :[^ ]+ USERNOTICE #[^ ]+(?: :(.*))?$/);
        if (notice) addTwitchNotice(parseTags(notice[1]), notice[2]);
      }
    });

    currentSocket.addEventListener("error", () => {
      if (source.socket === currentSocket && source.attempt === attempt) {
        failSource(platform, attempt, "erro de conexão; verifique a internet");
      }
    });

    currentSocket.addEventListener("close", () => {
      if (source.socket !== currentSocket || source.attempt !== attempt) return;
      source.socket = null;
      clearTimeoutFor(source);
      stopTwitchRewards();
      source.status = "idle";
      setSourceStatus(platform, "conexão encerrada", "idle");
      refreshControls();
    });
  }

  return { connectTwitch, stopTwitchRewards, setTwitchRewardSession };
}
