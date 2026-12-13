# Distribuição da interface Web do Desktop

O GitHub Pages continua publicando o chat através de `.github/workflows/deploy.yml`. O workflow `Web beta packages` valida pull requests e gera um pacote temporário com uma chave descartável no runner. O workflow descarta esse pacote ao concluir a verificação.

## Gerar e verificar localmente

Use Python 3.9 ou superior e OpenSSL. No Windows, o script também procura o OpenSSL do Git for Windows quando não o encontra no PATH. Guarde as chaves fora do checkout. Os comandos abaixo usam PowerShell e pressupõem a execução a partir da raiz do projeto.

```powershell
$keyDir = Join-Path $env:TEMP ('streambridge-signing-' + [guid]::NewGuid())
New-Item -ItemType Directory $keyDir | Out-Null
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:3072 -out "$keyDir/private.pem"
openssl pkey -in "$keyDir/private.pem" -pubout -out "$keyDir/public.pem"
$output = Join-Path $keyDir 'updates'
python distribution/web_package.py build $output --repository RobsonFranca/StreamBridge --private-key "$keyDir/private.pem" --public-key "$keyDir/public.pem"
python distribution/web_package.py verify $output --public-key "$keyDir/public.pem"
python -B -m unittest discover -s distribution
```

Para executar os comandos de geração com o OpenSSL do Git for Windows, substitua `openssl` por `& 'C:/Program Files/Git/usr/bin/openssl.exe'`. Use chaves descartáveis em testes e mantenha a chave oficial em armazenamento protegido.

O ZIP contém apenas os arquivos aprovados em `web-files.txt`. Atualize essa lista ao adicionar recursos necessários à interface. WebView2 monta o diretório `assets` e resolve `web/index.html` e `../shared/` dentro dele. `desktop/Overlays/chat` e `desktop/Music/youtube-music.js` são recursos do executável e continuam sendo fornecidos pelo Desktop. As entradas do ZIP têm ordem, permissões e datas fixas, e arquivos de texto são normalizados para LF. O ZIP usa o modo armazenado para manter os bytes reproduzíveis entre plataformas.

A versão, o mínimo Desktop e o protocolo vêm de `web/version.json`. Atualize as notas em `web-beta-notes.md` a cada versão. `publishedAt` é a data UTC da geração assinada. Uma segunda geração no mesmo destino preserva o manifesto existente se os demais campos coincidirem. Alterações de conteúdo ou metadados exigem outra versão e outro destino.

## Assinatura

`manifest.sig` contém a assinatura binária RSA PKCS#1 v1.5 com SHA-256 dos bytes exatos do `manifest.json`. O manifesto assinado inclui o SHA-256 e o tamanho em bytes do ZIP. No futuro, o Desktop deve usar uma chave pública confiável embutida na distribuição, importar seu PEM com `RSA.ImportFromPem` e verificar os bytes com `RSA.VerifyData`, `HashAlgorithmName.SHA256` e `RSASignaturePadding.Pkcs1`. Em seguida, deve validar os campos do manifesto e verificar tamanho e hash antes de extrair. O par `schemaVersion` e `component` descreve o formato e permite adicionar um componente Desktop no futuro.

## Configurar o GitHub

