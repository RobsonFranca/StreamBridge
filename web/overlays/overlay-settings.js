(() => {
  const bridge = window.StreamBridge;
  const get = id => document.getElementById(id);
  const page = get("overlays-page");
  const grid = get("overlay-projects");
  const tabs = [...page.querySelectorAll("[data-overlay-category]")];
  const config = get("overlay-category-config");
  const heading = get("overlay-category-title");
  const status = get("overlay-server-status");
  const feedback = get("overlay-action-status");
  const form = get("overlay-config-form");
  const fields = form.querySelector("fieldset");
  const defaultId = "00000000-0000-0000-0000-000000000000";
  let category, state, preferences, editor, editScript;
  let saving = false, loading = false, categoryVersion = 0;
  let cards = [];
  const previewSizes = new ResizeObserver(entries => {
    for (const entry of entries) {
      const scale = entry.contentRect.width / 640;
      entry.target.style.setProperty("--preview-scale", String(scale));
    }
  });
  const call = (method, input, options, type = category) => bridge.invoke("overlay." + type + "." + method, input, options);

  function showState(next) {
    state = next;
    status.textContent = state.running ? "Servidor ativo · porta " + state.port :
      state.error ?? "Servidor parado · porta " + state.port;
    get("overlay-client-count").textContent = state.clients;
    updateActions();
  }

  function updateActions() {
    const ready = Boolean(category) && !loading;
    for (const name of ["create", "import"]) get("overlay-" + name).disabled = !ready;
    for (const card of cards) {
      const base = state?.running ? "http://127.0.0.1:" + state.port + "/overlays/" + card.type : "";
      const id = card.id.replaceAll("-", "");
      card.url.value = !base ? "" : card.system ? base : base + "/" + id;
      card.copy.disabled = !ready || !base;
      card.open.disabled = !ready || !base;
      card.edit.disabled = !ready || card.system;
      if (card.test) card.test.disabled = !ready || !base;
      const preview = base ? base + "/gallery/" + id : "";
      if (card.preview !== preview) {
        card.preview = preview;
        card.frame.hidden = !preview;
        card.placeholder.hidden = Boolean(preview);
        if (preview) card.frame.src = preview;
        else card.frame.removeAttribute("src");
      }
    }
  }

  async function refresh() {
    if (page.hidden || saving || !state) return;
    try {
      const next = await bridge.invoke("overlay.server.state");
      if (!saving) showState(next);
    } catch { status.textContent = "Servidor indisponível"; }
  }

  function askName(title, value = "", optional = false) {
    return appDialogs.prompt(optional ? "Nome (opcional)" : "Nome", { title, value, required: !optional, maxLength: 80 });
  }

  function listen(button, callback, report = feedback) {
    button.addEventListener("click", async () => {
      try { report.textContent = ""; await callback(); }
      catch (error) { report.textContent = error.message; }
    });
  }

  function action(label, callback, report) {
    const button = document.createElement("button");
    button.type = "button";
    button.className = "secondary";
    button.textContent = label;
    listen(button, callback, report);
    return button;
  }

  function createCard(project, type) {
    const { id, name } = project;
    const system = id === defaultId;
    const root = document.createElement("article");
    root.className = "panel overlay-project-card";
    root.dataset.project = id;
    const report = document.createElement("p");
    report.className = "hint overlay-card-feedback";
    report.setAttribute("role", "status");
    const surface = document.createElement("div");
    surface.className = "overlay-project-preview";
    const frame = document.createElement("iframe");
    frame.title = "Prévia de " + name;
    frame.loading = "lazy";
    frame.tabIndex = -1;
    frame.referrerPolicy = "no-referrer";
    frame.setAttribute("sandbox", "allow-scripts allow-same-origin");
    frame.hidden = true;
    const placeholder = document.createElement("span");
    placeholder.className = "hint";
    placeholder.textContent = "Prévia indisponível";
    surface.append(frame, placeholder);

    const header = document.createElement("div");
    header.className = "overlay-card-heading";
    const title = document.createElement("h3");
    title.textContent = name;
    const menu = document.createElement("details");
    menu.className = "overlay-card-menu";
    const menuToggle = document.createElement("summary");
    menuToggle.textContent = "⋯";
    menuToggle.setAttribute("aria-label", "Mais opções de " + name);
    const options = document.createElement("div");
    options.className = "overlay-card-menu-options";
    function menuAction(label, handler) {
      return action(label, async () => { menu.open = false; menuToggle.focus(); await handler(); }, report);
    }
    options.append(menuAction("Duplicar", async () => {
      const value = await askName("Duplicar overlay", name + " — cópia");
      if (value) {
        const created = await call("duplicate", { id, name: value }, undefined, type);
        if (type === category) await refreshList(created.id);
      }
    }));
    if (!system) options.append(
      menuAction("Renomear", async () => {
        const value = await askName("Renomear overlay", name);
        if (value) {
          await call("rename", { id, name: value }, undefined, type);
          if (type === category) await refreshList(id);
        }
      }),
      menuAction("Exportar ZIP", async () => {
        if (await call("export", { id }, { timeoutMs: 900000 }, type)) report.textContent = "Template exportado.";
      }),
      menuAction("Excluir", async () => {
        if (!await appDialogs.confirm("A URL desta fonte deixará de funcionar no OBS.", { title: "Excluir " + name + "?", accept: "Excluir overlay" })) return;
        await call("delete", { id }, undefined, type);
        if (type === category) await refreshList(defaultId);
      })
    );
    menu.append(menuToggle, options);
    header.append(title, menu);
    const url = document.createElement("input");
    url.type = "url";
    url.readOnly = true;
    url.setAttribute("aria-label", "URL da fonte de navegador de " + name);
    const links = document.createElement("div");
    links.className = "action-row overlay-card-actions";
    const copy = action("Copiar URL", async () => {
      try { await navigator.clipboard.writeText(url.value); report.textContent = "URL copiada."; }
      catch { url.focus(); url.select(); report.textContent = "A URL está selecionada para copiar."; }
    }, report);
    const edit = action("Editar", () => openEditor(id, type, () => {
      if (card.preview) frame.src = card.preview + "?v=" + Date.now();
    }), report);
    if (system) edit.title = "Duplique o padrão para editar.";
    const open = action("Abrir no navegador", () => call("open", { id }, undefined, type), report);
    links.append(copy, edit, open);
    const test = system ? action(type === "music" ? "Testar player" : "Testar padrão", async () => {
      if (type === "music") await openEditor(id, type);
      else {
        await call("test", undefined, undefined, type);
        report.textContent = "Mensagens de teste enviadas.";
      }
    }, report) : null;
    if (test) links.append(test);
    root.append(surface, header, url, links, report);
    previewSizes.observe(surface);
    const card = { id, type, system, root, frame, placeholder, url, copy, edit, open, test };
    return card;
  }

  function clearCards() {
    previewSizes.disconnect();
    cards = [];
    grid.replaceChildren();
  }

  async function refreshList(focusId) {
    const type = category;
    const version = categoryVersion;
    const items = await call("list");
    if (version !== categoryVersion) return;
    clearCards();
    cards = [{ name: "Padrão do sistema", id: defaultId }, ...items].map(item => createCard(item, type));
    grid.append(...cards.map(card => card.root));
    updateActions();
    if (focusId) cards.find(card => card.id === focusId)?.root.querySelector("summary").focus();
  }

  listen(get("overlay-create"), async () => {
    const type = category;
    const name = await askName("Novo overlay");
    if (name) {
      const item = await call("create", { name }, undefined, type);
      if (type === category) await refreshList(item.id);
    }
  });
  listen(get("overlay-import"), async () => {
    const type = category;
    const name = await askName("Importar template ZIP", "", true);
    if (name === null) return;
    const item = await call("import", { name }, { timeoutMs: 900000 }, type);
    if (item && type === category) {
      await refreshList(item.id);
      if (item.warnings?.length)
        feedback.textContent = item.warnings.map(warning => "Aviso: " + warning).join(" ");
    }
  });

  page.addEventListener("keydown", event => {
    if (event.key !== "Escape") return;
    const menu = event.target.closest(".overlay-card-menu[open]");
    if (!menu) return;
    event.preventDefault();
    menu.open = false;
    menu.querySelector("summary").focus();
  });
  document.addEventListener("click", event => {
    for (const menu of grid.querySelectorAll(".overlay-card-menu[open]"))
      if (!menu.contains(event.target)) menu.open = false;
  });

  async function openEditor(id, type, saved) {
    if (editor) return;
    editScript ??= new Promise((resolve, reject) => {
      const script = document.createElement("script");
      script.src = "overlays/overlay-editor.js";
      script.onload = resolve;
      script.onerror = () => { editScript = null; reject(new Error("Não foi possível carregar o editor.")); };
      document.head.append(script);
    });
    editor = true;
    try {
      await editScript;
      const opened = await call("editor.open", { id }, undefined, type);
      mountOverlayEditor(get("overlay-editor"), opened, { saved, closed() { editor = null; } });
    } catch (error) {
      editor = null;
      throw error;
    }
  }

  async function loadSettings() {
    const type = category;
    const version = categoryVersion;
    const loaded = await call("getSettings");
    if (version !== categoryVersion) return;
    const container = get("overlay-global-fields");
    container.replaceChildren();
    form.elements.port.closest("label").hidden = type === "music";
    if (type === "music") preferences = createMusicOverlayPreferences(container, loaded);
    else {
      preferences = createOverlayPreferences(container, loaded);
      form.elements.port.value = loaded.port;
    }
  }

  async function selectCategory(type) {
    if (type === category) return;
    category = type;
    const version = ++categoryVersion;
    for (const tab of tabs) {
      const selected = tab.dataset.overlayCategory === type;
      tab.setAttribute("aria-selected", String(selected));
      tab.tabIndex = selected ? 0 : -1;
      if (selected && type !== "rewards") config.setAttribute("aria-labelledby", tab.id);
    }
    const rewardPanel = get("overlay-reward-config");
    rewardPanel.hidden = type !== "rewards";
    config.hidden = !rewardPanel.hidden;
    if (type === "rewards") {
      window.rewardActions.mount(rewardPanel);
      return;
    }
    heading.textContent = type === "chat" ? "Chat" : "Player";
    feedback.textContent = "";
    get("overlay-global-status").textContent = "";
    fields.disabled = true;
    clearCards();
    loading = true;
    updateActions();
    try {
      await Promise.all([refreshList(), loadSettings()]);
      if (version !== categoryVersion) return;
      fields.disabled = false;
      loading = false;
    } catch (error) { if (version === categoryVersion) feedback.textContent = error.message; }
    finally { updateActions(); }
  }

  for (const tab of tabs) {
    tab.onclick = () => void selectCategory(tab.dataset.overlayCategory);
    tab.onkeydown = event => {
      const enabled = tabs.filter(button => !button.disabled);
      const index = enabled.indexOf(tab);
      const target = {
        ArrowLeft: enabled[(index - 1 + enabled.length) % enabled.length],
        ArrowRight: enabled[(index + 1) % enabled.length], Home: enabled.at(0), End: enabled.at(-1)
      }[event.key];
      if (!target) return;
      event.preventDefault();
      target.focus();
      target.click();
    };
  }

  form.addEventListener("submit", async event => {
    event.preventDefault();
    const type = category;
    const version = categoryVersion;
    const report = get("overlay-global-status");
    const changes = type === "music" ? preferences.read() :
      { port: form.elements.port.valueAsNumber, ...preferences.read() };
    saving = true;
    fields.disabled = true;
    try {
      const saved = await call("setSettings", changes, { timeoutMs: 10000 }, type);
      if (type === "chat") showState(saved);
      if (version !== categoryVersion) return;
      report.textContent = "Configurações globais salvas.";
      for (const card of cards) if (card.preview) card.frame.src = card.preview + "?v=" + Date.now();
      get("overlay-editor").dispatchEvent(new Event("overlay-global-update"));
    } catch (error) { if (version === categoryVersion) report.textContent = error.message; }
    finally { saving = false; if (version === categoryVersion) fields.disabled = false; }
  });

  async function initialize() {
    try {
      await bridge.ready();
      if (!bridge.hasCapability("overlay.chat.list")) {
        status.textContent = "Gerenciador indisponível nesta versão do aplicativo.";
        return;
      }
      state = await bridge.invoke("overlay.server.state");
      for (const tab of tabs)
        tab.disabled = tab.dataset.overlayCategory === "music" && !bridge.hasCapability("overlay.music.list") ||
          tab.dataset.overlayCategory === "rewards" && !bridge.hasCapability("rewards.actions");
      await selectCategory("chat");
      showState(state);
      new MutationObserver(refresh).observe(page, { attributes: true, attributeFilter: ["hidden"] });
      setInterval(refresh, 2500);
    } catch { status.textContent = "Comunicação com o desktop indisponível."; }
  }
  void initialize();
})();

