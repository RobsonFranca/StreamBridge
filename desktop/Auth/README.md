# Autenticação no Desktop

O login é opcional. O Desktop usa os identificadores e URLs públicos definidos em `OAuthConfiguration.cs` em Debug e Release. A configuração independe de `.env`, variáveis de ambiente e GitHub Secrets. O login do site continua independente.

## Cadastro e fluxo

- **Twitch** — aplicativo público com PKCE e retorno exato em `http://localhost:8766/auth/twitch/callback`. A troca e a renovação são diretas com a Twitch.
- **Kick** — retorno exato em `http://localhost:8766/auth/kick/callback`. O Worker e o cadastro na Kick devem usar o mesmo Client ID e endereço de retorno do Desktop. A credencial privada pertence exclusivamente ao Worker.
- O navegador padrão abre a autorização com PKCE S256. O listener aceita apenas loopback, confere host, porta, caminho e state e fecha ao receber o retorno, cancelar ou atingir três minutos.
- A Kick solicita `user:read` para o perfil, `channel:read` para o canal e `channel:rewards:read` para os resgates. A captura nativa de resgates da Twitch via EventSub continua como trabalho futuro.

## Contrato do Worker

O C# envia POST como `application/x-www-form-urlencoded` a `https://streambridge-auth.robsonfmachado8.workers.dev/token`. O backend adiciona os dados do aplicativo. Não registre corpos de requisição, respostas de autenticação ou URLs de callback.

| Operação | Campos enviados |
|---|---|
| Autorizar | `grant_type=authorization_code`, `code`, `code_verifier` |
| Renovar | `grant_type=refresh_token`, `refresh_token` |

O limite informado é de **20 requisições por IP em 60 segundos**. O bloqueio real HTTP 429 ainda não foi comprovado. O cliente respeita `Retry-After` como data ou intervalo e aguarda um minuto se ausente ou vencido. A espera vale no processo atual. Erros 500, 502, 503 e falhas de rede preservam a sessão. Um 400 ou 401 do Worker durante a renovação exige reconexão.

## Sessões

A ponte expõe estado, permissões e perfil. O C# mantém os tokens sob DPAPI do usuário atual do Windows. Uma renovação bem-sucedida substitui o refresh token quando há um novo. A gravação usa arquivo temporário e substituição atômica. Manutenção e logout compartilham um bloqueio por provedor.

**Desconectar a Kick** remove a sessão local. A autorização na plataforma pode continuar ativa. A revogação remota exigirá suporte futuro do backend ao [endpoint de revogação da Kick](https://docs.kick.com/getting-started/generating-tokens-oauth2-flow). A Twitch mantém a revogação existente.

## Validação

Na raiz do projeto, em um Windows com SDK .NET 10, perfil normal e porta 8766 livre, execute os testes com tokens fictícios. A pasta publicada também é verificada pelo teste.

```powershell
dotnet publish desktop/StreamBridge.Desktop.csproj -c Release -r win-x64 --self-contained -o test-output/standalone
dotnet run --project desktop/tests -c Release -- --oauth test-output/standalone
```

Para validar com uma conta real, abra `StreamBridge.Desktop.exe`, entre em **Conexões → Kick → Conectar** e autorize no navegador. Confira o nome, canal e permissões. Feche e reabra o app para verificar a restauração. Deixe o app aberto até o vencimento inicial para avaliar a renovação automática. Desconecte e reinicie para conferir que a sessão não voltou. Se o navegador não abrir, verifique a mensagem na tela, o navegador padrão e a disponibilidade da porta 8766.
