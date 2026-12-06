#Requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$ShortcutPath,
    [Parameter(Mandatory = $true)][string]$ExpectedExecutable,
    [string]$AppId = 'CoritexStudio.Corion'
)
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
try {
    if (-not [Environment]::Is64BitProcess) { throw 'The shortcut helper requires x64 PowerShell.' }
    if (-not (Test-Path -LiteralPath $ShortcutPath -PathType Leaf) -or
        -not (Test-Path -LiteralPath $ExpectedExecutable -PathType Leaf)) { throw 'The Corion shortcut or executable is missing.' }
    Add-Type -Path (Join-Path $PSScriptRoot 'WindowsShortcutIdentity.cs')
    if (-not [Corion.WindowsIntegration.ShortcutIdentity]::SetAppId($ShortcutPath, $ExpectedExecutable, $AppId)) {
        throw 'The shortcut targets another executable; it was left unchanged.'
    }
    Write-Output 'Corion taskbar shortcut identity configured.'
    exit 0
}
catch { Write-Error $_ -ErrorAction Continue; exit 1 }
