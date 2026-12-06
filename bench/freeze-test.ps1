# Phase 5 check: opens Reddit, then a new tab (via the window's own New tab button, no typing),
# and measures renderer CPU of the background Reddit tab before and after it is frozen.
param([Parameter(Mandatory)][string]$Exe, [int]$FreezeSeconds = 20)
Add-Type -AssemblyName UIAutomationClient
$profileId = '10f405840c5a4c73a851488d7e19fed3'
$src = Get-Content "$PSScriptRoot\bench.ps1" -Raw
Invoke-Expression ([regex]::Match($src, '(?s)function Set-C4Session.*?\n}\r?\n').Value)
Invoke-Expression ([regex]::Match($src, '(?s)function Get-Tree.*?\n}\r?\n').Value)
function Renderer-Cpu([int]$rootId, [int]$seconds) {
    $ids = (Get-Tree $rootId).Id
    $r = Get-CimInstance Win32_Process | Where-Object { $ids -contains $_.ProcessId -and $_.CommandLine -match '--type=renderer' } | ForEach-Object { [int]$_.ProcessId }
    $c0 = @{}; foreach ($id in $r) { $c0[$id] = (Get-Process -Id $id).TotalProcessorTime.TotalMilliseconds }
    Start-Sleep $seconds
    $r | ForEach-Object { $gp = Get-Process -Id $_ -ErrorAction SilentlyContinue; if ($gp) { [math]::Round(($gp.TotalProcessorTime.TotalMilliseconds - $c0[$_]) / ($seconds * 1000) / [Environment]::ProcessorCount * 100, 3) } }
}
Set-C4Session 'https://www.reddit.com/r/rust/'
$env:CORION_TAB_FREEZE_SECONDS = "$FreezeSeconds"
try { $p = Start-Process $Exe -ArgumentList "--corion-profile=$profileId" -PassThru } finally { Remove-Item Env:CORION_TAB_FREEZE_SECONDS }
Start-Sleep 25
$root = [System.Windows.Automation.AutomationElement]::RootElement
$btn = $root.FindAll('Children', [System.Windows.Automation.Condition]::TrueCondition) | Where-Object { $_.Current.ProcessId -eq $p.Id } | ForEach-Object {
    $_.FindAll('Descendants', [System.Windows.Automation.Condition]::TrueCondition) } | Where-Object { $_.Current.Name -eq 'New tab' -and $_.Current.ControlType.ProgrammaticName -eq 'ControlType.Button' } | Select-Object -First 1
$btn.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
Start-Sleep 3
"Reddit in background, not frozen yet (renderer CPU %, per renderer): " + ((Renderer-Cpu $p.Id 10) -join ', ')
Start-Sleep ($FreezeSeconds + 10)
"After freezing (renderer CPU %, per renderer):                     " + ((Renderer-Cpu $p.Id 20) -join ', ')
$p.Refresh(); "Title: " + $p.MainWindowTitle
$p.CloseMainWindow() | Out-Null
for ($i = 0; $i -lt 20 -and -not $p.HasExited; $i++) { Start-Sleep 1 }
"Exited cleanly: " + $p.HasExited