Crie o ambiente `web-beta` e restrinja o deploy à branch `main`. Configure nele o secret `WEB_UPDATE_SIGNING_PRIVATE_KEY` com o PEM privado completo e a variável `WEB_UPDATE_SIGNING_PUBLIC_KEY` com o PEM público completo. Quando disponível, exija revisão no ambiente e habilite [releases imutáveis](https://docs.github.com/en/repositories/releasing-projects-on-github/managing-releases-in-a-repository/preventing-changes-to-releases) para proteger os assets após publicação.

A publicação exige um despacho manual em `main` com `publish` habilitado. Cada beta recebe uma pré-release `web-<versão>` com os três arquivos de `updates/`. O workflow verifica o conteúdo após o upload para o rascunho e só então publica. Quando a versão já existe, compara o manifesto autenticado e o ZIP com o candidato. Se houver divergência ou um rascunho anterior, encerra com erro e preserva os arquivos remotos. Rascunhos de tentativas interrompidas exigem revisão antes de uma nova tentativa.

Para descobrir as versões, o futuro Desktop pode consultar a [lista de releases](https://docs.github.com/en/rest/releases/releases#list-releases), selecionar pré-releases com tag `web-` e verificar os manifestos antes de comparar versões. Cada versão mantém sua URL e seus arquivos. O acesso aos assets segue a visibilidade do repositório. Um canal para usuários sem autenticação exige assets publicamente acessíveis.

## Atualizador no Desktop

Em **Configurações → Atualizações da interface**, use **Verificar atualizações** e **Baixar**. O download valida e prepara a nova interface em segundo plano. Use **Reiniciar e aplicar** quando puder interromper o chat, ou feche e abra o aplicativo na próxima vez. **Restaurar versão anterior** também prepara uma mudança para a próxima abertura. **Verificar ao abrir o Desktop** consulta o canal beta uma vez por sessão, sem baixar ou aplicar automaticamente.

O Desktop consulta as pré-releases públicas de `RobsonFranca/StreamBridge` sem autenticação. Ele escolhe a versão Web mais recente que seja mais nova que a instalada e compatível com a versão e o protocolo do Desktop. A chave pública vem do executável, e o manifesto baixado precisa ser validado antes de o aplicativo usar a URL, o hash e o tamanho do pacote.

O armazenamento `%LOCALAPPDATA%/StreamBridge/web-updates` guarda os pares `web/` e `shared/`, o pacote assinado e o estado da atualização. O WebView2 mantém a origem anterior para preservar o armazenamento do navegador. Na primeira abertura com uma atualização, a interface comunica sua versão pela ponte depois de carregar o layout Desktop. Se a inicialização falhar, o aplicativo tenta a versão confirmada anterior. A interface original incluída no Desktop é a recuperação quando nenhuma versão local é válida.

### Incorporar a chave oficial

Use o mesmo PEM **público** configurado em `WEB_UPDATE_SIGNING_PUBLIC_KEY`. A build incorpora esse arquivo como recurso do executável. Abra o PowerShell na raiz do projeto e ajuste o caminho.

```powershell
dotnet build desktop/StreamBridge.Desktop.csproj -p:WebUpdatePublicKeyFile=C:/chaves/streambridge-public.pem
```

Uma build sem essa propriedade mantém o aplicativo utilizável e desabilita consultas e downloads de atualizações. Chaves descartáveis servem apenas para builds de teste isoladas. Use a chave oficial para todo build de distribuição.

Para rodar somente os testes do atualizador com servidor local, execute:

```powershell
dotnet run --project desktop/tests/StreamBridge.Music.Tests.csproj -- --web-updates
```

## Instalador e atualização do Desktop

O Velopack 1.2.161 gera um instalador por usuário para Windows x64, com atalhos no Desktop e no Menu Iniciar e desinstalação em **Aplicativos instalados**. Os binários ficam em `%LOCALAPPDATA%/StreamBridgeDesktop`; os dados continuam em `%LOCALAPPDATA%/StreamBridge`. O build inclui os runtimes do .NET e do ASP.NET Core. Se necessário, o instalador baixa o WebView2 Evergreen, o que requer conexão nessa primeira instalação.

Na seção **Configurações → Atualizações**, escolha **Aplicativo Desktop** ou **Interface Web**. O Desktop consulta as pré-releases públicas `desktop-<versão>` do canal Velopack `desktop-beta`. Depois de **Baixar**, a atualização aguarda **Reiniciar e aplicar**. Fechar o programa ou iniciá-lo novamente, por si só, não aplica um pacote Desktop. A interface Web continua usando suas próprias pré-releases, validação de compatibilidade e recuperação.

O feed `releases.desktop-beta.json` tem assinatura RSA PKCS#1 v1.5/SHA-256 com a chave de distribuição existente. Ele autentica a identidade, a versão, o tamanho e o SHA-256 do pacote completo. O cliente verifica o feed antes do download e confere novamente o pacote local antes de pedir a aplicação ao Velopack.

### Gerar a beta Windows x64

Use .NET 10 SDK, Python, OpenSSL e PowerShell. A versão do instalador vem de `desktop/StreamBridge.Desktop.csproj`. Aponte os parâmetros para o par oficial, mantido fora do repositório. Só o PEM público entra no executável.

```powershell
dotnet tool install --global vpk --version 1.2.161
./distribution/build_desktop.ps1 -Output ./desktop-release -PublicKey C:/chaves/streambridge-public.pem -SigningKey C:/chaves/streambridge-private.pem
```

O workflow manual **Desktop beta packages** roda em `main`. Ele usa o ambiente `web-beta`, o secret `WEB_UPDATE_SIGNING_PRIVATE_KEY` e a variável `WEB_UPDATE_SIGNING_PUBLIC_KEY`. Com `publish` desativado, gera apenas o artefato do Actions. Com `publish` ativado, verifica os arquivos de um rascunho e publica uma pré-release exclusiva para a versão. Execuções que encontram um rascunho ou uma versão existente encerram sem sobrescrever os assets.

### Authenticode e SmartScreen

A assinatura RSA do feed é verificada pelo StreamBridge. Para assinar o instalador e os executáveis para o Windows, use um certificado de assinatura de código e passe os parâmetros do SignTool via `-SignParams` ao script. Builds sem Authenticode podem mostrar um aviso do SmartScreen. A assinatura de código também está sujeita à reputação do editor e às políticas do Windows. [Assinatura de código no Velopack](https://docs.velopack.io/packaging/signing)

## Diagnóstico da beta

Em **Configurações → Diagnóstico**, confira as versões, o tempo de execução, a memória aproximada do processo Desktop e os estados do chat e dos overlays. **Abrir pasta de logs** abre `%LOCALAPPDATA%/StreamBridge/logs`. **Exportar diagnóstico** salva um ZIP no local escolhido, com um resumo técnico e os registros sanitizados.

Os logs usam data e horário UTC, nível, módulo e código de evento. São mantidos até cinco arquivos de 5 MB, com supressão de eventos repetidos. As entradas não incluem textos de exceção, conteúdo de chat, URLs, dados de pedidos musicais ou credenciais. A exportação filtra novamente cada linha e não é enviada automaticamente.

Para validar geração, rotação e sanitização sem executar as outras suítes:

```powershell
dotnet run --project desktop/tests/StreamBridge.Music.Tests.csproj -- --diagnostics
```