function createMusicOverlayPreferences(container, saved = {}, inherited = null) {
  const fields = {
    artwork: "Mostrar capa", artist: "Mostrar artista", album: "Mostrar álbum", progress: "Mostrar progresso",
    duration: "Mostrar duração", requester: "Mostrar solicitante", platform: "Mostrar plataforma",
    queue: "Mostrar quantidade na fila", next: "Mostrar próxima música", playback: "Mostrar estado da reprodução",
    transparent: "Fundo transparente", hideEmpty: "Ocultar sem música", hidePaused: "Ocultar quando pausado",
    onlyRequests: "Somente músicas solicitadas", pauseSeconds: "Segundos antes de ocultar a pausa",
    displaySeconds: "Segundos visível por música (0 = sempre)", entrance: "Animação de entrada"
  };
  const inputs = new Map();
  for (const [key, title] of Object.entries(fields)) {
    const field = document.createElement("div"); field.className = "overlay-preference music-overlay-preference";
    const label = document.createElement("label"); label.textContent = title;
    const override = document.createElement("input"); override.type = "checkbox";
    override.title = "Personalizar esta opção";
    override.setAttribute("aria-label", "Personalizar " + title.toLowerCase());
    const select = key === "entrance";
    const input = document.createElement(select ? "select" : "input");
    const number = key === "pauseSeconds" || key === "displaySeconds";
    if (select) for (const [value, name] of [
      ["none", "Sem animação"], ["fade", "Fade"], ["up", "De baixo para cima"], ["down", "De cima para baixo"],
      ["left", "Da direita para a esquerda"], ["right", "Da esquerda para a direita"]
    ]) input.add(new Option(name, value));
    else input.type = number ? "number" : "checkbox";
    if (number) { input.min = 0; input.max = 3600; input.required = true; }
    const value = saved[key] ?? inherited?.[key];
    if (select) input.value = value ?? "fade";
    else if (number) input.value = value ?? 0;
    else {
      input.checked = Boolean(value);
      label.className = "check-field";
    }
    if (inherited) {
      override.checked = saved[key] != null;
      input.disabled = !override.checked;
      override.onchange = () => { input.disabled = !override.checked; };
      field.append(override);
    }
    if (input.type === "checkbox") label.prepend(input); else label.append(input);
    field.append(label); container.append(field); inputs.set(key, [input, override]);
  }
  return {
    read: () => Object.fromEntries([...inputs].map(([key, [input, override]]) => [key,
      inherited && !override.checked ? null : input.type === "number" ? input.valueAsNumber :
        input.type === "checkbox" ? input.checked : input.value])),
    inheritAll() {
      for (const [key, [input, override]] of inputs) {
        override.checked = false; input.disabled = true;
        if (input.type === "checkbox") input.checked = inherited[key]; else input.value = inherited[key];
      }
    }
  };
}

