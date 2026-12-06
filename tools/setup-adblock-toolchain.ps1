#Requires -Version 5.1
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$repositoryRoot = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$toolDirectory = Join-Path $repositoryRoot '.tools\adblock-native'
$downloadDirectory = Join-Path $toolDirectory 'downloads'
New-Item -ItemType Directory -Force -Path $downloadDirectory | Out-Null
$installerPath = Join-Path $downloadDirectory 'rustup-init.exe'
$sourceUrl = 'https://static.rust-lang.org/rustup/dist/x86_64-pc-windows-msvc/rustup-init.exe'
Invoke-WebRequest -UseBasicParsing -Uri $sourceUrl -OutFile $installerPath
$checksumResponse = Invoke-WebRequest -UseBasicParsing -Uri ($sourceUrl + '.sha256')
$expected = ($checksumResponse.Content.Trim() -split '\s+')[0]
if ($expected -notmatch '^[a-fA-F0-9]{64}$' -or (Get-FileHash -LiteralPath $installerPath -Algorithm SHA256).Hash -ne $expected) {
    throw 'Official Rust installer checksum mismatch.'
}
$oldCargo = $env:CARGO_HOME
$oldRustup = $env:RUSTUP_HOME
try {
    $env:CARGO_HOME = Join-Path $toolDirectory 'cargo'
    $env:RUSTUP_HOME = Join-Path $toolDirectory 'rustup'
    & $installerPath -y --no-modify-path --profile minimal --default-host x86_64-pc-windows-msvc --default-toolchain 1.99.0
    if ($LASTEXITCODE -ne 0) { throw 'Project-local Rust setup failed. See the installer output.' }
    Write-Host 'Project-local Rust 1.99.0 is ready. Visual Studio C++ Build Tools and the Windows SDK are also required.'
} finally {
    $env:CARGO_HOME = $oldCargo
    $env:RUSTUP_HOME = $oldRustup
}
