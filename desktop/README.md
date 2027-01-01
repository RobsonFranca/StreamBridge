# StreamBridge para Windows

[Login opcional da Kick e Twitch, sessões e testes](Auth/README.md)

## Versionamento da beta

- **Desktop**. Altere `<Version>` em `desktop/StreamBridge.Desktop.csproj`. O método `app.getInfo` lê a versão informacional do executável.
- **Web**. Altere `version` em `web/version.json`. O mesmo arquivo declara `minimumDesktopVersion` e `protocolVersion`, e acompanha a pasta publicada no site e os arquivos locais do Desktop.
- **Protocolo**. A versão atual é 1. Altere `ProtocolVersion` em `desktop/Bridge/AppInfoHandler.cs` e a exigência em `web/version.json` após uma mudança incompatível no contrato da ponte. Atualize as duas implementações e os testes junto com a mudança.

Em **Configurações → Informações do aplicativo**, o Desktop mostra as duas versões, os protocolos e o resultado da verificação. A ponte só libera os métodos após validar os metadados e confirmar um Desktop compatível. A versão Web independente continua utilizável sem a ponte.

A partir da raiz do repositório, execute `node --test desktop/tests/web-version.test.cjs` para validar o versionamento e `dotnet build desktop/StreamBridge.Desktop.csproj -c Release` para compilar o Desktop.

## YouTube Music

1. Abra **Músicas → Abrir player**. A página original do YouTube Music roda em um WebView2 próprio e só é carregada quando você pede.
2. Pesquise e comece a ouvir pelo player original. Os controles do StreamBridge ficam disponíveis conforme o site informa as operações para a faixa atual.
3. Em **Mini player no chat**, escolha **Compacto** ou **Oculto**. O mini player fica abaixo das mensagens. Quando oculto, **Mostrar mini player** no Chat o reexibe. A divisória permite ajustar a largura do painel lateral.

O perfil do site fica em `%LOCALAPPDATA%/StreamBridge/YouTubeMusic/`. A playlist selecionada e as preferências de layout ficam em `music-settings.v1.json`. A autenticação, quando permitida pelo Google, ocorre na própria página do serviço. Se o Google bloquear o navegador incorporado, **Entrar pelo navegador** abre o login oficial do Google no navegador padrão e volta ao YouTube Music. Cada perfil guarda a própria sessão entre aberturas, enquanto a sessão continuar válida. Coloque uma faixa para tocar no player original caso a política de reprodução exija um clique.

O provedor lê a Media Session API, o elemento de mídia ativo e os seletores de apoio centralizados em `desktop/Music/youtube-music.js`. Informações e controles dependem da página e da faixa. Quando disponíveis, o estado traz título, artista, álbum, capa, ID/URL da faixa, duração, progresso, volume, mudo, pausa e playlists. As ações de próximo e anterior usam os controles da fila original quando habilitados.

A ponte desktop expõe `music.initialize`, `music.getState`, `music.getCapabilities`, `music.play`, `music.pause`, `music.togglePlayback`, `music.next`, `music.previous`, `music.seek`, `music.setVolume`, `music.setMuted`, `music.getOpenedPlaylist`, `music.getSelectedPlaylist`, `music.selectPlaylist`, `music.clearSelectedPlaylist`, `music.getPreferences`, `music.setPreferences`, `music.navigate`, `music.reload` e `music.openInBrowser`. A interface posiciona a segunda WebView com `music.setBounds`.

O `MusicService` concentra o estado e publica `music.stateChanged`, `music.trackChanged`, `music.playbackChanged`, `music.playlistChanged`, `music.connectionChanged` e `music.error`. A área de música e o mini player usam o mesmo serviço. Um futuro overlay de música poderá consumir esse estado normalizado.

## Pedidos musicais no Desktop

