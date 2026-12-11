# StreamBridge para Windows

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
