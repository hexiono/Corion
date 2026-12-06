#Requires -Version 5.1
# Corion Setup: wraps the Corion Setup screens (this folder) around the NSIS engine that
# tools\build-installer.ps1 made. Run that first (build-installer.bat), then this. With no arguments it takes
# the version and release name from Corion.csproj and makes the normal Corion setup.
# Output: setup\dist\Corion-<version>-win-x64-setup.exe (+ .sha256). Publishes nothing.
param(
    [string]$CorionRepo = (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)),
    [string]$Version = '',
    # Tester edition (installs as its own app, e.g. Early); empty = the real Corion.
    [string]$Edition = '',
    [string]$ReleaseName = '',
    # Shown name when it differs from the install id: -Edition Early -EditionLabel Beta = "Corion Beta" over Corion Early.
    [string]$EditionLabel = '',
    # ProductName of the setup file; empty = the app name.
    [string]$SetupProductName = ''
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = [xml][IO.File]::ReadAllText((Join-Path $CorionRepo 'Corion.csproj'))
if (-not $Version) { $Version = $project.SelectSingleNode('/Project/PropertyGroup/Version').InnerText }
if (-not $ReleaseName) { $ReleaseName = $project.SelectSingleNode('/Project/PropertyGroup/ReleaseName').InnerText }
$generated = Join-Path $CorionRepo 'obj\installer'
$engine = Join-Path $generated "engine\Corion-$Version-win-x64-engine.exe"
foreach ($path in @($engine, (Join-Path $generated 'payload-files.json'))) {
    if (-not (Test-Path -LiteralPath $path)) { throw "Missing $path. Run the Corion build-installer.ps1 for $Version first." }
}
$manifest = Get-Content -LiteralPath (Join-Path $generated 'payload-files.json') -Raw | ConvertFrom-Json
$label = if ($EditionLabel) { $EditionLabel } else { $Edition }
$appId = "Corion$Edition"; $appName = if ($label) { "Corion $label" } else { "Corion" } # no edition = the real Corion (5.0 "The new age")
if ($manifest.appId -ne $appId) { throw "The engine in $generated was built for '$($manifest.appId)', not '$appId'." }

$dn = Join-Path $env:LOCALAPPDATA 'CorionDev\dotnet'
if (Test-Path (Join-Path $dn 'dotnet.exe')) { $env:DOTNET_ROOT = $dn; $env:PATH = "$dn;$env:PATH"; $env:DOTNET_MULTILEVEL_LOOKUP = '0' }
$out = Join-Path $root 'obj\early-out'
& dotnet.exe build (Join-Path $root 'src\CorionSetup.csproj') -c Early -nologo -v minimal -o $out `
    "-p:CorionVersion=$Version" ("-p:CorionDisplayVersion=" + ($Version -replace '\.0$', '')) "-p:CorionReleaseName=$ReleaseName" `
    "-p:CorionAppId=$appId" "-p:CorionAppName=$appName" ("-p:CorionSetupProduct=" + $(if ($SetupProductName) { $SetupProductName } else { $appName })) "-p:CorionEnginePath=$engine" `
    ("-p:CorionPayloadManifest=" + (Join-Path $generated 'payload-files.json')) `
    ("-p:CorionChecksScript=" + (Join-Path $CorionRepo 'packaging\install-checks.ps1')) `
    ("-p:CorionTransactionScript=" + (Join-Path $CorionRepo 'packaging\install-transaction.ps1'))
if ($LASTEXITCODE -ne 0) { throw 'Corion Setup build failed.' }
$dist = Join-Path $root 'dist'
[void][IO.Directory]::CreateDirectory($dist)
$file = Join-Path $dist ($(if ($label) { "Corion-$label-" } else { "Corion-" }) + "$Version-win-x64-setup.exe")
Copy-Item -LiteralPath (Join-Path $out 'CorionSetupPreview.exe') -Destination $file -Force
$hash = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
[IO.File]::WriteAllText($file + '.sha256', $hash + '  ' + [IO.Path]::GetFileName($file) + "`r`n")
Write-Host ("Created {0} ({1:N1} MiB)" -f $file, ((Get-Item $file).Length / 1MB))
Write-Host "SHA-256: $hash"
