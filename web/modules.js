(() => {
  const overlays = [
    ["Chat", "Exibe mensagens do chat na transmissão.", "chat"],
    ["Música atual", "Exibe a faixa em reprodução e o artista.", "music"],
    ["Alertas", "Exibe avisos e eventos na transmissão.", "layers"]
  ];
  document.getElementById("module-pages").innerHTML = `
    <section class="module-page" id="music-page" aria-labelledby="music-title" hidden>
      <h1 id="music-title">Músicas</h1>
      <div class="module-grid">
        <article class="panel music-player">
          <div class="panel-heading"><h2>YouTube Music</h2><span class="pill">Integração indisponível</span></div>
          <label class="module-field">Playlist
            <select disabled><option>Nenhuma playlist disponível</option></select>
          </label>
          <div class="track">
            <div class="track-cover" data-icon="music"></div>
            <div><h3>Nenhuma música em reprodução</h3>
              <p class="hint">Artista —</p>
              <p class="hint">Recomendação — usuário e plataforma</p>
            </div>
          </div>
          <progress value="0" max="1" aria-label="Progresso da música"></progress>
          <div class="track-time"><span>0:00</span><span aria-label="Duração indisponível">—:—</span></div>
          <div class="action-row" aria-label="Controles de reprodução">
            <button class="secondary" type="button" data-icon="previous" title="Anterior" aria-label="Anterior" disabled></button>
            <button class="secondary" type="button" data-icon="play" title="Reproduzir" aria-label="Reproduzir" disabled></button>
            <button class="secondary" type="button" data-icon="pause" title="Pausar" aria-label="Pausar" disabled></button>
            <button class="secondary" type="button" data-icon="next" title="Próxima" aria-label="Próxima" disabled></button>
          </div>
        </article>
        <article class="panel">
          <h2>Próximas músicas</h2>
          <p class="module-empty">A fila está vazia.</p>
          <label class="module-field">Adicionar música manualmente
            <input type="text" placeholder="Nome ou link da música" disabled>
          </label>
          <button class="secondary" type="button" disabled>Adicionar à fila</button>
        </article>
      </div>
    </section>
    <section class="module-page" id="overlays-page" aria-labelledby="overlays-title" hidden>
      <h1 id="overlays-title">Overlays</h1>
      <p class="module-hint">A configuração e as URLs estarão disponíveis quando o servidor de overlays estiver integrado.</p>
      <div class="module-grid">
        ${overlays.map(([name, description, icon]) => `
          <article class="panel">
            <h2>${name}</h2>
            <p class="hint">${description}</p>
            <div class="overlay-preview"><span data-icon="${icon}"></span>Pré-visualização</div>
            <label class="module-field">URL do overlay <input type="url" placeholder="URL indisponível" disabled></label>
            <div class="action-row">
              <button class="secondary" type="button" disabled>Configurar</button>
              <button class="secondary" type="button" disabled>Copiar URL</button>
            </div>
          </article>
        `).join("")}
      </div>
    </section>
    <section class="module-page" id="commands-page" aria-labelledby="commands-title" hidden>
      <h1 id="commands-title">Comandos</h1>
      <div class="module-grid" id="desktop-command-controls"></div>
    </section>
    <section class="module-page" id="permissions-page" aria-labelledby="permissions-title" hidden>
      <h1 id="permissions-title">Permissões dos comandos</h1>
      <div class="module-grid" id="desktop-command-permissions"></div>
    </section>
    <section class="module-page" id="connections-page" aria-labelledby="connections-title" hidden>
      <h1 id="connections-title">Conexões</h1>
      <div class="module-grid">
        <article class="panel platform-card platform-twitch">
          <h2>Twitch</h2>
          <p class="source-status" id="twitch-card-status" role="status"></p>
          <p class="hint" id="twitch-card-account"></p>
          <button class="secondary" type="button" data-chat-target="twitch-reward-settings">Gerenciar conta</button>
        </article>
        <article class="panel platform-card platform-kick">
          <h2>Kick</h2>
          <p class="source-status" id="kick-card-status" role="status"></p>
          <p class="hint">O chat da Kick usa o nome do canal.</p>
          <button class="secondary" type="button" data-chat-target="kick-channel">Gerenciar canal</button>
        </article>
        <article class="panel platform-card platform-youtube">
          <h2>YouTube Music</h2>
          <p class="hint">Integração indisponível</p>
          <p class="hint">Nenhuma conta Google conectada.</p>
          <button class="secondary" type="button" disabled>Conectar conta Google</button>
        </article>
      </div>
    </section>
    <section class="module-page" id="settings-page" aria-labelledby="settings-title" hidden>
      <h1 id="settings-title">Configurações</h1>
      <div class="module-grid">
        <article class="panel" aria-labelledby="app-info-title">
          <h2 id="app-info-title">Informações do aplicativo</h2>
          <dl class="app-info-list">
            <dt>Ambiente</dt><dd id="app-environment">Web</dd>
            <dt>Versão do aplicativo</dt><dd id="app-version">—</dd>
            <dt>Versão do protocolo</dt><dd id="app-protocol">—</dd>
            <dt>Comunicação</dt><dd id="app-bridge-status" role="status">Disponível no Desktop</dd>
          </dl>
          <button class="secondary" type="button" id="app-ping" hidden disabled>Testar comunicação</button>
          <p id="app-ping-result" class="hint" role="status" hidden></p>
        </article>
        <article class="panel">
          <h2>Notificações do chat</h2>
          <p class="hint">Configure o aviso visual, o som e o volume.</p>
          <button class="secondary" id="settings-open-alerts" type="button" aria-haspopup="dialog" aria-controls="chat-settings">Abrir ajustes de avisos</button>
        </article>
        <article class="panel">
          <h2>Aparência</h2>
          <label class="check-field"><input type="checkbox" id="settings-collapse-sidebar"> Mostrar apenas ícones no menu</label>
        </article>
        <article class="panel">
          <h2>Aplicativo e janelas</h2>
          <p class="hint">As opções de comportamento da janela ainda estão indisponíveis.</p>
          <label class="check-field"><input type="checkbox" disabled> Manter a janela sempre no topo</label>
        </article>
      </div>
    </section>
  `;
})();
