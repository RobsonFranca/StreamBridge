# Distribuição da interface Web do Desktop

O GitHub Pages continua publicando o chat através de `.github/workflows/deploy.yml`. O workflow `Web beta packages` valida pull requests e gera um artefato de teste assinado com chave descartável. Esse artefato serve para inspeção, sem integrar o canal beta.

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
