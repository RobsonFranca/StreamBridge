# StreamBridge

## Interface Web

`web/index.html` é a entrada da interface usada pelo site e pelo WebView2. Os arquivos ficam separados por área em `chat/`, `commands/`, `desktop/`, `layout/`, `music/`, `overlays/`, `styles/` e `twitch/`, dentro de `web/`.

O HTML do aviso no chat fica no bloco `#chat-window-alert` de `web/index.html`. Cores, borda, posição do card e animação ficam em `web/chat/alerts.css`. `web/chat/app.js` controla quando o aviso aparece e toca o som. Os controles de **Overlays** editam os templates das fontes de navegador usadas no OBS.
