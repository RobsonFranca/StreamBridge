(() => {
  const bridge = window.StreamBridge;
  const pending = [];
  const privateMessages = new Set();
  const imageHosts = {
    twitch: new Set(["static-cdn.jtvnw.net", "cdn.betterttv.net"]),
    kick: new Set(["files.kick.com", "cdn.kick.com", "images.kick.com", "static.kick.com", "ext.cdn.kick.com"])
  };
  let sending = false;
  let scheduled = false;

  function safeImage(source, platform) {
    try {
      const url = new URL(source);
      if (url.protocol === "https:" && !url.port && !url.username && !url.password &&
          imageHosts[platform]?.has(url.hostname) && url.href.length <= 512) return url.href;
    } catch { /* Use the text fallback for missing or invalid images. */ }
    return null;
  }

  async function flush() {
    sending = true;
    try {
      while (pending.length) {
        const messages = [pending.shift()];
        let size = JSON.stringify(messages[0]).length;
        while (messages.length < 8 && pending.length) {
          const nextSize = JSON.stringify(pending[0]).length;
          if (size + nextSize > 48000) break;
          size += nextSize;
          messages.push(pending.shift());
        }
        await bridge.invoke("overlay.chat.publish", { messages });
      }
    } catch (error) {
      pending.length = 0;
      console.warn("Falha ao enviar mensagens ao overlay.", error.code);
    } finally {
      sending = false;
    }
  }

  window.publishOverlayChat = (message) => {
    const messageKey = id => JSON.stringify([message.platform, message.channel, String(id)]);
    if (commandManager.isPrivateNote(message.text)) {
      if (message.id != null) {
        privateMessages.add(messageKey(message.id));
        if (privateMessages.size > 4096) privateMessages.delete(privateMessages.values().next().value);
      }
      return;
    }
    if (!bridge.hasCapability("overlay.chat.publish") || !message.text) return;
    const trim = (value, length) => value == null ? null : String(value).slice(0, length);
    const badges = new Map();
    for (const badge of message.badges ?? []) {
      const name = trim(badge.name, 64);
      if (!name) continue;
      const url = safeImage(badge.url, message.platform);
      if (!badges.has(name) || url) badges.set(name, { name, url, version: trim(badge.version, 32) });
    }
    const parts = message.parts.slice(0, 64).flatMap(part => {
      if (part.type === "text") return part.value ? [{ type: "text", value: part.value.slice(0, 2400) }] : [];
      const url = safeImage(part.url, message.platform);
      return url ? [{ type: "emote", url, alt: trim(part.alt, 100), fallback: trim(part.fallback, 160) }] :
        part.fallback ? [{ type: "text", value: trim(part.fallback, 160) }] : [];
    });
    const reply = message.reply;
    pending.push({ platform: message.platform, channel: trim(message.channel, 64), id: trim(message.id, 128),
      name: trim(message.name, 100), userId: trim(message.userId, 128), login: trim(message.login, 100),
      roles: [...new Set(message.roles ?? [])].filter(role =>
        ["broadcaster", "moderator", "vip", "subscriber", "founder", "og"].includes(role)),
      isBot: message.isBot === true, isCommand: commandManager.isCommand(message.text),
      color: /^#[0-9a-f]{6}$/i.test(message.color) ? message.color : null,
      text: trim(message.text, 2400), timestamp: message.timestamp, parts,
      badges: [...badges.values()].slice(0, 24),
      reply: reply && !commandManager.isPrivateNote(reply.text) &&
        (reply.id == null || !privateMessages.has(messageKey(reply.id))) ? {
        id: trim(reply.id, 128), name: trim(reply.name, 100), text: trim(reply.text, 600)
      } : null });
    if (pending.length > 128) pending.shift();
    if (!sending && !scheduled) {
      scheduled = true;
      setTimeout(() => {
        scheduled = false;
        void flush();
      }, 35);
    }
  };
})();
