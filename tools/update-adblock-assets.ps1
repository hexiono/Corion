[CmdletBinding()]
param(
    # Download current versions of the already curated filter lists. Executable
    # resource sources stay at the commits in source-lock.json.
    [switch] $RefreshLists,
    # Re-download resource source files at their recorded exact commits/hashes.
    [switch] $RestoreSources
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$builder = Join-Path $repoRoot 'assets\adblock\source\build-assets.mjs'
$node = Get-Command node -ErrorAction Stop
$arguments = @($builder)
if ($RefreshLists) { $arguments += '--refresh-lists' }
if ($RestoreSources) { $arguments += '--restore-sources' }
& $node.Source @arguments
if ($LASTEXITCODE -ne 0) { throw "Adblock asset build failed with exit code $LASTEXITCODE." }