1. Em **Músicas → Pedidos musicais**, inicie uma sessão para começar a receber pedidos da Twitch e da Kick. Se o nome ficar em branco, a sessão usa a data atual. A aprovação é manual por padrão.
2. Envie `!addmusic https://youtu.be/CJeGZaKESQs` pela Twitch ou Kick ou cole um link na aba **Fila**. Links de vídeo do YouTube e do YouTube Music são normalizados pelo ID. Parâmetros de playlist são descartados.
3. Revise os pedidos em **Aprovação**. A consulta pública oEmbed preenche título, canal e capa quando disponíveis. Duração e artista ficam por conta do player. Se configurou uma duração máxima, confira a faixa e informe a duração em segundos ao aprovar.
4. Com **Intercalar pedidos com a fila original**, um pedido aprovado pode começar quando o player estiver vazio ou ao terminar a faixa principal. **Reproduzir agora** abre o pedido imediatamente. **Próxima na fila** move o pedido para a primeira posição.
5. O pedido abre em uma aba temporária visível no topo de **Músicas**, enquanto a aba original fica pausada. Quando o pedido termina, você clica no **×** da aba ou escolhe **Voltar ao player principal**, a aba temporária fecha e a original retoma se estava tocando. Se o navegador pedir interação no modo automático, o pedido volta à fila. Use **Reproduzir agora** e dê play no YouTube Music se ele pedir um clique.
6. Em **Histórico da sessão**, selecione a sessão para filtrar os dados das faixas e dos solicitantes, ver as estatísticas ou excluir uma sessão encerrada. **Bloqueados** afeta exclusivamente os pedidos. Depois de uma interrupção, escolha **Recuperar sessão anterior** ou inicie uma nova sessão vazia. Pedidos recuperados aguardam ação da streamer.

No modo intercalado, **Próximo** no player principal abre o próximo pedido aprovado. **Próximo** no pedido volta à fila principal. Logo depois de voltar, **Anterior** permite revisitar o pedido, e o próximo retorno preserva a mesma faixa da fila principal. Use os botões do StreamBridge no menu **Músicas** ou no mini player para navegar pelo ciclo.

Desmarque **Intercalar pedidos com a fila original** para operar em modo manual. O StreamBridge registra o início do pedido quando confirma o ID e o avanço da reprodução e usa o evento de término da mídia para concluí-lo. As preferências, sessões, fila, histórico e bloqueios ficam no arquivo `music-requests.v1.json` dentro de `%LOCALAPPDATA%/StreamBridge`.

### Comandos da live

| Comando | Permissão inicial |
| --- | --- |
| `!addmusic [link]`, `!music` | Todos |

Em **Comandos**, abra **Configurações e permissões** no cartão para ajustar aliases, cooldown, funções e IDs autorizados. Os resultados aparecem na interface privada. Os demais comandos musicais do chat ficam suspensos até a integração com um bot. A fila e a reprodução podem ser gerenciadas pelos controles do Desktop.

### Overlay musical no OBS

Em **Overlays → Player**, selecione **Padrão do sistema**, copie a URL e cole em uma **Fonte de navegador** no OBS. Na porta padrão, a URL é `http://127.0.0.1:8765/overlays/music`. Cada cópia tem URL própria em `/overlays/music/{id}`. Use **Testar player** para simular a faixa, a posição, a fila e os solicitantes. Para editar, duplique o padrão e abra **Editar** na cópia.

Os cartões das abas **Chat** e **Player** mostram uma prévia do template salvo com exemplos. Cada cartão tem sua URL e os atalhos para copiar, editar e abrir no navegador. Use **⋯** para duplicar ou, em uma cópia, renomear, exportar e excluir.

Em **Configurações globais da categoria** ou nas configurações da cópia, ajuste **Segundos visível por música** e **Animação de entrada**. Use 0 para deixar o tempo ilimitado. Com um tempo definido, `!music` mostra de novo a faixa atual por esse período. **Simular !music** permite testar esse comportamento na prévia.

Duplique o padrão ou crie um novo projeto. Os ZIPs de música usam `layout.html`, `style.css`, `config.json` e assets opcionais em `assets/`. Use HTML5, condições `{{#if hasTrack}}…{{/if}}` e tokens como `{{title}}`. Para a capa, use `src="{{artworkUrl}}"`. Para a barra, use `style="width: {{progress}}%"`. O motor vincula `position`, `positionMs` e `progress` aos nós existentes entre mensagens do WebSocket.

| Grupo | Variáveis |
| --- | --- |
| Faixa | `title`, `artist`, `album`, `artworkUrl`, `trackId`, `trackUrl`, `provider`, `providerIcon` |
| Reprodução | `hasTrack`, `isPlaying`, `isPaused`, `isBuffering`, `duration`, `durationMs`, `position`, `positionMs`, `progress`, `volume`, `isMuted` |
| Origem | `isRequested`, `isPlaylistTrack`, `isManualTrack`, `playlistName`, `requestedBy`, `requestedPlatform`, `requestedPlatformIcon` |
| Fila | `queueCount`, `pendingApprovalCount`, `nextTitle`, `nextArtist`, `nextArtworkUrl`, `nextRequestedBy`, `nextRequestedPlatform`, `hasNextTrack` |
| Sessão | `sessionActive`, `sessionName`, `requestsEnabled`, `playbackMode` |
| Visibilidade | `showArtwork`, `showArtist`, `showAlbum`, `showProgress`, `showDuration`, `showRequester`, `showPlatform`, `showQueue`, `showNext`, `showPlayback`, `showIdle`, `transparent` |

