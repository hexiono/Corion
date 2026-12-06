param([int]$Runs = 2, [int]$Settle = 25, [int]$Idle = 10, [string]$C4Exe = "$env:LOCALAPPDATA\Programs\Corion\Corion.exe", [string]$C4Label = '4.35', [switch]$SkipRust, [string]$Out = 'bench-results.json')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
$profileId = '10f405840c5a4c73a851488d7e19fed3'
$c4 = $C4Exe
$c5 = "$env:LOCALAPPDATA\CorionDev\corion5-target\release\Corion5.exe"
$reddit = 'https://www.reddit.com/r/rust/'
$ws = New-Object -ComObject WScript.Shell

function Get-Tree([int]$RootId) {
    $all = Get-CimInstance Win32_Process | Select-Object ProcessId, ParentProcessId
    $ids = [System.Collections.Generic.List[int]]::new(); $ids.Add($RootId)
    for ($i = 0; $i -lt $ids.Count; $i++) { $all | Where-Object { $_.ParentProcessId -eq $ids[$i] } | ForEach-Object { $ids.Add([int]$_.ProcessId) } }
    $ids | ForEach-Object { Get-Process -Id $_ -ErrorAction SilentlyContinue }
}
function Measure-Tree($p) {
    if ($p.HasExited) { Write-Warning "$($p.Name) exited before measuring (code $($p.ExitCode))" }
    $t = Get-Tree $p.Id
    $c0 = ($t | ForEach-Object { $_.TotalProcessorTime.TotalMilliseconds } | Measure-Object -Sum).Sum
    Start-Sleep $Idle
    $t = Get-Tree $p.Id
    $c1 = ($t | ForEach-Object { $_.TotalProcessorTime.TotalMilliseconds } | Measure-Object -Sum).Sum
    $p.Refresh()
    [pscustomobject]@{
        Processes = @($t).Count
        InUseMB   = [math]::Round(($t | Measure-Object WorkingSet64 -Sum).Sum / 1MB, 1)
        OwnedMB   = [math]::Round(($t | Measure-Object PrivateMemorySize64 -Sum).Sum / 1MB, 1)
        IdleCpu   = [math]::Round((($c1 - $c0) / ($Idle * 1000)) / [Environment]::ProcessorCount * 100, 2)
        Title     = $p.MainWindowTitle
    }
}
function Stop-Tree($p) {
    if ($p.HasExited) { Write-Warning "$($p.Name) had already exited (code $($p.ExitCode))"; return }
    $t = Get-Tree $p.Id
    try { $p.CloseMainWindow() | Out-Null } catch {}
    for ($i = 0; $i -lt 20 -and -not $p.HasExited; $i++) { Start-Sleep 1 }
    if (-not $p.HasExited) { Write-Warning "$($p.Name) did not close in 20 s; forcing" }
    $t | Stop-Process -Force -ErrorAction SilentlyContinue; Start-Sleep 3
}
function Go-To($p, $url) {
    $null = $ws.AppActivate($p.Id); Start-Sleep -Milliseconds 700
    [System.Windows.Forms.SendKeys]::SendWait('^l'); Start-Sleep -Milliseconds 400
    [System.Windows.Forms.SendKeys]::SendWait($url); Start-Sleep -Milliseconds 300
    [System.Windows.Forms.SendKeys]::SendWait('{ENTER}')
}
function Set-C5Session($tabs) {
    $start = "file:///" + ("$env:LOCALAPPDATA\CorionDev\corion5-target\release\ui\Pages\start.html" -replace '\\', '/')
    $t = @($tabs | ForEach-Object { if ($_ -eq 'start') { $start } else { $_ } })
    $obj = [ordered]@{ tabs = $t; titles = @($t | ForEach-Object { '' }); active = [math]::Max(0, $t.Count - 1) }
    [IO.File]::WriteAllText("$env:LOCALAPPDATA\Corion5\session.json", ($obj | ConvertTo-Json))
}

function Set-C4Session($url) {
    # One saved tab, restored on start: no typing into windows.
    $dir = "$env:LOCALAPPDATA\Corion\Profiles\$profileId"
    $s = Get-Content "$dir\settings.json" -Raw | ConvertFrom-Json
    $s.startupBehavior = 'restore'
    [IO.File]::WriteAllText("$dir\settings.json", ($s | ConvertTo-Json -Depth 20))
    $id = [guid]::NewGuid().ToString('N')
    $tabs = [ordered]@{
        SchemaVersion = 1; GenerationId = [guid]::NewGuid().ToString('N'); RunId = [guid]::NewGuid().ToString('N')
        Timestamp = (Get-Date).ToString('o')
        Windows = @([ordered]@{ WindowId = [guid]::NewGuid().ToString('N'); Order = 0; Tabs = @([ordered]@{
            EntryId = $id
            Tab = [ordered]@{ Address = $url; SessionId = $id; IsPinned = $false; KeepAwake = $false; GroupId = $null; GroupName = $null; GroupCollapsed = $false; IsVertical = $false; IsSelected = $true }
            Title = ''; Problem = $null }) })
    }
    [IO.File]::WriteAllText("$dir\tabs.json", ($tabs | ConvertTo-Json -Depth 20))
}

$results = @()
for ($r = 1; $r -le $Runs; $r++) {
    foreach ($page in 'start', 'reddit') {
        if (-not $SkipRust) {
        # 5.0-Rust
        Set-C5Session @($(if ($page -eq 'start') { 'start' } else { $reddit }))
        $p = Start-Process $c5 -PassThru -WorkingDirectory (Split-Path $c5)
        Start-Sleep $Settle
        $m = Measure-Tree $p; Write-Host "$(Get-Date -f HH:mm:ss) $($p.Name) $page run $r : $($m.InUseMB) MB, $($m.Processes) procs, '$($m.Title)'"; Stop-Tree $p
        $results += $m | Select-Object @{n='Browser';e={'5.0-Rust'}}, @{n='Page';e={$page}}, @{n='Run';e={$r}}, *
        }
        # 4.35 default
        Set-C4Session $(if ($page -eq 'start') { 'corion://start/' } else { $reddit })
        $p = Start-Process $c4 -ArgumentList "--corion-profile=$profileId" -PassThru
        Start-Sleep ($Settle + 8)
        $m = Measure-Tree $p; Write-Host "$(Get-Date -f HH:mm:ss) $($p.Name) $page run $r : $($m.InUseMB) MB, $($m.Processes) procs, '$($m.Title)'"; Stop-Tree $p
        $results += $m | Select-Object @{n='Browser';e={$C4Label}}, @{n='Page';e={$page}}, @{n='Run';e={$r}}, *
    }
}
$results | Format-Table -AutoSize | Out-String -Width 250
$results | ConvertTo-Json | Set-Content -Encoding utf8 "$PSScriptRoot\$Out"

