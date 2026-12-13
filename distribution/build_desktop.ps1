[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Output,
    [Parameter(Mandatory)][string]$PublicKey,
    [Parameter(Mandatory)][string]$SigningKey,
    [string]$Vpk = 'vpk',
    [string]$SignParams,
    [string]$TestVersion,
    [switch]$LocalTest
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repo = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repo 'desktop/StreamBridge.Desktop.csproj'
$PublicKey = (Resolve-Path -LiteralPath $PublicKey).Path
$SigningKey = (Resolve-Path -LiteralPath $SigningKey).Path
$Output = [IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $Output) { throw 'Use a new output directory for every build.' }
if ($TestVersion -and !$LocalTest) { throw 'Version overrides are only for isolated local tests.' }

$version = (dotnet msbuild $project -getProperty:Version -nologo).Trim()
if ($TestVersion) { $version = $TestVersion }
if ($version -cnotmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)-beta\.(0|[1-9][0-9]*)$') {
    throw "Expected a beta version from the Desktop project. Received $version."
}
if ((& $Vpk -h | Out-String) -notmatch '1\.2\.161') { throw 'Use Velopack CLI 1.2.161.' }

$packageId = 'StreamBridgeDesktop'
$title = 'StreamBridge Desktop'
if ($LocalTest) {
    $packageId += 'Test'
    $title += ' - Teste local'
}
$stage = Join-Path ([IO.Path]::GetTempPath()) ('streambridge-publish-' + [guid]::NewGuid().ToString('N'))
try {
    dotnet publish $project -c Release -r win-x64 --self-contained -o $stage "-p:Version=$version" "-p:WebUpdatePublicKeyFile=$PublicKey"
    if ($LASTEXITCODE -ne 0) { throw 'Desktop publish failed.' }
    $parameters = @(
        'pack', '--packId', $packageId, '--packVersion', $version, '--packTitle', $title,
        '--packAuthors', 'StreamBridge', '--mainExe', 'StreamBridge.Desktop.exe',
        '--packDir', $stage, '--outputDir', $Output, '--runtime', 'win-x64', '--channel', 'desktop-beta',
        '--framework', 'webview2', '--delta', 'None', '--shortcuts', 'Desktop,StartMenuRoot',
        '--releaseNotes', (Join-Path $PSScriptRoot 'desktop-beta-notes.md')
    )
    if ($SignParams) { $parameters += @('--signParams', $SignParams) }
    & $Vpk @parameters
    if ($LASTEXITCODE -ne 0) { throw 'Velopack packaging failed.' }
    python -B (Join-Path $PSScriptRoot 'desktop_feed.py') sign $Output --public-key $PublicKey --private-key $SigningKey --package-id $packageId
    if ($LASTEXITCODE -ne 0) { throw 'Desktop feed validation or signature failed.' }
} finally {
    if (Test-Path -LiteralPath $stage) {
        $resolved = (Resolve-Path -LiteralPath $stage).Path
        $temp = (Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).Path
        if ((Split-Path -Parent $resolved).TrimEnd('\') -ne $temp.TrimEnd('\')) { throw 'Unexpected staging path.' }
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
