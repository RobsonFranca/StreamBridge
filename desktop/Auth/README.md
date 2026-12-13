# Autenticação no Desktop

Para desenvolvimento, use o `.env` na raiz deste repositório. Copie os nomes e as URLs de exemplo de `.env.example` se ainda não tiver o arquivo. O Desktop lê o arquivo quando é executado a partir da árvore do projeto e guarda as sessões cifradas por DPAPI no perfil do usuário Windows.

Na Twitch, cadastre o aplicativo como **Público** e registre exatamente a URL de retorno de `TWITCH_REDIRECT_URI`. O Client ID público do chat Web continua no HTML. Se o mesmo aplicativo também atende ao site público, preserve o Client ID e as URLs de retorno desse site. O Desktop pode receber o Client ID e a URL por variáveis de ambiente do processo.

Na Kick, registre a URL de `KICK_REDIRECT_URI` e habilite os quatro escopos de leitura e inscrição solicitados pelo módulo. Use a credencial privada somente no `.env` local de desenvolvimento. O arquivo e a credencial ficam fora dos pacotes, e a configuração da Kick em instalações distribuídas permanece para uma etapa futura.

Para validar com uma conta real, abra **Conexões**, clique em **Conectar**, autorize no navegador e confira o nome, canal e permissões. Feche e reabra o Desktop para conferir a restauração. Use **Desconectar** para remover a sessão e solicitar a revogação.

O login nativo da Twitch conserva os tokens em C#. A captura de resgates via EventSub para essa sessão requer a integração nativa futura. O login do chat Web continua disponível em seu próprio ambiente.
