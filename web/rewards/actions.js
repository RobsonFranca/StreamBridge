(() => {
  const bridge = window.StreamBridge;
  const invoke = (operation, input = {}) =>
    bridge.invoke("rewards.actions", { operation, ...input }, { timeoutMs: 900000 });
  const keyOf = key => JSON.stringify([key.platform, key.channelId, key.rewardId]);
  const platformName = { twitch: "Twitch", kick: "Kick" };
  const labels = { none: "Nenhuma", fade: "Fade", zoom: "Zoom", slide: "Deslizamento" };
  const number = (name, label, min, max) =>
    '<label class="module-field">' + label + '<input type="number" name="' + name + '" min="' + min + '" max="' + max + '" required></label>';
  const flag = (name, label) => '<label class="check-field"><input type="checkbox" name="' + name + '"> ' + label + '</label>';
  const select = (name, label, options = "") =>
    '<label class="module-field">' + label + '<select name="' + name + '">' + options + '</select></label>';

  function button(label, action, secondary = true) {
    const element = document.createElement("button");
    element.type = "button";
    if (secondary) element.className = "secondary";
    element.textContent = label;
    element.onclick = action;
    return element;
  }

  function iframe(label) {
    const frame = document.createElement("iframe");
    frame.title = label;
    frame.setAttribute("sandbox", "allow-scripts allow-same-origin");
    frame.setAttribute("allow", "autoplay");
    frame.referrerPolicy = "no-referrer";
    return frame;
  }

  async function withTransfer(operation, input) {
    try { return await invoke(operation, input); }
    catch (error) {
      if (error.code !== "REWARD_LINK_CONFLICT") throw error;
      if (await appDialogs.confirm(error.message, { accept: "Transferir vínculo" }))
        return invoke(operation, { ...input, transfer: true });
      return null;
    }
  }

  async function catalog() {
    const snapshots = await Promise.all(["twitch", "kick"].map(async platform => {
      const channel = document.querySelector("#" + platform + "-channel").value.trim().replace(/^#/, "").toLowerCase();
      if (!channel) return null;
      try { return (await bridge.invoke("rewards.list", { platform, channel, refresh: false })).snapshot; }
      catch { return null; }
    }));
    return snapshots.filter(Boolean);
  }

  function catalogKey(snapshot, reward) {
    return { platform: snapshot.platform, channelId: snapshot.channelId ?? snapshot.channel, rewardId: reward.id };
  }

  function rewardImage(item) {
    if (!item.image) return null;
    try {
      const url = new URL(item.image);
      if (url.protocol !== "https:" || url.username || url.password || url.port ||
          !["static-cdn.jtvnw.net", "files.kick.com", "cdn.kick.com", "images.kick.com", "ext.cdn.kick.com"].includes(url.hostname)) return null;
      const image = document.createElement("img");
      image.src = url.href;
      image.alt = "";
      image.loading = "lazy";
      image.referrerPolicy = "no-referrer";
      return image;
    } catch { return null; }
  }

  async function edit(id, onSaved) {
    const [data, snapshots] = await Promise.all([invoke("state"), catalog()]);
    const action = data.actions.find(item => item.id === id);
    if (!action) throw new Error("Ação indisponível.");
    const links = new Map(action.links.map(link => [keyOf(link.key), link]));
    const media = { visual: action.effect.visual, audio: action.effect.audio };
    const textDefaults = action.effect.text ?? { font: "system", size: 28, color: "#ffffff", position: "over" };
    const dialog = document.createElement("dialog");
    dialog.className = "overlay-dialog reward-action-dialog";
    const animationOptions = Object.entries(labels).map(([value, label]) => '<option value="' + value + '">' + label + '</option>').join("");
    dialog.innerHTML = '<form><header><h2>Editar ação de resgate</h2></header><div class="reward-editor-grid">' +
      '<div class="reward-editor-fields"><label class="module-field">Nome<input name="name" maxlength="80" required></label>' +
      '<label class="module-field">Descrição<textarea name="description" maxlength="500"></textarea></label>' +
      flag("enabled", "Ação ativa") + number("duration", "Duração (s)", 1, 120) +
      '<details open><summary>Imagem ou vídeo</summary><p class="hint" data-visual-file></p><div class="action-row" data-visual-actions></div>' +
      '<div class="reward-number-grid">' +
      number("opacity", "Opacidade (%)", 0, 100) + number("videoVolume", "Volume do vídeo (%)", 0, 100) +
      flag("keepRatio", "Manter proporção (recorta as bordas)") + flag("loop", "Repetir mídia") + '</div></details>' +
      '<details open><summary>Som</summary><p class="hint" data-audio-file></p><div class="action-row" data-audio-actions></div>' +
      number("audioVolume", "Volume do som (%)", 0, 100) + '</details>' +
      '<details open><summary>Texto</summary><label class="module-field">Mensagem<textarea name="message" maxlength="1000"></textarea></label>' +
      '<details><summary>Variáveis da mensagem</summary><ul class="hint">' +
      '<li><code>{{user}}</code> — nome de quem fez o resgate</li>' +
      '<li><code>{{reward}}</code> — nome da recompensa</li>' +
      '<li><code>{{platform}}</code> — plataforma do resgate</li>' +
      '<li><code>{{cost}}</code> — custo em pontos</li>' +
      '<li><code>{{userInput}}</code> — texto enviado no resgate, quando houver</li>' +
      '<li><code>{{actionName}}</code> — nome da ação</li></ul>' +
      '<p class="hint">Exemplo <code>{{user}} entrou em serviço na colmeia!</code></p></details>' +
      flag("showMessage", "Exibir mensagem") + flag("showUser", "Exibir usuário em linha separada") + flag("showPlatform", "Exibir plataforma") +
      '<div class="reward-number-grid">' +
      select("textFont", "Fonte", '<option value="system">Padrão</option><option value="arial">Arial</option><option value="georgia">Georgia</option><option value="verdana">Verdana</option><option value="mono">Monoespaçada</option>') +
      number("textSize", "Tamanho (px)", 8, 144) +
      '<label class="module-field">Cor<input type="color" name="textColor"></label>' +
      select("textPosition", "Posição em relação à imagem", '<option value="over">Sobre a imagem</option><option value="above">Acima</option><option value="below">Abaixo</option><option value="left">À esquerda</option><option value="right">À direita</option>') +
      '</div><p class="hint" data-legacy-text hidden>Alterar a aparência do texto substitui o visual HTML/CSS salvo.</p></details>' +
      '<details><summary>Animações</summary><div class="reward-number-grid">' +
      select("entrance", "Entrada", animationOptions) + select("exit", "Saída", animationOptions) +
      number("animationMs", "Duração da animação (ms)", 0, 10000) + '</div></details>' +
      '<details open><summary>Resgates vinculados</summary><label class="module-field">Buscar recompensa<input type="search" data-search></label>' +
      '<div data-links></div></details></div><aside><div class="reward-preview" data-preview></div><p class="hint">Ajuste o tamanho e a posição da fonte de navegador no OBS.</p><div class="action-row" data-preview-actions></div></aside>' +
      '</div><p role="status" data-edit-status></p><footer class="action-row" data-edit-buttons><button type="submit">Salvar</button></footer></form>';
    const form = dialog.querySelector("form");
    const info = dialog.querySelector("[data-edit-status]");
    const get = name => dialog.querySelector("[data-" + name + "]");
    const preview = get("preview");
    const options = { ...action.effect, name: action.name, description: action.description, enabled: action.enabled,
      textFont: textDefaults.font, textSize: textDefaults.size, textColor: textDefaults.color, textPosition: textDefaults.position };
    const legacy = !action.effect.text && Boolean(action.effect.html || action.effect.css);
    get("legacy-text").hidden = !legacy;
    for (const [key, value] of Object.entries(options)) {
      const field = form.elements.namedItem(key);
      if (!field) continue;
      if (field.type === "checkbox") field.checked = value;
      else field.value = value ?? "";
    }
    function readEffect() {
      const effect = { ...action.effect, ...media };
      for (const name of Object.keys(action.effect)) {
        const field = form.elements.namedItem(name);
        if (!field) continue;
        effect[name] = field.type === "checkbox" ? field.checked : field.type === "number" ? field.valueAsNumber :
          (name === "audio" || name === "visual") ? field.value || null : field.value;
      }
      const text = { font: form.elements.textFont.value, size: form.elements.textSize.valueAsNumber,
        color: form.elements.textColor.value, position: form.elements.textPosition.value };
      if (!legacy || Object.keys(text).some(key => text[key] !== textDefaults[key])) effect.text = text;
      return effect;
    }
    let working = false;
    async function perform(task) {
      if (working) return;
      working = true;
      info.textContent = "";
      try { await task(); } catch (error) { info.textContent = error.message; }
      finally { working = false; }
    }
    async function showPreview(audioOnly = false) {
      if (!form.reportValidity()) return;
      if (audioOnly && !media.audio) { info.textContent = "Selecione um arquivo de áudio."; return; }
      const { url } = await invoke("preview", { id, effect: readEffect(), audioOnly });
      if (!dialog.open) return;
      const frame = iframe(audioOnly ? "Teste de áudio" : "Prévia da ação");
      frame.src = url;
      preview.replaceChildren(frame);
    }
    for (const [slot, label] of [["visual", "Escolher imagem ou vídeo"], ["audio", "Escolher som"]]) {
      const description = get(slot + "-file");
      const remove = button("Remover", () => { media[slot] = null; updateMedia(); });
      const test = slot === "audio" ? button("Testar som", () => perform(() => showPreview(true))) : null;
      function updateMedia() {
        description.textContent = media[slot] ?? "Nenhum arquivo selecionado.";
        remove.disabled = !media[slot];
        if (test) test.disabled = !media[slot];
      }
      const actions = get(slot + "-actions");
      actions.append(button(label, () => perform(async () => {
        const file = await invoke("selectMedia", { id, name: slot });
        if (file) { media[slot] = file; updateMedia(); }
      })), remove);
      if (test) actions.append(test);
      updateMedia();
    }
    get("preview-actions").append(button("Testar prévia", () => perform(() => showPreview())),
      button("Parar prévia", () => preview.replaceChildren()));
    get("edit-buttons").prepend(button("Fechar", () => dialog.close()));

    function drawLinks() {
      const search = get("search").value.trim().toLocaleLowerCase("pt-BR");
      const list = get("links");
      const choices = new Map();
      for (const snapshot of snapshots) for (const reward of snapshot.rewards) {
        const key = catalogKey(snapshot, reward);
        choices.set(keyOf(key), { key, title: reward.title || reward.type || reward.id, image: reward.image,
          cost: reward.cost, unavailable: ["disabled", "paused", "outOfStock"].includes(reward.availability) });
      }
      for (const [key, link] of links) if (!choices.has(key))
        choices.set(key, { ...link, unavailable: true, absent: true });
      list.replaceChildren();
      for (const [platform, label] of Object.entries(platformName)) {
        const group = document.createElement("fieldset");
        group.setAttribute("class", "reward-link-group");
        const legend = document.createElement("legend");
        legend.textContent = label;
        group.append(legend);
        for (const [idKey, item] of choices) {
          if (item.key.platform !== platform || !item.title.toLocaleLowerCase("pt-BR").includes(search)) continue;
          const row = document.createElement("label");
          row.className = "check-field";
          const check = document.createElement("input");
          check.type = "checkbox";
          check.checked = links.has(idKey);
          check.onchange = () => check.checked
            ? links.set(idKey, { key: item.key, title: item.title.slice(0, 200) }) : links.delete(idKey);
          row.append(check);
          const image = rewardImage(item);
          if (image) row.append(image);
          row.append(document.createTextNode(item.title + (item.cost == null ? "" : " · " + item.cost + " pontos") +
            (item.absent ? " · Sem confirmação na última lista" : item.unavailable ? " · Indisponível" : "")));
          group.append(row);
        }
        if (group.children.length === 1) group.append(document.createTextNode("Nenhuma recompensa nesta lista."));
        list.append(group);
      }
    }
    get("search").oninput = drawLinks;
    drawLinks();
    form.onsubmit = event => {
      event.preventDefault();
      void perform(async () => {
        const next = await withTransfer("save", { id, name: form.elements.name.value, description: form.elements.description.value,
          enabled: form.elements.enabled.checked, effect: readEffect(), links: [...links.values()] });
        if (next) { dialog.close(); onSaved?.(); }
      });
    };
    dialog.addEventListener("close", () => { preview.replaceChildren(); dialog.remove(); }, { once: true });
    document.body.append(dialog);
    dialog.showModal();
  }

  let panel, generation = 0, refreshTimer;
  async function mount(element) {
    panel = element;
    const version = ++generation;
    clearInterval(refreshTimer);
    const active = panel.querySelector("[data-reward-queue]");
    const feedback = panel.querySelector("[data-reward-feedback]");
    const cards = panel.querySelector("[data-reward-cards]");
    const settings = panel.querySelector("[data-reward-globals]");
    const copy = panel.querySelector("[data-reward-copy]");
    const open = panel.querySelector("[data-reward-open]");
    const url = panel.querySelector("[data-reward-url]");
    function report(task) { return Promise.resolve().then(task).catch(error => { feedback.textContent = error.message; }); }
    function showQueue(state) {
      url.value = state.url ?? "";
      copy.disabled = open.disabled = !state.url;
      panel.querySelector("[data-reward-clients]").textContent = state.clients + " cliente(s) conectado(s)";
      const running = state.active.map(item => item.name + (item.test ? " (teste)" : "")).join(", ") || "Nenhuma";
      const next = state.pending.map(item => item.name + (item.test ? " (teste)" : "")).join(", ") || "Nenhuma";
      active.textContent = (state.paused ? "Fila pausada. " : "") + "Em execução: " + running + ". Próximas: " + next + ".";
      const pause = panel.querySelector('[data-queue="pause"]');
      const resume = panel.querySelector('[data-queue="resume"]');
      pause.disabled = state.paused;
      resume.disabled = !state.paused;
    }
    function refresh() { if (!element.hidden && version === generation) void mount(element); }
    await report(async () => {
      const state = await invoke("state");
      if (version !== generation || element.hidden) return;
      feedback.textContent = "";
      url.value = state.url ?? "";
      copy.disabled = open.disabled = !state.url;
      showQueue(state);
      const fields = settings.elements;
      for (const [name, value] of Object.entries(state.globals)) {
        if (!fields[name]) continue;
        if (fields[name].type === "checkbox") fields[name].checked = value;
        else fields[name].value = value;
      }
      settings.onsubmit = event => {
        event.preventDefault();
        void report(async () => {
          const globals = Object.fromEntries(Object.keys(state.globals).map(key =>
            [key, !fields[key] ? state.globals[key] : fields[key].type === "checkbox" ? fields[key].checked : fields[key].valueAsNumber]));
          showQueue(await invoke("configure", { globals }));
          feedback.textContent = "Configurações salvas.";
        });
      };
      panel.querySelectorAll("[data-queue]").forEach(control => control.onclick = () => report(async () =>
        showQueue(await invoke("control", { control: control.dataset.queue }))));
      panel.querySelector("[data-reward-create]").onclick = () => report(async () => {
        const result = await appDialogs.prompt("Nome da ação", { title: "Nova ação", required: true, maxLength: 80 });
        if (result) { const action = await invoke("create", { name: result }); refresh(); await edit(action.id, refresh); }
      });
      panel.querySelector("[data-reward-import]").onclick = () => report(async () => { if (await invoke("import")) refresh(); });
      copy.onclick = () => report(async () => {
        await navigator.clipboard.writeText(url.value);
        feedback.textContent = "URL copiada.";
      });
      open.onclick = () => report(() => invoke("open"));

      const observer = new IntersectionObserver(entries => {
        for (const entry of entries) {
          if (!entry.isIntersecting) continue;
          observer.unobserve(entry.target);
          if (!state.url) continue;
          void invoke("preview", { id: entry.target.dataset.id, muted: true }).then(result => {
            if (version !== generation || !entry.target.isConnected || element.hidden) return;
            const frame = iframe("Prévia visual da ação");
            frame.src = result.url;
            entry.target.replaceChildren(frame);
          }, () => {});
        }
      }, { rootMargin: "100px" });
      cards.replaceChildren();
      for (const action of state.actions) {
        const card = document.createElement("article");
        card.className = "panel";
        const thumb = document.createElement("div");
        thumb.className = "reward-preview";
        thumb.dataset.id = action.id;
        const title = document.createElement("h3");
        title.textContent = action.name;
        const tags = document.createElement("p");
        tags.className = "hint";
        const platforms = [...new Set(action.links.map(link => platformName[link.key.platform]))].join(", ");
        tags.textContent = [action.enabled ? "Ativa" : "Desativada", action.effect.duration + " s",
          action.links.length + " vínculo(s)", platforms].filter(Boolean).join(" · ");
        const row = document.createElement("div");
        row.className = "action-row";
        const menu = document.createElement("details");
        menu.className = "overlay-card-menu";
        const summary = document.createElement("summary");
        summary.textContent = "⋯";
        summary.setAttribute("aria-label", "Opções da ação");
        menu.append(summary, button("Duplicar", () => report(async () => { await invoke("duplicate", { id: action.id }); refresh(); })),
          button("Exportar", () => report(() => invoke("export", { id: action.id }))),
          button("Excluir", () => report(async () => {
            if (await appDialogs.confirm("Excluir " + action.name + " e seus vínculos?", { accept: "Excluir" })) {
              await invoke("delete", { id: action.id }); refresh();
            }
          })));
        row.append(button("Editar", () => report(() => edit(action.id, refresh))),
          button("Testar", () => report(async () => {
            showQueue(await invoke("test", { id: action.id }));
            feedback.textContent = "Teste enviado à fila de resgates.";
          })), menu);
        card.append(thumb, title, tags, row);
        cards.append(card);
        observer.observe(thumb);
      }
      if (state.actions.length === 0) cards.textContent = "Crie ou importe uma ação para começar.";
      refreshTimer = setInterval(() => {
        if (version !== generation || element.hidden || document.querySelector("#overlays-page")?.hidden) {
          if (element.hidden) { observer.disconnect(); clearInterval(refreshTimer); }
          return;
        }
        void invoke("queue").then(showQueue, () => {});
      }, 1000);
    });
  }

  function catalogLink(container, snapshot, reward, actions, update) {
    const key = catalogKey(snapshot, reward);
    const selected = actions.find(action => action.links.some(link => keyOf(link.key) === keyOf(key)));
    const select = document.createElement("select");
    select.setAttribute("aria-label", "Ação vinculada a " + (reward.title || reward.type || reward.id));
    select.append(new Option("Sem ação vinculada", ""),
      ...actions.map(action => new Option(action.name, action.id, false, selected?.id === action.id)));
    select.onchange = async () => {
      select.disabled = true;
      try {
        const state = await withTransfer("link", { destination: select.value || null,
          link: { key, title: (reward.title || reward.type || reward.id).slice(0, 200) } });
        if (state) update(state.actions);
        else select.value = selected?.id ?? "";
      } catch (error) {
        select.value = selected?.id ?? "";
        feedback.textContent = error.message;
      } finally { select.disabled = false; }
    };
    const feedback = document.createElement("span");
    feedback.className = "hint";
    feedback.setAttribute("role", "status");
    container.append(select);
    if (selected) container.append(button("Editar ação", () =>
      edit(selected.id, () => invoke("state").then(state => update(state.actions))).catch(error => { feedback.textContent = error.message; })));
    container.append(feedback);
  }

  window.rewardActions = Object.freeze({ mount, catalogLink, list: async () => (await invoke("state")).actions });
})();
