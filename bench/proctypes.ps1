param([string]$Exe, [string]$Url = 'https://www.reddit.com/r/rust/', [int]$Settle = 30)
$sp = $PSScriptRoot
$profileId = '10f405840c5a4c73a851488d7e19fed3'
$src = Get-Content "$sp\bench.ps1" -Raw
Invoke-Expression ([regex]::Match($src, '(?s)function Set-C4Session.*?\n}\r?\n').Value)
Invoke-Expression ([regex]::Match($src, '(?s)function Get-Tree.*?\n}\r?\n').Value)
Set-C4Session $Url
$p = Start-Process $Exe -ArgumentList "--corion-profile=$profileId" -PassThru
Start-Sleep $Settle
$ids = (Get-Tree $p.Id).Id
Get-CimInstance Win32_Process | Where-Object { $ids -contains $_.ProcessId } | ForEach-Object {
    $cl = $_.CommandLine
    $type = if ($cl -match '--type=(\S+)') { $Matches[1] } else { 'browser' }
    if ($cl -match '--utility-sub-type=(\S+)') { $type += ' / ' + $Matches[1] }
    $gp = Get-Process -Id $_.ProcessId
    [pscustomobject]@{ Type = $type; InUseMB = [math]::Round($gp.WorkingSet64 / 1MB, 1); OwnedMB = [math]::Round($gp.PrivateMemorySize64 / 1MB, 1) }
} | Sort-Object InUseMB -Descending | Format-Table -AutoSize | Out-String -Width 200
$p.Refresh(); "Title: " + $p.MainWindowTitle
$p.CloseMainWindow() | Out-Null
for ($i = 0; $i -lt 20 -and -not $p.HasExited; $i++) { Start-Sleep 1 }
"Exited cleanly: " + $p.HasExited
