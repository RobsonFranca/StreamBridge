// Kick currently exposes this public Pusher app key; file:// cannot read its config endpoint due to CORS.
const kickPusherKey = "34bf7a0ff419a2a775b9";
const kickPusherCluster = "us2";

function kickMessageParts(text) {
  const parts = [];
  const pattern = /\[emote:(\d+):([^\]]+)\]/g;
  let cursor = 0;
  let match;
  while ((match = pattern.exec(text)) !== null) {
    if (match.index > cursor) {
      parts.push({ type: "text", value: text.slice(cursor, match.index) });
    }
    parts.push({
      type: "emote",
      url: "https://files.kick.com/emotes/" + match[1] + "/fullsize",
      alt: match[2],
      fallback: match[0]
    });
    cursor = pattern.lastIndex;
  }
  if (cursor < text.length || parts.length === 0) {
    parts.push({ type: "text", value: text.slice(cursor) });
  }
  return parts;
}

function createKickChat({
  sources,
  setSourceStatus,
  refreshControls,
  startConnectionTimeout,
  failSource,
  finishSource,
  addMessage,
  removeMessage,
  addChatEvent,
  onRedemption,
  onRedemptionFrame,
  isHighlightedUser,
  maxMessages
}) {
  function handleKickEvent(packet, seenRewards, subscriberBadges, channel) {
    const publication = packet?.push?.pub;
    const payload = publication?.data ?? packet;
    const eventName = payload?.event ?? publication?.tags?.event;
    const event = typeof eventName === "string" ? eventName.split("\\").pop() : "";
    if (!["ChatMessageEvent", "ChatMessageSentEvent", "MessageDeletedEvent",
      "ChatMessageDeletedEvent", "RewardRedeemedEvent", "StreamHostEvent", "StreamHostedEvent",
      "SubscriptionEvent", "ChannelSubscriptionEvent"].includes(event)) return;

    let data;
    try {
      data = typeof payload.data === "string" ? JSON.parse(payload.data) : payload.data;
    } catch {
      return;
    }
    if (!data) return;

    if (event === "MessageDeletedEvent" || event === "ChatMessageDeletedEvent") {
      removeMessage("kick", data.message?.id ?? data.message_id ?? data.id);
    } else if (event === "StreamHostEvent" || event === "StreamHostedEvent") {
      const viewers = chatEventCount(data.number_viewers);
      const label = viewers ? "Host · " + formatChatEventCount(viewers, "espectador", "espectadores") : "Host";
      addChatEvent("kick", { name: data.host_username, label, text: data.optional_message, timestamp: data.created_at });
    } else if (event === "SubscriptionEvent" || event === "ChannelSubscriptionEvent") {
      const months = chatEventCount(data.months);
      let label = months > 1 ? "Renovação de inscrição" : "Inscrição";
      if (months) label += " · " + formatChatEventCount(months, "mês", "meses");
      addChatEvent("kick", { name: data.username, label, timestamp: data.created_at });
    } else if (event === "RewardRedeemedEvent") {
      const redemption = data.redemption || data;
      const id = redemption.redemption_id ?? data.redemption_id ?? redemption.id;
      if (id != null) {
        if (seenRewards.has(String(id))) return;
        seenRewards.add(String(id));
        if (seenRewards.size > maxMessages) seenRewards.delete(seenRewards.values().next().value);
      }
      const user = redemption.user || redemption.redeemer || redemption.sender || {};
      const text = redemption.user_input ?? redemption.input ?? data.user_input;
      const name = user.username || user.display_name || user.slug || redemption.username || "Usuário";
      const rewardId = redemption.reward?.id ?? redemption.reward_id ?? data.reward?.id ?? data.reward_id;
      const rewardTitle = redemption.reward?.title || redemption.reward_title || data.reward?.title || data.reward_title;
      addMessage("kick", name, null, typeof text === "string" ? text : "",
        redemption.redeemed_at || redemption.created_at, null, null, rewardTitle || "Pontos do canal");
      const hasRewardId = (typeof rewardId === "string" && rewardId.trim()) || Number.isSafeInteger(rewardId);
      if (channel && onRedemption && (hasRewardId || (typeof rewardTitle === "string" && rewardTitle.trim()))) {
        const cost = redemption.reward?.cost ?? data.reward?.cost ?? redemption.cost ?? data.cost;
        onRedemption({
          channel, rewardId: hasRewardId ? String(rewardId) : null,
          id: typeof id === "string" || Number.isSafeInteger(id) ? String(id) : null,
          user: name, reward: rewardTitle || "",
          cost: Number.isSafeInteger(cost) && cost >= 0 ? cost : null,
          userInput: typeof text === "string" ? text : ""
        });
      }
    } else if (data.sender && typeof data.content === "string") {
      const identity = data.sender.identity;
      const legacyBadges = Array.isArray(identity?.badges) ? identity.badges : [];
      const currentBadges = Array.isArray(identity?.badges_v2) ? identity.badges_v2 : [];
      const badges = [...legacyBadges, ...currentBadges];
      const roles = badges.map(badge => badge?.badge_type ?? badge?.type);
      const badgeType = badge => badge?.badge_type ?? badge?.type;
      const badgeName = badge => badgeType(badge) === "global" && badge?.name ? badge.name : badgeType(badge);
      const legacyByType = new Map(legacyBadges.map(badge => [badgeType(badge), badge]));
      const currentNames = new Set(currentBadges.map(badgeName));
      const visibleBadges = [...currentBadges.filter(badge => badge?.selected !== false),
        ...legacyBadges.filter(badge => !currentNames.has(badgeName(badge)))];
      const moderator = roles.includes("moderator");
      const original = data.metadata?.original_message;
      const reply = original || data.type === "reply" || data.thread_parent_id ? {
        id: original?.id ?? data.thread_parent_id,
        name: data.metadata?.original_sender?.username,
        text: typeof original?.content === "string" ? original.content : ""
      } : null;
      addMessage("kick", data.sender.username || data.sender.slug || "Usuário",
        identity?.color, data.content, data.created_at, null, data.id, null, {
          reply,
          highlighted: moderator || [data.sender.username, data.sender.slug].some(isHighlightedUser),
          author: { userId: data.sender.id ?? data.sender.user_id, login: data.sender.slug || data.sender.username,
            roles, isBot: roles.includes("bot"), badges: visibleBadges.map(badge => {
              const type = badgeType(badge);
              const count = chatEventCount(badge?.count ?? badge?.metadata?.months ?? legacyByType.get(type)?.count);
              const tier = type === "subscriber" && count ? subscriberBadges.find(item => item.months <= count) : null;
              return { name: badgeName(badge), version: count || badge?.metadata?.level,
                url: badge?.image_url || badge?.image || tier?.url };
            }) }
        });
    }
  }

  async function connectKick(channel) {
    const platform = "kick";
    const source = sources[platform];
    const attempt = ++source.attempt;
    source.channel = channel;
    source.status = "connecting";
    setSourceStatus(platform, "conectando: " + channel + "...", "connecting");
    refreshControls();
    startConnectionTimeout(platform, attempt);

    const controller = new AbortController();
    source.requestController = controller;

    try {
      const channelResponse = await fetch(
        "https://kick.com/api/v2/channels/" + encodeURIComponent(channel),
        { signal: controller.signal }
      );
      if (!channelResponse.ok) {
        throw new Error("canal não encontrado (HTTP " + channelResponse.status + ")");
      }

      const channelInfo = await channelResponse.json();
      const chatroomId = channelInfo.chatroom && channelInfo.chatroom.id;
      if (!Number.isSafeInteger(chatroomId)) {
        throw new Error("a resposta da Kick não contém o chat deste canal");
      }
      if (source.attempt !== attempt) return;
      const subscriberBadges = (Array.isArray(channelInfo.subscriber_badges) ? channelInfo.subscriber_badges : [])
        .map(badge => ({ months: chatEventCount(badge?.months), url: badge?.badge_image?.src || badge?.image }))
        .filter(badge => badge.months && typeof badge.url === "string")
        .sort((left, right) => right.months - left.months);

      source.requestController = null;

      const url = "wss://ws-" + kickPusherCluster + ".pusher.com/app/"
        + kickPusherKey + "?protocol=7&client=js&version=8.4.0&flash=false";
      try {
        source.socket = new WebSocket(url);
      } catch (error) {
        throw new Error("não foi possível iniciar o WebSocket: " + error.message);
      }

      const currentSocket = source.socket;
      currentSocket.addEventListener("open", () => {
        if (source.socket === currentSocket && source.attempt === attempt) {
          setSourceStatus(platform, "aguardando chat: " + channel + "...", "connecting");
        }
      });

      const seenRewards = new Set();
      currentSocket.addEventListener("message", (frame) => {
        if (source.socket !== currentSocket || source.attempt !== attempt) return;
        let packet;
        try {
          packet = JSON.parse(frame.data);
        } catch (error) {
          console.warn("Mensagem inválida recebida do chat Kick.", error);
          return;
        }

        if (packet.event === "pusher:connection_established") {
          currentSocket.send(JSON.stringify({
            event: "pusher:subscribe",
            data: { auth: "", channel: "chatrooms." + chatroomId + ".v2" }
          }));
          currentSocket.send(JSON.stringify({
            event: "pusher:subscribe",
            data: { auth: "", channel: "chatroom_" + chatroomId }
          }));
          return;
        }

        if (packet.event === "pusher:ping") {
          currentSocket.send(JSON.stringify({ event: "pusher:pong", data: {} }));
          return;
        }

        if (packet.event === "pusher_internal:subscription_succeeded") {
          if (packet.channel === "chatrooms." + chatroomId + ".v2") {
            finishSource(platform, attempt);
          }
          return;
        }

        const room = packet.push?.channel ?? packet.channel;
        const ownRoom = !room || room === "chatrooms." + chatroomId + ".v2" || room === "chatroom_" + chatroomId;
        if (ownRoom) {
          if (onRedemptionFrame) {
            const publication = packet.push?.pub;
            const payload = publication?.data ?? packet;
            const eventName = payload?.event ?? publication?.tags?.event;
            if (typeof eventName === "string" && eventName.split("\\").pop() === "RewardRedeemedEvent") {
              try {
                onRedemptionFrame(frame.data, packet, payload.data, room, eventName);
              } catch {
                // Diagnostics must not interrupt redemption handling.
              }
            }
          }
          handleKickEvent(packet, seenRewards, subscriberBadges, channel);
        }
      });

      currentSocket.addEventListener("error", () => {
        if (source.socket === currentSocket && source.attempt === attempt) {
          failSource(platform, attempt, "erro de conexão com o chat");
        }
      });

      currentSocket.addEventListener("close", () => {
        if (source.socket !== currentSocket || source.attempt !== attempt) return;
        source.socket = null;
        clearTimeoutFor(source);
        source.status = "idle";
        setSourceStatus(platform, "conexão encerrada", "idle");
        refreshControls();
      });
    } catch (error) {
      if (source.attempt === attempt) {
        failSource(platform, attempt, error.message);
      }
    }
  }

  return { connectKick };
}