function createOverlayPreferences(container, saved, inherited = null) {
  const roles = [
    ["broadcaster", "Streamer"], ["moderator", "Moderadores"], ["vip", "VIPs"],
    ["subscriber", "Inscritos"], ["founder", "Fundadores"], ["og", "OG"], ["other", "Demais usuários"]
  ];
  const definitions = {
    platforms: ["Plataformas", '<select><option value="both">Twitch e Kick</option><option value="twitch">Twitch</option><option value="kick">Kick</option></select>', "both"],
    duration: ["Permanência em segundos (0 = sem expiração)", '<input type="number" min="0" max="600" required>', 25],
    maxMessages: ["Máximo de mensagens", '<input type="number" min="1" max="100" required>', 12],
    showPlatform: ["Mostrar identificação da plataforma", '<input type="checkbox">', true],
    showBadges: ["Mostrar badges", '<input type="checkbox">', true],
    transparent: ["Fundo transparente", '<input type="checkbox">', true],
    hideCommands: ["Ocultar comandos do StreamBridge", '<input type="checkbox">', false],
    hideBots: ["Ocultar bots identificados", '<input type="checkbox">', false],
    ignoredUsers: ["Usuários ignorados (twitch:ID, kick:nome)", '<input type="text" placeholder="twitch:123, kick:usuario">', []],
    roles: ["Tipos de usuários", roles.map(([value, label]) =>
      '<label class="check-field"><input type="checkbox" value="' + value + '"> ' + label + '</label>').join(""), roles.map(([role]) => role)]
  };
  const inherit = inherited !== null;
  const rows = [];
  for (const [key, [label, markup, fallback]] of Object.entries(definitions)) {
    const field = document.createElement("fieldset");
    field.className = "module-fields overlay-preference";
    const legend = document.createElement("legend");
    legend.textContent = label;
    field.append(legend);
    const wrap = document.createElement("div");
    wrap.className = "module-field";
    wrap.innerHTML = markup;
    const inputs = [...wrap.querySelectorAll("input,select")];
    if (key !== "roles") inputs[0].setAttribute("aria-label", label);
    const chosen = saved[key] ?? inherited?.[key] ?? fallback;
    if (key === "roles") for (const input of inputs) input.checked = chosen.includes(input.value);
    else if (typeof fallback === "boolean") inputs[0].checked = chosen;
    else inputs[0].value = key === "ignoredUsers" ? chosen.join(", ") : chosen;
    let override;
    const sync = () => { for (const input of inputs) input.disabled = inherit && !override.checked; };
    if (inherit) {
      const option = document.createElement("label");
      option.className = "check-field";
      override = document.createElement("input");
      override.type = "checkbox";
      override.checked = saved[key] != null;
      option.append(override, " Sobrescrever padrão global");
      field.append(option);
      override.addEventListener("change", sync);
    }
    field.append(wrap);
    container.append(field);
    rows.push({ key, inputs, override, sync });
    sync();
  }
  return {
    read() {
      return Object.fromEntries(rows.flatMap(({ key, inputs, override }) => {
        if (override && !override.checked) return [];
        const input = inputs[0];
        const value = key === "roles" ? inputs.filter(item => item.checked).map(item => item.value) :
          key === "ignoredUsers" ? input.value.split(/[\s,;]+/).filter(Boolean) :
          input.type === "checkbox" ? input.checked : input.type === "number" ? input.valueAsNumber : input.value;
        if (input.type === "number" && !Number.isFinite(value)) throw new Error("Preencha os valores numéricos.");
        return [[key, value]];
      }));
    },
    inheritAll() {
      for (const row of rows) if (row.override) { row.override.checked = false; row.sync(); }
    }
  };
}
