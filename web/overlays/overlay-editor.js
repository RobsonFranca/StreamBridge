function mountOverlayEditor(container, opened, { closed, saved }) {
  const bridge = window.StreamBridge;
  const music = opened.metadata.type === "music";
  const prefix = music ? "overlay.music." : "overlay.chat.";
  const dialog = document.createElement("dialog");
  dialog.className = "overlay-dialog overlay-editor";
  dialog.innerHTML = `
    <div class="panel-heading"><h2 id="overlay-editor-title"></h2><span class="hint" data-dirty></span></div>
    <nav class="action-row editor-tabs" aria-label="Arquivos do template">
      <button type="button" data-tab="layout" class="secondary">Layout HTML</button>
      <button type="button" data-tab="message" class="secondary">Mensagem HTML</button>
      <button type="button" data-tab="css" class="secondary">CSS</button>
      <button type="button" data-tab="assets" class="secondary">Assets</button>
      <button type="button" data-tab="settings" class="secondary">Configurações</button>
      <button type="button" data-tab="variables" class="secondary">Variáveis</button>
    </nav>
    <div class="editor-body">
      <div class="editor-files">
        <div data-page="layout"></div><div data-page="message" hidden></div><div data-page="css" hidden></div>
        <div data-page="assets" hidden>
          <button class="secondary" type="button" data-add-asset>Importar imagem ou fonte</button>
          <ul class="editor-assets" data-assets></ul>
        </div>
        <div data-page="settings" class="editor-preferences" hidden>
          <button class="secondary" type="button" data-inherit>Restaurar configurações herdadas</button>
          <div data-settings class="module-grid"></div>
        </div>
        <div data-page="variables" class="editor-variables" hidden>
          <p>Use <code>{{username}}</code> para texto e <code>{{#if isModerator}}…{{/if}}</code> para condições.</p>
          <dl>
            <dt><code>username, userId, userColor</code></dt><dd>Nome, ID e cor do usuário. No CSS, use <code>var(--user-color)</code>.</dd>
            <dt><code>message, messageText, messageId</code></dt><dd>Mensagem com emotes, texto puro e identificador.</dd>
            <dt><code>platform, platformIcon, badges, reply</code></dt><dd>Plataforma, identificação visual, badges e resposta.</dd>
            <dt><code>timestamp, roles</code></dt><dd>Horário e funções disponíveis, separadas por espaços.</dd>
            <dt><code>isBroadcaster, isModerator, isSubscriber, isVip, isFounder, isOg</code></dt><dd>Condições para funções confirmadas pela plataforma.</dd>
          </dl>
          <p>Use fragmentos HTML com tags fechadas, incluindo <code>&lt;img /&gt;</code> e <code>&lt;br /&gt;</code>. O layout exige um único <code>id="messages"</code>.</p>
          <p>Use somente <code>./assets/nome.ext</code> para imagens e fontes. Fragmentos como <code>{{message}}</code> entram no conteúdo, e <code>{{platform}}</code> pode ser usado nas classes.</p>
          <p>Atalhos: Tab para indentar, Shift+Tab para recuar e Ctrl+S para salvar.</p>
        </div>
      </div>
      <section class="editor-preview" aria-label="Pré-visualização isolada">
        <div class="editor-preview-scroll">
          <div class="editor-preview-fit"><div class="editor-preview-frame checker" data-frame></div></div>
        </div>
        <div class="action-row">
          <button class="secondary" type="button" data-sample>Adicionar teste</button>
          <button class="secondary" type="button" data-clear>Limpar</button>
          <label class="check-field"><input type="checkbox" data-continuous> Contínuo</label>
          <label class="check-field"><input type="checkbox" data-checker checked> Quadriculado</label>
        </div>
        <div class="action-row editor-dimensions">
          <label class="module-field">Largura <input type="number" min="120" max="1920" value="540" data-width></label>
          <label class="module-field">Altura <input type="number" min="120" max="1080" value="380" data-height></label>
        </div>
      </section>
    </div>
    <p class="hint" data-status role="status"></p>
    <div class="action-row">
      <button type="button" data-save>Salvar</button>
      <button class="secondary" type="button" data-cancel>Cancelar</button>
      <button class="secondary" type="button" data-restore>Restaurar template</button>
    </div>
  `;
  dialog.setAttribute("aria-labelledby", "overlay-editor-title");
  const get = selector => dialog.querySelector(selector);
  get("h2").textContent = opened.metadata.name;
  const status = get("[data-status]");
  const frame = get("[data-frame]");
  const viewport = get(".editor-preview-scroll");
  const fittedFrame = get(".editor-preview-fit");
  const iframe = document.createElement("iframe");
  iframe.title = "Prévia isolada do overlay";
  iframe.setAttribute("sandbox", "allow-scripts allow-same-origin");
  iframe.referrerPolicy = "no-referrer";
  const previewOrigin = opened.previewUrl ? new URL(opened.previewUrl).origin : null;
  if (opened.previewUrl) {
    iframe.src = opened.previewUrl;
    frame.append(iframe);
  } else frame.textContent = "Inicie o servidor local para usar a prévia.";
  function preview(action, options) {
    if (previewOrigin) iframe.contentWindow?.postMessage({ action, ...options }, previewOrigin);
  }
  function previewReady(event) {
    if (event.source === iframe.contentWindow && event.origin === previewOrigin &&
        event.data?.type === "streambridge-overlay-preview" && event.data.ready === true) {
      frame.dataset.ready = "true";
    }
  }
  window.addEventListener("message", previewReady);

  const editors = {};
  for (const [key, label] of [["layout", "Layout HTML"], ["message", "Mensagem HTML"], ["css", "CSS"]]) {
    if (!music || key !== "message")
      editors[key] = createOverlayCodeEditor(get('[data-page="' + key + '"]'), opened.template[key], label, changed);
  }
  if (music) {
    get('[data-tab="message"]').hidden = true;
    get('[data-page="variables"]').innerHTML = `<p>Use <code>{{title}}</code> e <code>{{#if hasTrack}}…{{/if}}</code> no Layout HTML.</p>
      <p>Faixa: title, artist, album, artworkUrl, trackId, trackUrl, provider, providerIcon.</p>
      <p>Player: hasTrack, isPlaying, isPaused, isBuffering, duration, durationMs, position, positionMs, progress, volume, isMuted.</p>
      <p>Origem: isRequested, isPlaylistTrack, isManualTrack, playlistName, requestedBy, requestedPlatform, requestedPlatformIcon.</p>
      <p>Fila: queueCount, pendingApprovalCount, nextTitle, nextArtist, nextArtworkUrl, nextRequestedBy, nextRequestedPlatform, hasNextTrack.</p>
      <p>Sessão: sessionActive, sessionName, requestsEnabled, playbackMode.</p>
      <p>Visibilidade: showArtwork, showArtist, showAlbum, showProgress, showDuration, showRequester, showPlatform, showQueue, showNext, showPlayback, showIdle, transparent.</p>
      <p>Vincule o progresso com <code>style="width: {{progress}}%"</code> e a capa com <code>src="{{artworkUrl}}"</code>.</p>`;
  }
  const preferences = music
    ? createMusicOverlayPreferences(get("[data-settings]"), opened.metadata.overrides.music ?? {}, opened.globalSettings)
    : createOverlayPreferences(get("[data-settings]"), opened.metadata.overrides, opened.globalSettings);
  get("[data-settings]").addEventListener("input", changed);
  get("[data-inherit]").onclick = () => { preferences.inheritAll(); changed(); };
  for (const button of dialog.querySelectorAll("[data-tab]")) {
    button.addEventListener("click", () => selectTab(button.dataset.tab));
  }
  function selectTab(name) {
    for (const button of dialog.querySelectorAll("[data-tab]")) button.setAttribute("aria-pressed", String(button.dataset.tab === name));
    for (const page of dialog.querySelectorAll("[data-page]")) page.hidden = page.dataset.page !== name;
  }
  selectTab("layout");
  if (opened.previewOnly) {
    get(".editor-tabs").hidden = true;
    get(".editor-files").hidden = true;
    get("[data-save]").hidden = true;
    get("[data-restore]").hidden = true;
    get("[data-cancel]").textContent = "Fechar";
    get(".editor-body").classList.add("overlay-preview-only");
  }

  let width = 540;
  let height = 380;
  function fitPreview() {
    if (!viewport.clientWidth || !viewport.clientHeight) return;
    const scale = Math.min(viewport.clientWidth / width, viewport.clientHeight / height);
    fittedFrame.style.width = width * scale + "px";
    fittedFrame.style.height = height * scale + "px";
    frame.style.transform = "scale(" + scale + ")";
  }
  function dimensions() {
    const widthInput = get("[data-width]");
    const heightInput = get("[data-height]");
    if (widthInput.validity.valid && widthInput.valueAsNumber) width = widthInput.valueAsNumber;
    if (heightInput.validity.valid && heightInput.valueAsNumber) height = heightInput.valueAsNumber;
    frame.style.width = width + "px";
    frame.style.height = height + "px";
    fitPreview();
  }
  const resizePreview = new ResizeObserver(fitPreview);
  resizePreview.observe(viewport);
  for (const field of ["width", "height"]) get("[data-" + field + "]").addEventListener("input", dimensions);
  dimensions();
  get("[data-checker]").onchange = event => frame.classList.toggle("checker", event.target.checked);
  get("[data-sample]").onclick = () => preview("add");
  get("[data-clear]").onclick = () => preview("clear");
  get("[data-continuous]").onchange = event => preview("continuous", { enabled: event.target.checked });
  if (music) {
    get("[data-sample]").textContent = "Próxima simulação";
    const select = document.createElement("select");
    select.setAttribute("aria-label", "Estado simulado");
    ["Playlist", "Pedido Twitch", "Pedido Kick", "Pausada", "Carregando", "Sem capa", "Sem artista",
      "Título longo", "Fila vazia", "Fila com pedidos", "Sem faixa"].forEach((label, index) => select.add(new Option(label, index)));
    select.onchange = () => preview("sample", { sample: Number(select.value) });
    const toggle = document.createElement("button"); toggle.type = "button"; toggle.textContent = "Play/Pausa";
    toggle.onclick = () => preview("toggle");
    const reveal = document.createElement("button"); reveal.type = "button"; reveal.textContent = "Simular !music";
    reveal.onclick = () => preview("reveal");
    const seek = document.createElement("input"); seek.type = "range"; seek.max = 100; seek.value = 26;
    seek.setAttribute("aria-label", "Progresso simulado");
    seek.oninput = () => preview("progress", { value: seek.valueAsNumber });
    get("[data-sample]").parentElement.append(select, toggle, reveal, seek);
  }

  let dirty = false;
  let timer;
  let generation = 0;
  let inFlight = Promise.resolve();
  let saving = false;
  let assetNames = opened.assets;
  const token = opened.token;
  const reportDirty = () => { get("[data-dirty]").textContent = dirty ? "Alterações não salvas" : ""; };

  function setStatus(message, error = false) {
    status.textContent = message;
    status.classList.toggle("editor-error", error);
  }

  function templateStatus(error) {
    return {
      INVALID_TEMPLATE_LAYOUT: "layout",
      INVALID_TEMPLATE_MESSAGE: "message",
      INVALID_TEMPLATE_CSS: "css"
    }[error.code];
  }

  function parameters() {
    const originalCss = editors.css.value;
    const css = originalCss.replace(/^\s*CSS[\t ]*\r?\n/i, "");
    const localCss = css.replace(/^[\t ]*@import\s+url\(\s*(['"])https:\/\/fonts\.googleapis\.com\/css2?\?[^'"\r\n]+\1\s*\)\s*;[\t ]*\r?\n?/gim, "");
    return {
      input: { draft: token, template: { layout: editors.layout.value, message: editors.message?.value ?? "", css: localCss },
        overrides: music ? { music: preferences.read() } : preferences.read() },
      removedGoogleFonts: css !== localCss,
      normalizedCss: originalCss !== localCss
    };
  }
  function changed() {
    dirty = true;
    reportDirty();
    clearTimeout(timer);
    const version = ++generation;
    timer = setTimeout(() => {
      inFlight = inFlight.then(async () => {
        if (version !== generation || !dialog.open || saving) return;
        try {
          const { input, removedGoogleFonts } = parameters();
          await bridge.invoke(prefix + "editor.validate", input);
          if (version === generation) {
            setStatus(removedGoogleFonts ? "A prévia usa as fontes de reserva. A importação do Google Fonts será removida ao salvar." : "");
            preview("refresh");
          }
        } catch (error) { if (version === generation) setStatus(error.message, true); }
      });
    }, 300);
  }

  function assets() {
    const list = get("[data-assets]");
    list.replaceChildren();
    for (const name of assetNames) {
      const item = document.createElement("li");
      const label = document.createElement("code");
      label.textContent = "./assets/" + name;
      if (opened.previewUrl && /\.(png|jpe?g|webp|gif)$/.test(name)) {
        const image = document.createElement("img");
        image.src = opened.previewUrl + "/assets/" + name;
        image.alt = name;
        item.append(image);
      } else if (opened.previewUrl) {
        const font = document.createElement("button");
        font.type = "button";
        font.className = "secondary";
        font.textContent = "Prévia da fonte";
        font.onclick = () => preview("font", { name });
        item.append(font);
      }
      const copy = document.createElement("button");
      const remove = document.createElement("button");
      for (const button of [copy, remove]) {
        button.type = "button";
        button.className = "secondary";
      }
      copy.textContent = "Copiar caminho";
      remove.textContent = "Excluir";
      copy.onclick = async () => {
        try { await navigator.clipboard.writeText(label.textContent); setStatus("Caminho copiado."); }
        catch { setStatus(label.textContent); }
      };
      remove.onclick = () => void changeAssets("delete", { name });
      item.append(label, copy, remove);
      list.append(item);
    }
  }
  async function changeAssets(action, extra = {}) {
    try {
      const result = await bridge.invoke(prefix + "asset." + action, { draft: token, ...extra }, { timeoutMs: 900000 });
      if (result && dialog.open) { assetNames = result; assets(); changed(); }
    } catch (error) { setStatus(error.message, true); }
  }
  get("[data-add-asset]").onclick = () => void changeAssets("add");
  assets();
  get("[data-restore]").onclick = async () => {
    if (!await appDialogs.confirm("Restaurar o HTML e CSS do template padrão neste rascunho?", { accept: "Restaurar" })) return;
    for (const [key, editor] of Object.entries(editors)) editor.set(opened.defaultTemplate[key]);
    changed();
  };
  async function save() {
    if (saving || opened.previewOnly) return;
    saving = true;
    get("[data-save]").disabled = true;
    clearTimeout(timer);
    const version = ++generation;
    setStatus("Salvando…");
    try {
      const { input, removedGoogleFonts, normalizedCss } = parameters();
      await inFlight;
      await bridge.invoke(prefix + "editor.save", input, { timeoutMs: 10000 });
      saved?.();
      if (version === generation) {
        if (normalizedCss) editors.css.set(input.template.css);
        dirty = false;
        reportDirty();
        preview("refresh");
        setStatus(removedGoogleFonts
          ? "Overlay salvo. A importação do Google Fonts foi removida. Use Assets para adicionar os arquivos das fontes."
          : "Overlay salvo. As fontes no OBS recebem a atualização.");
      }
    } catch (error) {
      const invalidTab = templateStatus(error);
      if (invalidTab) selectTab(invalidTab);
      setStatus("Não foi possível salvar. " + error.message, true);
    }
    finally {
      saving = false;
      get("[data-save]").disabled = false;
      if (version !== generation && dirty) changed();
    }
  }
  get("[data-save]").onclick = () => void save();
  let confirmingClose = false;
  async function closeEditor() {
    if (saving || confirmingClose) return;
    confirmingClose = true;
    try {
      if (!dirty || await appDialogs.confirm("Descartar as alterações não salvas?", { accept: "Descartar" })) dialog.close();
    } finally { confirmingClose = false; }
  }
  get("[data-cancel]").onclick = closeEditor;
  dialog.addEventListener("cancel", event => { event.preventDefault(); void closeEditor(); });
  dialog.addEventListener("keydown", event => {
    if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === "s") {
      event.preventDefault();
      void save();
    }
  });
  const globalsChanged = () => preview("refresh");
  container.addEventListener("overlay-global-update", globalsChanged);
  dialog.addEventListener("close", () => {
    clearTimeout(timer);
    resizePreview.disconnect();
    container.removeEventListener("overlay-global-update", globalsChanged);
    window.removeEventListener("message", previewReady);
    void bridge.invoke(prefix + "editor.close", { draft: token }).catch(() => {});
    dialog.remove();
    closed();
  }, { once: true });
  container.append(dialog);
  dialog.showModal();
}

function createOverlayCodeEditor(container, initial, label, onChange) {
  const shell = document.createElement("div");
  shell.className = "code-editor";
  const gutter = document.createElement("pre");
  const highlight = document.createElement("pre");
  const input = document.createElement("textarea");
  gutter.className = "code-gutter";
  highlight.className = "code-highlight";
  gutter.setAttribute("aria-hidden", "true");
  highlight.setAttribute("aria-hidden", "true");
  input.setAttribute("aria-label", label);
  input.spellcheck = false;
  input.wrap = "off";
  input.value = initial;
  shell.append(gutter, highlight, input);
  container.append(shell);

  function syncScroll() {
    highlight.scrollTop = gutter.scrollTop = input.scrollTop;
    highlight.scrollLeft = input.scrollLeft;
  }
  function paint() {
    const value = input.value;
    gutter.textContent = value.split("\n").map((_, index) => index + 1).join("\n") + "\n";
    highlight.replaceChildren();
    let index = 0;
    for (const match of value.matchAll(/(\{\{[^\n]*?\}\}|<\/?[\w-]+|<\!--[\s\S]*?-->|\/\*[\s\S]*?\*\/|"[^"\n]*"|'[^'\n]*'|#[\da-fA-F]{3,8}\b|[\w-]+(?=\s*:))/g)) {
      highlight.append(value.slice(index, match.index));
      const colored = document.createElement("span");
      colored.textContent = match[0];
      colored.className = match[0].startsWith("{{") ? "code-variable" : "code-token";
      highlight.append(colored);
      index = match.index + match[0].length;
    }
    highlight.append(value.slice(index) + "\n");
    syncScroll();
  }
  input.addEventListener("scroll", syncScroll);
  input.addEventListener("input", () => { paint(); onChange(); });
  input.addEventListener("keydown", event => {
    const start = input.selectionStart;
    const end = input.selectionEnd;
    const lineStart = input.value.lastIndexOf("\n", start - 1) + 1;
    if (event.key === "Tab" && !event.ctrlKey && !event.altKey && !event.metaKey) {
      event.preventDefault();
      if (event.shiftKey) {
        const spaces = /^ {1,2}/.exec(input.value.slice(lineStart))?.[0].length ?? 0;
        input.setRangeText("", lineStart, lineStart + spaces, "preserve");
      } else input.setRangeText("  ", start, end, "end");
    } else if (event.key === "Enter") {
      event.preventDefault();
      const indentation = /^ */.exec(input.value.slice(lineStart, start))[0];
      input.setRangeText("\n" + indentation, start, end, "end");
    } else return;
    paint();
    onChange();
  });
  paint();
  return { get value() { return input.value; }, set(value) { input.value = value; paint(); } };
}