O servidor local transmite um snapshot público imediatamente ao conectar. O progresso é calculado no navegador entre snapshots e congela quando a conexão cai. As preferências globais da categoria são armazenadas em `overlay-music-settings.v1.json`. Templates e assets ficam no diretório `overlays/music` do perfil e são publicados ao salvar. A interface de administração usa a ponte nativa do Desktop.

Para rodar os testes de pedidos, persistência, templates e conexões WebSocket com provedor simulado, execute `dotnet run --project desktop/tests/StreamBridge.Music.Tests.csproj` a partir da raiz do StreamBridge.

## Overlay de chat no OBS

1. Abra o StreamBridge Desktop e vá para **Overlays → Overlay de chat**.
2. No OBS, adicione uma fonte **Navegador** e cole a URL do painel. A porta padrão é `http://127.0.0.1:8765/overlays/chat`.
3. Ajuste a largura e a altura da fonte para o espaço da sua cena. Use **Enviar teste** para conferir as duas plataformas e depois conecte seus canais em **Chat**.

Em **Configurações globais do chat**, ajuste plataformas, identificação, badges, transparência, permanência, limite e filtros. Clique em **Aplicar configurações** para atualizar as fontes conectadas. Permanência igual a zero mantém as mensagens até atingirem o limite. Ao mudar a porta, troque a URL da fonte no OBS. O tamanho de fonte já salvo para o overlay padrão foi preservado. Nos personalizados, a tipografia vem do CSS.

O endereço funciona no mesmo computador do StreamBridge. O overlay recebe as próximas mensagens enquanto o desktop está em execução, com reconexão automática se o servidor reiniciar na mesma porta. Os badges usam a imagem enviada pela plataforma quando disponível. Para os IDs mais comuns da Twitch, o overlay usa a imagem padrão correspondente. Os demais têm um símbolo com o nome na dica.

Com o login da Twitch ativo no desktop, o StreamBridge também consulta as imagens de badges oficiais, incluindo as personalizadas do canal. A consulta reaproveita o login existente e não pede permissões adicionais.

Para uso sem login, o overlay carrega uma versão local do catálogo global da Twitch, em `Overlays/chat/twitch-badges.json`. Ele combina o tipo e a versão que chegam no chat, como `blue-creeper-boss/1`, e busca a imagem direto no CDN da Twitch. A data e a origem da cópia constam no arquivo. Badges lançados depois dessa cópia podem exigir o login ou uma atualização do catálogo.

### Overlays personalizados

1. No menu **Overlays → Chat**, escolha **Novo do padrão** ou **Duplicar**. O padrão do sistema está protegido e mantém a URL antiga.
2. Selecione o novo overlay e clique em **Editar**. Mude os arquivos, experimente a prévia com mensagens simuladas e clique em **Salvar** quando estiver pronto. Modificações do rascunho aparecem só na prévia.
3. Use **Copiar URL** e cole o endereço em uma fonte Navegador no OBS. O ID na URL permanece após renomear ou salvar o overlay.

Na aba **Configurações**, marque **Sobrescrever padrão global** só para o que deve ser diferente neste overlay. Os filtros de bot, comando e usuário ignorado têm prioridade. Na lista de ignorados, use `twitch:123` ou `kick:usuario`, separados por vírgula. A identificação de bot e funções depende dos dados recebidos no chat.

A aba **Assets** aceita imagens PNG, JPEG, WebP, GIF, AVIF e SVG, fontes WOFF, WOFF2, TTF e OTF e folhas CSS. Um ZIP pode organizar os arquivos em subpastas de `assets/`, por exemplo `assets/images/logo.svg` e `assets/css/tema.css`. Cada arquivo tem até 2 MB, e o pacote comporta até 64 arquivos e 12 MB de recursos. **Exportar ZIP** mantém os arquivos e os ajustes portáteis. A lista de usuários ignorados fica no computador de origem. **Importar ZIP** cria um novo ID.

