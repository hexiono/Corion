# Phase 6: idle CPU per Chromium process type (browser, renderer, gpu, utility) over a window.
#   .\cpuprobe.ps1 -Exe <Corion.exe> [-Url ...] [-ShieldOff] [-Settle 30] [-Idle 30]
param([Parameter(Mandatory)][string]$Exe, [string]$Url = 'https://www.reddit.com/r/rust/', [switch]$ShieldOff, [int]$Settle = 30, [int]$Idle = 30)
$profileId = '10f405840c5a4c73a851488d7e19fed3'
$dir = "$env:LOCALAPPDATA\Corion\Profiles\$profileId"
$src = Get-Content "$PSScriptRoot\bench.ps1" -Raw
Invoke-Expression ([regex]::Match($src, '(?s)function Set-C4Session.*?\n}\r?\n').Value)
Invoke-Expression ([regex]::Match($src, '(?s)function Get-Tree.*?\n}\r?\n').Value)
Set-C4Session $Url
$shieldFile = "$dir\shield-sites.json"
if ($ShieldOff) { [IO.File]::WriteAllText($shieldFile, '{ "$default": false }') }
try {
    $p = Start-Process $Exe -ArgumentList "--corion-profile=$profileId" -PassThru
    Start-Sleep $Settle
    $ids = (Get-Tree $p.Id).Id
    $types = @{}
    Get-CimInstance Win32_Process | Where-Object { $ids -contains $_.ProcessId } | ForEach-Object {
        $t = if ($_.CommandLine -match '--type=(\S+)') { $Matches[1] } else { 'browser' }
        if ($_.CommandLine -match '--utility-sub-type=([^.\s]+)') { $t += '/' + $Matches[1] }
        $types[[int]$_.ProcessId] = $t
    }
    $c0 = @{}; foreach ($id in $ids) { $c0[$id] = (Get-Process -Id $id -ErrorAction SilentlyContinue).TotalProcessorTime.TotalMilliseconds }
    Start-Sleep $Idle
    $cores = [Environment]::ProcessorCount
    $rows = foreach ($id in $ids) {
        $gp = Get-Process -Id $id -ErrorAction SilentlyContinue; if (-not $gp) { continue }
        [pscustomobject]@{ Type = $types[$id]; CpuPercent = [math]::Round(($gp.TotalProcessorTime.TotalMilliseconds - $c0[$id]) / ($Idle * 1000) / $cores * 100, 3); Threads = $gp.Threads.Count }
    }
    $rows | Sort-Object CpuPercent -Descending | Format-Table -AutoSize | Out-String
    "Total idle CPU: {0:N3}%   (Shield {1})" -f ($rows | Measure-Object CpuPercent -Sum).Sum, $(if ($ShieldOff) { 'off' } else { 'on' })
    $p.Refresh(); "Title: " + $p.MainWindowTitle
    $p.CloseMainWindow() | Out-Null
    for ($i = 0; $i -lt 20 -and -not $p.HasExited; $i++) { Start-Sleep 1 }
    "Exited cleanly: " + $p.HasExited
}
finally { if ($ShieldOff) { Remove-Item $shieldFile -ErrorAction SilentlyContinue } }
