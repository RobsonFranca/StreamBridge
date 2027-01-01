(() => {
  document.getElementById("module-pages").innerHTML = `
    <section class="module-page music-page" id="music-page" aria-labelledby="music-title" hidden>
      <div class="panel-heading music-heading">
        <h1 id="music-title">Músicas</h1>
        <div class="action-row">
          <button type="button" class="secondary" id="music-home" disabled>Início</button>
          <button type="button" class="secondary" id="music-reload" disabled>Atualizar</button>
          <button type="button" class="secondary" id="music-external" title="A sessão fica no navegador externo" disabled>Entrar pelo navegador</button>
          <button type="button" class="secondary" id="music-collapse" aria-controls="music-panel" aria-expanded="true">Recolher painel</button>
        </div>
      </div>
      <div class="music-browser-tabs" id="music-browser-tabs" aria-label="Abas do player" hidden>
        <span class="music-browser-tab" id="music-main-tab">YouTube Music</span>
        <div class="music-browser-tab" id="music-request-tab" hidden>
          <span id="music-request-tab-title">Pedido musical</span>
          <button type="button" class="secondary" id="music-close-request-tab" aria-label="Fechar aba do pedido" title="Fechar aba do pedido">×</button>
        </div>
      </div>
      <div class="music-workspace">
        <div id="music-surface" class="music-surface">
          <div class="music-start">
            <h2>YouTube Music</h2>
            <p id="music-start-status" class="hint">Abra o player para pesquisar e ouvir músicas.</p>
            <button type="button" id="music-start" disabled>Abrir player</button>
          </div>
        </div>
        <div id="music-divider" class="music-divider" role="separator" tabindex="0" aria-label="Largura do painel musical"
          aria-orientation="vertical" aria-controls="music-panel" aria-valuemin="220" aria-valuemax="600" aria-valuenow="292"></div>
        <aside id="music-panel" class="panel music-panel" aria-label="Painel do StreamBridge">
          <h2>Player do StreamBridge</h2>
          <p id="music-connection" class="hint" role="status">Player fechado</p>
          <div id="music-controls"></div>
          <label class="module-field">Mini player no chat
            <select id="music-mini-mode">
              <option value="compact">Compacto</option><option value="hidden">Oculto</option>
            </select>
          </label>
        </aside>
      </div>
      <p id="music-error" class="hint" role="status" hidden></p>
    </section>
    <section class="module-page" id="overlays-page" aria-labelledby="overlays-title" hidden>
      <h1 id="overlays-title">Overlays</h1>
      <span class="pill" id="overlay-server-status" role="status">Consultando servidor...</span>
      <div class="overlay-category-tabs" role="tablist" aria-label="Categoria de overlay">
        <button class="secondary" type="button" role="tab" id="overlay-tab-chat" data-overlay-category="chat" aria-selected="true" aria-controls="overlay-category-config" disabled>Chat</button>
        <button class="secondary" type="button" role="tab" id="overlay-tab-rewards" data-overlay-category="rewards" aria-selected="false" aria-controls="overlay-reward-config" tabindex="-1" disabled>Resgates</button>
        <button class="secondary" type="button" role="tab" id="overlay-tab-music" data-overlay-category="music" aria-selected="false" aria-controls="overlay-category-config" tabindex="-1" disabled>Player</button>
      </div>
      <div class="overlay-category-config" id="overlay-category-config" role="tabpanel" aria-labelledby="overlay-tab-chat" hidden>
      <article class="panel" id="chat-overlay-settings">
        <div class="panel-heading">
          <h2 id="overlay-category-title"></h2>
        </div>
        <p class="hint"><span id="overlay-client-count">0</span> clientes conectados</p>
        <div class="action-row">
          <button class="secondary" type="button" id="overlay-create" disabled>Novo do padrão</button>
          <button class="secondary" type="button" id="overlay-import" disabled>Importar ZIP</button>
        </div>
        <div class="overlay-project-grid" id="overlay-projects" role="group" aria-label="Overlays da categoria"></div>
        <p class="hint" id="overlay-action-status" role="status"></p>
        <div id="overlay-editor"></div>
      </article>
      <details class="panel">
        <summary>Configurações globais da categoria</summary>
        <form id="overlay-config-form">
          <fieldset class="module-fields" disabled>
            <legend>Aparência, filtros e servidor</legend>
            <label class="module-field">Porta do servidor
              <input name="port" type="number" min="1024" max="65535" required>
            </label>
            <div id="overlay-global-fields" class="module-grid"></div>
            <button class="secondary" type="submit">Aplicar configurações</button>
            <p class="hint" id="overlay-global-status" role="status"></p>
          </fieldset>
        </form>
      </details>
      </div>
<div class="overlay-category-config" id="overlay-reward-config" role="tabpanel" aria-labelledby="overlay-tab-rewards" hidden>
        <article class="panel">
          <h2>Alertas de resgates</h2>
          <label class="module-field">URL compartilhada<input type="url" data-reward-url readonly></label>
          <p class="hint" data-reward-clients></p>
          <div class="action-row">
            <button type="button" class="secondary" data-reward-copy>Copiar URL</button>
            <button type="button" class="secondary" data-reward-open>Abrir no navegador</button>
            <button type="button" data-reward-create>Nova ação</button>
            <button type="button" class="secondary" data-reward-import>Importar ZIP</button>
          </div>
          <p role="status" class="hint" data-reward-feedback></p>
          <div class="overlay-project-grid" data-reward-cards></div>
        </article>
        <details class="panel">
          <summary>Configurações globais e fila</summary>
          <form data-reward-globals>
            <div class="reward-number-grid">
              <label class="module-field">Volume geral (%)<input name="volume" type="number" min="0" max="100" required></label>
              <label class="module-field">Intervalo (ms)<input name="intervalMs" type="number" min="0" max="60000" required></label>
            </div>
            <label class="check-field"><input type="checkbox" name="concurrent"> Executar ações simultaneamente</label>
            <button class="secondary" type="submit">Salvar configurações</button>
          </form>
          <p class="hint" data-reward-queue role="status"></p>
          <div class="action-row">
            <button type="button" class="secondary" data-queue="pause">Pausar fila</button>
            <button type="button" class="secondary" data-queue="resume">Retomar fila</button>
            <button type="button" class="secondary" data-queue="skip">Pular atual</button>
            <button type="button" class="secondary" data-queue="stop">Interromper execução</button>
            <button type="button" class="secondary" data-queue="clear">Limpar pendentes</button>
          </div>
        </details>
      </div>
    </section>
    <section class="module-page" id="commands-page" aria-labelledby="commands-title" hidden>
      <h1 id="commands-title">Comandos</h1>
      <div class="command-categories" id="desktop-command-controls"></div>
    </section>
    <section class="module-page" id="connections-page" aria-labelledby="connections-title" hidden>
      <h1 id="connections-title">Conexões</h1>
      <div class="module-grid">
        <article class="panel platform-card platform-twitch" data-oauth="twitch">
          <h2><img class="platform-icon" data-auth-logo alt=""> Twitch</h2>
          <p class="source-status" id="twitch-card-status" role="status"></p>
          <p class="hint" data-auth-status role="status">Consultando sessão…</p>
          <p><img data-auth-avatar width="48" height="48" referrerpolicy="no-referrer" alt="" hidden> <strong data-auth-name></strong></p>
          <p class="hint" data-auth-channel></p>
          <p class="hint" data-auth-scopes></p>
          <p class="hint" data-auth-warning role="status"></p>
          <div class="action-row">
            <button type="button" data-auth-connect disabled>Conectar</button>
            <button class="secondary" type="button" data-auth-disconnect hidden>Desconectar</button>
            <button class="secondary" type="button" data-auth-cancel hidden>Cancelar</button>
          </div>
        </article>
        <article class="panel platform-card platform-kick" data-oauth="kick">
          <h2><img class="platform-icon" data-auth-logo alt=""> Kick</h2>
          <p class="source-status" id="kick-card-status" role="status"></p>
          <p class="hint" data-auth-status role="status">Consultando sessão…</p>
          <p><img data-auth-avatar width="48" height="48" referrerpolicy="no-referrer" alt="" hidden> <strong data-auth-name></strong></p>
          <p class="hint" data-auth-channel></p>
          <p class="hint" data-auth-scopes></p>
          <p class="hint" data-auth-warning role="status"></p>
          <div class="action-row">
            <button type="button" data-auth-connect disabled>Conectar</button>
            <button class="secondary" type="button" data-auth-disconnect hidden>Desconectar</button>
            <button class="secondary" type="button" data-auth-cancel hidden>Cancelar</button>
          </div>
        </article>
        <article class="panel platform-card platform-youtube">
          <h2>YouTube Music</h2>
          <p id="music-connection-card" class="hint">Player fechado</p>
          <button class="secondary" type="button" id="music-connections-open">Abrir Músicas</button>
        </article>
      </div>
    </section>
    <section class="module-page" id="rewards-page" aria-labelledby="rewards-title" hidden>
      <div class="panel-heading">
        <h1 id="rewards-title">Resgates</h1>
        <div class="panel-heading">
          <button type="button" class="secondary" data-rewards-refresh>Atualizar lista</button>
          <button type="button" class="secondary" id="open-reward-monitor" aria-haspopup="dialog" aria-controls="reward-monitor">Monitor de eventos</button>
        </div>
      </div>
      <dialog class="overlay-dialog reward-monitor" id="reward-monitor" aria-labelledby="reward-monitor-title">
        <h2 id="reward-monitor-title">Monitor de resgates</h2>
        <p class="hint">Acompanhe os resgates da Kick e da Twitch que chegam enquanto o monitor está aberto.</p>
        <div class="reward-monitor-controls">
          <button type="button" class="secondary" data-monitor-source="kick"></button>
          <button type="button" class="secondary" data-monitor-source="twitch"></button>
        </div>
        <p class="hint">Os botões usam os canais configurados no chat. Na Twitch, a conta do canal precisa estar autorizada para resgates.</p>
        <div class="reward-monitor-controls">
          <label for="kick-redemptions-status">Estado na API da Kick</label>
          <select id="kick-redemptions-status">
            <option value="accepted">Aceitos</option>
            <option value="pending">Pendentes</option>
            <option value="rejected">Rejeitados</option>
          </select>
          <button type="button" class="secondary" id="inspect-kick-redemptions">Consultar API da Kick</button>
        </div>
        <ol id="reward-monitor-log" role="log" aria-label="Eventos de resgate"></ol>
        <form method="dialog">
          <div class="reward-monitor-controls">
            <button type="button" class="secondary" id="clear-reward-monitor">Limpar</button>
            <button type="submit" class="secondary" autofocus>Fechar</button>
          </div>
        </form>
      </dialog>
      <p class="hint" data-rewards-feedback role="status"></p>
      <div class="module-grid">
        <article class="panel" data-rewards-platform="twitch">
          <h2>Twitch</h2>
          <p class="hint" data-rewards-channel></p>
          <p class="hint" data-rewards-status role="status">Abra o módulo para carregar os dados do canal.</p>
          <ul class="rewards-list" data-rewards-list></ul>
        </article>
        <article class="panel" data-rewards-platform="kick">
          <h2>Kick</h2>
          <p class="hint" data-rewards-channel></p>
          <p class="hint" data-rewards-status role="status">Abra o módulo para carregar os dados do canal.</p>
          <ul class="rewards-list" data-rewards-list></ul>
        </article>
      </div>
    </section>
    <section class="module-page" id="settings-page" aria-labelledby="settings-title" hidden>
      <h1 id="settings-title">Configurações</h1>
      <div class="module-grid">
        <article class="panel" id="web-updates" aria-labelledby="web-updates-title" hidden>
          <h2 id="web-updates-title">Atualizações</h2>
          <label class="module-field" data-update-component-field hidden>
            Componente
            <select data-update-component>
              <option value="web">Interface Web</option>
              <option value="desktop">Aplicativo Desktop</option>
            </select>
          </label>
          <dl class="app-info-list">
            <dt>Instalada</dt><dd data-update-installed>—</dd>
            <dt>Disponível</dt><dd data-update-available>—</dd>
          </dl>
          <p class="hint" data-update-status role="status"></p>
          <p data-update-notes hidden></p>
          <label class="check-field" data-update-automatic-field>
            <input type="checkbox" data-update-automatic> Verificar ao abrir o Desktop
          </label>
          <div class="action-row">
            <button type="button" class="secondary" data-update-check>Verificar atualizações</button>
            <button type="button" data-update-download>Baixar</button>
            <button type="button" data-update-restart hidden>Reiniciar e aplicar</button>
            <button type="button" class="secondary" data-update-restore>Restaurar versão anterior</button>
          </div>
        </article>

        <article class="panel" id="diagnostics-panel" aria-labelledby="diagnostics-title" hidden>
          <h2 id="diagnostics-title">Diagnóstico</h2>
          <dl class="app-info-list">
            <dt>Desktop</dt><dd data-diagnostic-desktop>—</dd>
            <dt>Interface Web</dt><dd data-diagnostic-web>—</dd>
            <dt>Protocolo</dt><dd data-diagnostic-protocol>—</dd>
            <dt>Windows</dt><dd data-diagnostic-windows>—</dd>
            <dt>WebView2</dt><dd data-diagnostic-webview>—</dd>
            <dt>Tempo em execução</dt><dd data-diagnostic-uptime>—</dd>
            <dt>Memória do Desktop</dt><dd data-diagnostic-memory>—</dd>
            <dt>Twitch</dt><dd data-diagnostic-twitch>—</dd>
            <dt>Kick</dt><dd data-diagnostic-kick>—</dd>
            <dt>Servidor de overlays</dt><dd data-diagnostic-overlays>—</dd>
          </dl>
          <div class="action-row">
            <button type="button" class="secondary" data-diagnostic-logs>Abrir pasta de logs</button>
            <button type="button" data-diagnostic-export>Exportar diagnóstico</button>
          </div>
          <p class="hint" data-diagnostic-feedback role="status"></p>
        </article>
        <article class="panel" aria-labelledby="app-info-title">
          <h2 id="app-info-title">Informações do aplicativo</h2>
          <dl class="app-info-list">
            <dt>Ambiente</dt><dd id="app-environment">Web</dd>
            <dt>Versão Desktop</dt><dd id="app-version">—</dd>
            <dt>Versão Web</dt><dd id="app-web-version">—</dd>
            <dt>Desktop mínimo</dt><dd id="app-minimum-desktop">—</dd>
            <dt>Protocolo do Desktop</dt><dd id="app-protocol">—</dd>
            <dt>Protocolo exigido pela Web</dt><dd id="app-web-protocol">—</dd>
            <dt>Origem da interface Web</dt><dd id="app-web-origin">—</dd>
            <dt>Compatibilidade</dt><dd id="app-compatibility" role="status">Verificando…</dd>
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