Os arquivos ficam em `%LOCALAPPDATA%/StreamBridge/overlays/chat/<id>/`. O arquivo `current` aponta para a geração ativa, que contém `config.json`, `layout.html`, `message.html`, `style.css` e `assets/`. A ponte grava e valida uma geração completa antes de torná-la ativa.

### Sintaxe de templates

O layout aceita fragmentos HTML com tags fechadas, como `<img />`, e exige exatamente um `id="messages"`. No estilo, use seletores CSS, animações e assets locais. Os elementos do template podem ter fundo próprio, e a configuração de transparência controla o fundo base. Scripts, atributos de evento, URLs externas, `@import` e iframes são bloqueados.

Ao colar CSS com uma importação do Google Fonts, o editor avisa e remove essa linha ao salvar. As declarações de `font-family` são preservadas. Para usar a mesma fonte no OBS, importe o arquivo em **Assets** e aponte o `@font-face` para o caminho local.

O HTML pode usar estilos inline, por exemplo `<span style="font-weight: 700">…</span>`. No template de mensagem, `style="color: {{userColor}}"` também é aceito. URLs em estilos inline podem apontar para recursos locais ou Data URIs permitidas.

| Variáveis | Conteúdo |
| --- | --- |
| `username`, `userId`, `userColor` | Nome, ID e cor. Use `var(--user-color)` no CSS. |
| `message`, `messageText`, `messageId` | Mensagem com emotes, texto puro e ID do evento. |
| `platform`, `platformIcon`, `badges`, `reply` | Plataforma, identificação visual, badges e resposta. |
| `timestamp`, `roles` | Horário formatado e funções disponíveis. |
| `isBroadcaster`, `isModerator`, `isSubscriber`, `isVip`, `isFounder`, `isOg` | Funções confirmadas para condições. |

Use `{{username}}` para inserir um texto e `{{#if isModerator}}…{{/if}}` para um bloco condicional. Fragmentos como `{{message}}` e `{{badges}}` entram no conteúdo da tag. Campos como `{{platform}}` podem formar classes CSS. O editor integrado tem numeração de linhas, realce de sintaxe e os atalhos Tab, Shift+Tab e Ctrl+S.

O aplicativo usa C# com Windows Forms e WebView2. A compilação inclui a interface de `web/` e as integrações de `shared/`. Os canais e avisos ficam no perfil local do aplicativo.

Com o SDK do .NET 10 e o Microsoft Edge WebView2 Runtime instalados, execute na pasta `StreamBridge`.

```powershell
dotnet run --project desktop/StreamBridge.Desktop.csproj
```

Para usar os resgates de pontos no desktop, adicione `http://localhost:17653/twitch/callback` às URLs de redirecionamento do app **Public** cujo Client ID está em `web/index.html`. A autorização abre no navegador padrão e retorna ao aplicativo. O chat funciona sem login.

Para atualizar a interface de uma instalação sem recompilar o executável, baixe as pastas `web/` e `shared/` do repositório no GitHub. Com o aplicativo fechado, copie essas pastas para `assets/`, ao lado de `StreamBridge.Desktop.exe`, mantendo a estrutura `assets/web/index.html` e `assets/shared/`. Use os arquivos do repositório porque a publicação do GitHub Pages tem uma estrutura de pastas diferente.

## Comunicação com o WebView2

Em **Configurações**, use **Testar comunicação** para chamar `app.ping`. O cartão mostra o ambiente, a versão do executável, a versão do protocolo e o estado da comunicação.

```javascript
const unsubscribe = StreamBridge.on("app.ready", (info) => console.log(info.version));
const info = await StreamBridge.ready();
if (info && StreamBridge.hasCapability("app.ping")) {
  const result = await StreamBridge.invoke("app.ping", {}, { timeoutMs: 2000 });
  console.log(result.pong);
}
unsubscribe();
```

`app.ready` é um evento de carregamento. Use `ready()` para consultar o estado também depois que o evento já tiver sido emitido. No navegador, `ready()` resolve com `null` e `invoke()` rejeita com `DESKTOP_UNAVAILABLE`. No desktop, o timeout padrão é de cinco segundos por chamada e pode ser ajustado em `invoke`. Uma chamada expirada é descartada no JavaScript. A expiração não cancela o trabalho já iniciado no C#.

Os métodos nativos precisam ser registrados em `BridgeMethodRegistry` e validar seus próprios parâmetros. A versão do protocolo é negociada em `app.getInfo`, e a lista de capacidades inclui os métodos registrados naquela compilação. `example.echo` está disponível em Debug para diagnóstico.
