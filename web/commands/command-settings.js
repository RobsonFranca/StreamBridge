function mountCommandSettings(controls, { advanced = false } = {}) {
  const categories = { chat: "Chat", player: "Player", requests: "Pedidos musicais" };
  const grids = new Map();
  const roleLabels = {
    broadcaster: "Streamer",
    moderator: "Moderadores",
    vip: "VIPs",
    everyone: "Todos os usuários"
  };
  const splitList = value => value.toLowerCase().split(/[\s,;]+/).filter(Boolean);

  function commandGrid(category) {
    if (grids.has(category)) return grids.get(category);
    const section = document.createElement("section");
    section.className = "command-category";
    const heading = document.createElement("h2");
    heading.textContent = categories[category] ?? category;
    const grid = document.createElement("div");
    grid.className = "module-grid";
    section.append(heading, grid);
    controls.append(section);
    grids.set(category, grid);
    return grid;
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
    const panel = document.createElement("article");
    panel.className = "panel command-setting";
    panel.innerHTML = `
      <div class="panel-heading">
        <h3><code data-syntax></code></h3>
        <label class="check-field"><input type="checkbox" name="enabled"> Ativo</label>
      </div>
      <p class="hint" data-description></p>
      <details>
        <summary>${advanced ? "Configurações e permissões" : "Permissões"}</summary>
        <div class="command-options">
          ${advanced ? `<label class="module-field">Aliases
            <input type="text" name="aliases" autocomplete="off" spellcheck="false">
          </label>
          <label class="module-field">Cooldown (segundos)
            <input type="number" name="cooldown" min="0" step="1">
          </label>` : ""}
          <fieldset class="role-list"><legend>Funções autorizadas</legend></fieldset>
          <label class="module-field">Usuários autorizados por ID
            <input type="text" name="users" placeholder="twitch:123, kick:456" autocomplete="off" spellcheck="false">
          </label>
          <p class="hint">Separe os IDs por vírgula.</p>
        </div>
      </details>
      <p class="hint" role="status"></p>
    `;
    const enabled = panel.querySelector('[name="enabled"]');
    enabled.setAttribute("aria-label", "Ativar !" + command.name);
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
    const group = panel.querySelector(".role-list");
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
    group.addEventListener("change", () => save(panel, command, {
      permissions: Array.from(group.querySelectorAll("input:checked"), input => input.value)
    }));
    const users = panel.querySelector('[name="users"]');
    users.value = command.users.join(", ");
    users.addEventListener("change", () => {
      const values = splitList(users.value);
      if (save(panel, command, { users: values })) users.value = [...new Set(values)].join(", ");
    });
    commandGrid(command.category).append(panel);
  }
}
