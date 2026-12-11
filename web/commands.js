function createCommandManager({ storage, desktop, now = () => performance.now() }) {
  const key = "chatLive.commands.v1";
  const roles = ["broadcaster", "moderator", "vip", "everyone"];
  const registered = new Map();
  const lastRun = new Map();
  const processed = new Set();
  const validName = /^[a-z0-9_-]{1,32}$/;
  const validUser = /^(twitch|kick):[0-9]+$/;

  function normalize(settings) {
    return {
      enabled: settings.enabled === true,
      aliases: [...new Set(settings.aliases)],
      cooldown: settings.cooldown,
      permissions: roles.filter(role => settings.permissions.includes(role)),
      users: [...new Set(settings.users)]
    };
  }

  function configure(name, changes) {
    const command = registered.get(name);
    if (!command) throw new Error("Comando desconhecido.");
    const settings = normalize({ ...command, ...changes });
    if (!Number.isSafeInteger(settings.cooldown) || settings.cooldown < 0 ||
        settings.cooldown > Math.floor(Number.MAX_SAFE_INTEGER / 1000)) {
      throw new Error("Informe um cooldown válido em segundos inteiros.");
    }
    if (!settings.users.every(user => validUser.test(user))) {
      throw new Error("Use IDs no formato twitch:123 ou kick:456.");
    }
    if (settings.aliases.some(alias => !validName.test(alias) || alias === name)) {
      throw new Error("Use aliases diferentes do comando, de 1 a 32 letras, números, hífens ou sublinhados.");
    }
    for (const other of registered.values()) {
      if (other.name !== name && settings.aliases.some(alias => alias === other.name || other.aliases.includes(alias))) {
        throw new Error("Esse alias já pertence a outro comando.");
      }
    }
    Object.assign(command, settings);
  }

  function register({ name, description, syntax, handler, environment = "all", capability,
    enabled = true, aliases = [], cooldown = 0, permissions = ["broadcaster", "moderator"], users = [] }) {
    if (!validName.test(name) || typeof handler !== "function" ||
        [...registered.values()].some(command => command.name === name || command.aliases.includes(name))) {
      throw new Error("Nome de comando inválido ou já registrado.");
    }
    registered.set(name, { name, description, syntax, handler, environment, capability, aliases: [] });
    try {
      configure(name, { enabled, aliases, cooldown, permissions, users });
    } catch (error) {
      registered.delete(name);
      throw error;
    }
  }

  function list() {
    return Array.from(registered.values(), ({ name, description, syntax, enabled, aliases, cooldown, permissions, users }) =>
      ({ name, description, syntax, enabled, aliases: [...aliases], cooldown, permissions: [...permissions], users: [...users] }));
  }

  function readSettings() {
    try {
      const settings = JSON.parse(storage().getItem(key));
      return settings && typeof settings === "object" && !Array.isArray(settings) ? settings : {};
    } catch {
      return {};
    }
  }

  return {
    register,
    list,
    remove(name) {
      lastRun.delete(name);
      return registered.delete(name);
    },
    restore() {
      const saved = readSettings();
      // Apply saved aliases together so an alias can move between commands across reloads.
      const restoredAliases = list().map(command => {
        const aliases = saved[command.name]?.aliases;
        return [command.name, Array.isArray(aliases) ? aliases.filter(alias => typeof alias === "string") : command.aliases];
      });
      for (const [name] of restoredAliases) registered.get(name).aliases = [];
      for (const [name, aliases] of restoredAliases) {
        try { configure(name, { aliases }); } catch { /* Ignore invalid or conflicting aliases. */ }
        const entry = saved[name];
        if (!entry || typeof entry !== "object") continue;
        if (typeof entry.enabled === "boolean") configure(name, { enabled: entry.enabled });
        if (Number.isSafeInteger(entry.cooldown) && entry.cooldown >= 0 &&
            entry.cooldown <= Math.floor(Number.MAX_SAFE_INTEGER / 1000)) configure(name, { cooldown: entry.cooldown });
        if (Array.isArray(entry.permissions)) {
          const permissions = entry.permissions.filter(role => roles.includes(role));
          if (permissions.length === entry.permissions.length) configure(name, { permissions });
        }
        if (Array.isArray(entry.users)) {
          configure(name, { users: entry.users.filter(user => typeof user === "string" && validUser.test(user)) });
        }
      }
    },
    save(name, changes) {
      configure(name, changes);
      const { enabled, aliases, cooldown, permissions, users } = registered.get(name);
      try {
        storage().setItem(key, JSON.stringify({ ...readSettings(), [name]: { enabled, aliases, cooldown, permissions, users } }));
        return true;
      } catch {
        return false;
      }
    },
    dispatch(message) {
      const match = /^!([a-z0-9_-]+)\s+([\s\S]+)$/i.exec(message.text.trim());
      if (!match || !message.eventId) return null;
      const alias = match[1].toLowerCase();
      const command = registered.get(alias) ?? [...registered.values()].find(item => item.aliases.includes(alias));
      if (!command?.enabled || (command.environment === "desktop" && !desktop(command.capability))) return null;
      if (!command.permissions.includes("everyone") && !command.permissions.some(role => message.roles.includes(role)) &&
          (message.userId == null || !command.users.includes(message.platform + ":" + message.userId))) return null;

      const eventKey = JSON.stringify([message.platform, message.channel, message.eventId]);
      if (processed.has(eventKey)) return null;
      processed.add(eventKey);
      if (processed.size > 4096) processed.delete(processed.values().next().value);

      const time = now();
      if (time - (lastRun.get(command.name) ?? -Infinity) < command.cooldown * 1000) return null;
      lastRun.set(command.name, time);
      try {
        const argumentText = match[2].trim();
        Promise.resolve(command.handler({ ...message, eventKey, command: command.name, alias,
          argumentText, args: argumentText.split(/\s+/) }))
          .catch(error => console.error("Erro ao executar comando:", command.name, error));
        return command.name;
      } catch (error) {
        console.error("Erro ao executar comando:", command.name, error);
        return null;
      }
    }
  };
}

const commandManager = createCommandManager({
  storage: () => localStorage,
  desktop: capability => window.StreamBridge?.status === "connected" &&
    (!capability || window.StreamBridge.hasCapability(capability))
});
