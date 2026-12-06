# Downloads the MP4 (H.264/AAC) CEF that github.com/hexiono/corion-cef built, checks its SHA-256,
# and unpacks it where Corion.csproj looks for it (CorionCodecCefDir). The next build then uses it.
# Usage: tools\get-mp4-cef.ps1            (the last successful "Build CEF" run)
#        tools\get-mp4-cef.ps1 -RunId 123 (a given run)
param([string]$RunId)
$ErrorActionPreference = 'Stop'
$repo = 'hexiono/corion-cef'
$version = '156.0.30+g6028375+chromium-156.0.8078.96'
$name = "cef_binary_${version}_windows64_minimal"
$codecs = Join-Path $env:LOCALAPPDATA 'CorionDev\cef\codecs'

if (-not $RunId) {
    $RunId = gh run list -R $repo --workflow build.yml --status success -L 1 --json databaseId --jq '.[0].databaseId'
    if (-not $RunId) { throw "No successful Build CEF run in $repo yet." }
}
$tmp = Join-Path $env:TEMP "corion-cef-$RunId"
Remove-Item -Recurse -Force $tmp -ErrorAction SilentlyContinue
gh run download $RunId -R $repo -n cef-distrib-windows64 -D $tmp
if ($LASTEXITCODE) { throw "Download of run $RunId failed." }

$archive = Get-ChildItem $tmp -Recurse -Filter "$name.tar.bz2" | Select-Object -First 1
if (-not $archive) { throw "Run $RunId has no $name.tar.bz2." }
$expected = ((Get-Content "$($archive.FullName).sha256" -Raw) -split '\s+')[0].ToLower()
$actual = (Get-FileHash $archive.FullName -Algorithm SHA256).Hash.ToLower()
if ($expected -ne $actual) { throw "SHA-256 mismatch: $actual, expected $expected." }

New-Item -ItemType Directory -Force $codecs | Out-Null
Remove-Item -Recurse -Force (Join-Path $codecs $name) -ErrorAction SilentlyContinue
tar -xjf $archive.FullName -C $codecs
if ($LASTEXITCODE) { throw "Unpacking failed." }
Remove-Item -Recurse -Force $tmp
Write-Host "MP4 CEF ready in $(Join-Path $codecs $name). Build Corion to use it."
