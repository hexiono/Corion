# Tries engine-flag variants on the lean build: writes engine-flags.json next to the exe
# (defaults + extra switches), runs proctypes.ps1, then removes the file.
param([string[]]$Only, [string]$Url = 'https://www.reddit.com/r/rust/')
$exeDir = "$PSScriptRoot\..\bin\Release\net10.0-windows10.0.19041.0\win-x64"
$base = @{
    switches = [ordered]@{ 'disable-component-update' = ''; 'no-pings' = ''; 'disable-domain-reliability' = ''; 'disable-breakpad' = '' }
    disableFeatures = @('SpareRendererForSitePerProcess','Translate','OptimizationHints','OptimizationGuideModelDownloading','MediaRouter','DialMediaRouteProvider','AutofillServerCommunication','InterestFeedContentSuggestions','CertificateTransparencyComponentUpdater','AudioServiceOutOfProcess')
    enableFeatures = @('NetworkServiceInProcess2')
}
$variants = [ordered]@{
    'phase1'          = @{}
    'storage-inproc'  = @{ disable = @('StorageServiceOutOfProcess') }
    'gpu-inproc'      = @{ switches = @{ 'in-process-gpu' = '' } }
    'no-site-iso'     = @{ switches = @{ 'disable-site-isolation-trials' = '' } }
    'process-per-site'= @{ switches = @{ 'process-per-site' = '' } }
    'no-bfcache'      = @{ disable = @('BackForwardCache') }
}
foreach ($name in $variants.Keys) {
    if ($Only -and $Only -notcontains $name) { continue }
    $v = $variants[$name]
    $sw = [ordered]@{}; $base.switches.GetEnumerator() | ForEach-Object { $sw[$_.Key] = $_.Value }
    if ($v.switches) { $v.switches.GetEnumerator() | ForEach-Object { $sw[$_.Key] = $_.Value } }
    $cfg = [ordered]@{ switches = $sw; disableFeatures = @($base.disableFeatures + @($v.disable | Where-Object { $_ })); enableFeatures = $base.enableFeatures }
    [IO.File]::WriteAllText("$exeDir\engine-flags.json", ($cfg | ConvertTo-Json -Depth 5))
    "===== $name ====="
    & "$PSScriptRoot\proctypes.ps1" -Exe "$exeDir\Corion.exe" -Url $Url
}
Remove-Item "$exeDir\engine-flags.json" -ErrorAction SilentlyContinue
