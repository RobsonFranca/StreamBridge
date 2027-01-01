## StreamBridge Desktop 0.1.0-beta.3

- Conecte a Kick e a Twitch pelo navegador padrão do Windows em uma instalação nova, sem configurar arquivos locais.
- O login da Kick usa PKCE e o serviço de autenticação do StreamBridge para trocar e renovar tokens. A Twitch continua com login direto.
- O Windows protege as sessões salvas. Falhas temporárias preservam a sessão e o aplicativo respeita o tempo de espera informado pelo serviço.
- Em **Conexões**, confira as permissões concedidas e as que faltam. Desconectar a Kick remove a sessão deste computador. A autorização na plataforma pode continuar ativa.
