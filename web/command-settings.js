function mountCommandSettings(controls, permissions, { advanced = false } = {}) {
  const roleLabels = {
    broadcaster: "Streamer",
    moderator: "Moderadores",
    vip: "VIPs",
    everyone: "Todos os usuários"
  };
  const splitList = value => value.toLowerCase().split(/[\s,;]+/).filter(Boolean);

  function createCard(command, fields) {
    const panel = document.createElement("article");
    panel.className = "panel command-setting";
    panel.innerHTML = `<h3><code></code></h3>${fields}<p class="hint" role="status"></p>`;
    panel.querySelector("h3 code").textContent = "!" + command.name;
    return panel;
  }

  function save(panel, command, settings) {
    const status = panel.querySelector('[role="status"]');
    try {
      status.textContent = commandManager.save(command.name, settings) ? "" :
        "Configuração aplicada nesta sessão. O navegador não conseguiu salvá-la.";
      return true;
    } catch (error) {
      status.textContent = error.message;
      return false;
    }
  }

  for (const command of commandManager.list()) {
    const panel = createCard(command, `
      <p class="hint" data-description></p>
      <p><code data-syntax></code></p>
      <label class="check-field"><input type="checkbox" name="enabled"> Ativo</label>
      ${advanced ? `<label class="module-field">Aliases
        <input type="text" name="aliases" placeholder="ex.: fixed" autocomplete="off" spellcheck="false">
      </label>
      <label class="module-field">Cooldown (segundos)
        <input type="number" name="cooldown" min="0" step="1">
      </label>` : ""}
    `);
    const enabled = panel.querySelector('[name="enabled"]');
    panel.querySelector("[data-description]").textContent = command.description;
    panel.querySelector("[data-syntax]").textContent = command.syntax;
    enabled.checked = command.enabled;
    enabled.addEventListener("change", () => save(panel, command, { enabled: enabled.checked }));
    if (advanced) {
      const aliases = panel.querySelector('[name="aliases"]');
      const cooldown = panel.querySelector('[name="cooldown"]');
      aliases.value = command.aliases.join(", ");
      cooldown.value = String(command.cooldown);
      aliases.addEventListener("change", () => {
        const values = splitList(aliases.value).map(alias => alias.replace(/^!/, ""));
        if (save(panel, command, { aliases: values })) aliases.value = [...new Set(values)].join(", ");
      });
      cooldown.addEventListener("change", () => save(panel, command, { cooldown: cooldown.valueAsNumber }));
    }
    controls.append(panel);

    const access = createCard(command, `
      <div class="role-list" role="group" aria-label="Funções autorizadas"></div>
      <label class="module-field">Usuários autorizados por ID
        <input type="text" name="users" placeholder="twitch:123, kick:456" autocomplete="off" spellcheck="false">
      </label>
      <p class="hint">Separe os IDs por vírgula. No chat, o ID aparece na dica do nome do usuário.</p>
    `);
    const group = access.querySelector(".role-list");
    for (const [role, label] of Object.entries(roleLabels)) {
      const field = document.createElement("label");
      const checkbox = document.createElement("input");
      field.className = "check-field";
      checkbox.type = "checkbox";
      checkbox.value = role;
      checkbox.checked = command.permissions.includes(role);
      field.append(checkbox, " " + label);
      group.append(field);
    }
    group.addEventListener("change", () => save(access, command, {
      permissions: Array.from(group.querySelectorAll("input:checked"), input => input.value)
    }));
    const users = access.querySelector('[name="users"]');
    users.value = command.users.join(", ");
    users.addEventListener("change", () => {
      const values = splitList(users.value);
      if (save(access, command, { users: values })) users.value = [...new Set(values)].join(", ");
    });
    permissions.append(access);
  }
}
