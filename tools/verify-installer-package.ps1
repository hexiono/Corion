#Requires -Version 5.1
[CmdletBinding()]
param([Parameter(Mandatory = $true)][string]$InstallerPath)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$installer = [IO.Path]::GetFullPath($InstallerPath)
$record = Get-Content -LiteralPath ($installer + '.json') -Raw -Encoding UTF8 | ConvertFrom-Json
if (-not $record.testBuild -or -not $record.fixturePayload) { throw 'This verification runs only an isolated TestBuild fixture package.' }
$sandboxRoot = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'CorionInstallerSmokeSetup\Sandbox'
$sandbox = Join-Path $sandboxRoot ([guid]::NewGuid().ToString('N'))
$target = Join-Path $sandbox 'Application'
$smokeRegistry = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\CorionInstallerSmoke'
if (Test-Path -LiteralPath $smokeRegistry) { throw 'An existing smoke registration must be removed by its owning test before this test runs.' }
function Assert-True([bool]$Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
function Invoke-Setup([string]$Options, [int]$Expected) {
    $process = Start-Process -FilePath $installer -ArgumentList ('/S ' + $Options + ' /D=' + $target) -WindowStyle Hidden -Wait -PassThru
    Assert-True ($process.ExitCode -eq $Expected) "Setup returned $($process.ExitCode), expected $Expected. See smoke setup log."
}
function Get-Snapshot {
    $result = @{}
    foreach ($file in Get-ChildItem -LiteralPath $target -File -Recurse -Force) { $result[$file.FullName.Substring($target.Length + 1)] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash }
    return $result
}
function Assert-Snapshot($Snapshot) {
    $after = Get-Snapshot
    Assert-True ($after.Count -eq $Snapshot.Count) 'Cancellation changed the installed file count.'
    foreach ($name in $Snapshot.Keys) { Assert-True ($after[$name] -eq $Snapshot[$name]) "Cancellation changed $name" }
}
function Invoke-Uninstall([int]$Expected = 0) {
    # Run a separate copy with NSIS's explicit target. This keeps the process
    # exit code observable instead of only observing its launcher stub.
    $runner = Join-Path $sandbox 'UninstallRunner.exe'
    Copy-Item -LiteralPath (Join-Path $target 'Uninstall.exe') -Destination $runner -Force
    $process = Start-Process -FilePath $runner -ArgumentList ('/S _?=' + $target) -WindowStyle Hidden -Wait -PassThru
    Assert-True ($process.ExitCode -eq $Expected) "Uninstall returned $($process.ExitCode), expected $Expected."
}
try {
    [void][IO.Directory]::CreateDirectory($sandbox)
    Invoke-Setup '/CANCELAFTERFILES=1' 2
    Assert-True (-not (Test-Path -LiteralPath $target)) 'Canceled fresh install retained application files.'
    Assert-True (-not (Test-Path -LiteralPath $smokeRegistry)) 'Canceled fresh install retained registration.'
    Invoke-Setup '' 0
    Assert-True (Test-Path -LiteralPath (Join-Path $target '.installer-smoke-shortcuts\Desktop.lnk')) 'Desktop option failed.'
    Assert-True (Test-Path -LiteralPath (Join-Path $target '.installer-smoke-shortcuts\StartMenu.lnk')) 'Start menu option failed.'
    $snapshot = Get-Snapshot
    $registeredBefore = Get-ItemProperty -LiteralPath $smokeRegistry
    $mutex = New-Object Threading.Mutex($false, 'Local\CorionInstallerSmokeSetup')
    try {
        Invoke-Setup '' 1
        Assert-Snapshot $snapshot
        Invoke-Uninstall 1
        Assert-Snapshot $snapshot
        Assert-True ((Get-ItemProperty -LiteralPath $smokeRegistry).InstallLocation -eq $registeredBefore.InstallLocation) 'Mutex rejection changed registration.'
    }
    finally { $mutex.Dispose() }
    Write-Output 'PASS: setup and uninstall reject the same held mutex before changing application files, shortcuts or registration.'
    [void][IO.Directory]::CreateDirectory((Join-Path $target 'local-profile-fixture\Extensions'))
    [IO.File]::WriteAllText((Join-Path $target 'local-profile-fixture\settings.json'), '{"profile":"keep"}')
    [IO.File]::WriteAllText((Join-Path $target 'local-profile-fixture\Extensions\state.json'), '{"extension":"keep"}')
    [IO.File]::WriteAllText((Join-Path $target 'Corion.exe'), 'previous 2.13 fixture app')
    [IO.File]::WriteAllText((Join-Path $target 'obsolete.dll'), 'previous owned library')
    $manifestPath = Join-Path $target 'installed-files.json'
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    $manifest.files += 'obsolete.dll'
    [IO.File]::WriteAllText($manifestPath, ($manifest | ConvertTo-Json -Depth 8))
    Set-ItemProperty -LiteralPath $smokeRegistry -Name DisplayVersion -Value '2.13.0'
    $snapshot = Get-Snapshot
    Invoke-Setup '/CANCELAFTERFILES=1' 2
    Assert-Snapshot $snapshot
    Assert-True ((Get-ItemProperty -LiteralPath $smokeRegistry).DisplayVersion -eq '2.13.0') 'File cancellation changed registration.'
    Invoke-Setup '/CANCELAFTERREGISTRATION=1' 2
    Assert-Snapshot $snapshot
    Assert-True ((Get-ItemProperty -LiteralPath $smokeRegistry).DisplayVersion -eq '2.13.0') 'Final-stage cancellation changed registration.'
    Invoke-Setup '' 0
    Assert-True (-not (Test-Path -LiteralPath (Join-Path $target 'obsolete.dll'))) 'Upgrade retained obsolete file.'
    Assert-True ([IO.File]::ReadAllText((Join-Path $target 'local-profile-fixture\settings.json')) -eq '{"profile":"keep"}') 'Upgrade changed local profile settings.'
    Assert-True ([IO.File]::ReadAllText((Join-Path $target 'local-profile-fixture\Extensions\state.json')) -eq '{"extension":"keep"}') 'Upgrade changed extensions.'
    $desktopShortcut = Join-Path $target '.installer-smoke-shortcuts\Desktop.lnk'
    $startMenuShortcut = Join-Path $target '.installer-smoke-shortcuts\StartMenu.lnk'
    $otherExecutable = Join-Path $sandbox 'Other.exe'
    [IO.File]::WriteAllText($otherExecutable, 'user-owned shortcut target')
    $shell = New-Object -ComObject WScript.Shell
    try {
        $replacement = $shell.CreateShortcut($desktopShortcut)
        try { $replacement.TargetPath = $otherExecutable; $replacement.Save() }
        finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($replacement) }
    }
    finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell) }
    $desktopHash = (Get-FileHash -LiteralPath $desktopShortcut -Algorithm SHA256).Hash
    $startMenuHash = (Get-FileHash -LiteralPath $startMenuShortcut -Algorithm SHA256).Hash
    $installState = Join-Path $target 'install-state.ini'
    $stateText = [IO.File]::ReadAllText($installState).Replace('DesktopShortcut=1', 'DesktopShortcut=0').Replace('StartMenuShortcut=1', 'StartMenuShortcut=0')
    [IO.File]::WriteAllText($installState, $stateText)
    Invoke-Setup '' 0
    Assert-True ((Get-FileHash -LiteralPath $desktopShortcut -Algorithm SHA256).Hash -eq $desktopHash) 'Unchecked desktop option replaced an existing user shortcut.'
    Assert-True ((Get-FileHash -LiteralPath $startMenuShortcut -Algorithm SHA256).Hash -eq $startMenuHash) 'Unchecked Start menu option replaced the existing shortcut.'
    Invoke-Uninstall
    $deadline = [DateTime]::UtcNow.AddSeconds(45)
    while ((Test-Path -LiteralPath $smokeRegistry) -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 200 }
    Assert-True (-not (Test-Path -LiteralPath (Join-Path $target 'Corion.exe'))) 'Uninstall retained payload.'
    Assert-True (Test-Path -LiteralPath (Join-Path $target 'local-profile-fixture\settings.json')) 'Uninstall removed user profile fixture.'
    Assert-True (Test-Path -LiteralPath $desktopShortcut) 'Uninstall deleted a user-replaced shortcut pointing to another executable.'
    Assert-True ((Get-FileHash -LiteralPath $desktopShortcut -Algorithm SHA256).Hash -eq $desktopHash) 'Uninstall changed the user-replaced shortcut.'
    Assert-True (-not (Test-Path -LiteralPath $startMenuShortcut)) 'Uninstall retained a shortcut still targeting this install when its creation option was off.'
    Assert-True (-not (Test-Path -LiteralPath $smokeRegistry)) 'Uninstall retained registration.'
    Write-Output 'PASS: unchecked shortcut options retain existing files; uninstall preserves user-replaced targets and removes only links targeting this install.'
    Write-Output 'PASS: NSIS fresh cancel, file-stage upgrade cancel, final-stage shortcut/registry cancel, successful upgrade, and uninstall all preserve profile fixtures. Real app and launchers were not used.'

    # 4.35: the files and switches the animated Corion Setup window uses, and QA report COR-WIN-4.30.0-INST-001.
    $smokeLog = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'CorionInstallerSmokeSetup\Logs\setup.log'
    $logStart = if (Test-Path -LiteralPath $smokeLog) { (Get-Item -LiteralPath $smokeLog).Length } else { 0 }
    $work = Join-Path $sandbox 'ui files'
    [void][IO.Directory]::CreateDirectory($work)
    $progressFile = Join-Path $work 'progress.txt'
    $reasonFile = Join-Path $work 'reason.txt'
    $cancelFlag = Join-Path $work 'cancel.flag'
    $uiOptions = "/PROGRESSFILE=`"$progressFile`" /CANCELFILE=`"$cancelFlag`" /REASONFILE=`"$reasonFile`""
    function Invoke-Engine([string]$Options, [string]$Target, [int]$Expected) {
        $process = Start-Process -FilePath $installer -ArgumentList ('/S ' + $Options + ' /D=' + $Target) -WindowStyle Hidden -Wait -PassThru
        Assert-True ($process.ExitCode -eq $Expected) "Engine returned $($process.ExitCode), expected $Expected for $Target."
    }
    # COR-002: a folder setup must not use fails with the real reason and its full path; nothing in it changes.
    $foreign = Join-Path $sandbox 'Someone else\Corion'
    [void][IO.Directory]::CreateDirectory($foreign)
    [IO.File]::WriteAllText((Join-Path $foreign 'keep.txt'), 'not Corion')
    Invoke-Engine $uiOptions $foreign 1
    $reasonText = [IO.File]::ReadAllText($reasonFile, [Text.Encoding]::Unicode)
    Assert-True ($reasonText.Contains("'$foreign'")) "Engine reason lacks the full folder path: $reasonText"
    Assert-True ($reasonText -notmatch 'rollback backup') 'Engine reason is still the generic rollback message.'
    Assert-True ([IO.File]::ReadAllText((Join-Path $foreign 'keep.txt')) -eq 'not Corion') 'A refused folder was changed.'
    Assert-True ((Get-Content -LiteralPath $progressFile -TotalCount 1) -like 'failed *') 'Progress file did not report the failure.'
    # COR-006: stopping before the copy phase never leaves the new folder behind.
    $fresh = Join-Path $sandbox 'Fresh\Corion'
    [IO.File]::WriteAllText($cancelFlag, 'cancel')
    Invoke-Engine $uiOptions $fresh 2
    Assert-True (-not (Test-Path -LiteralPath $fresh)) 'A setup canceled before copying left the target folder.'
    Remove-Item -LiteralPath $cancelFlag -Force
    # COR-003 and the window's switches: /NODESKTOP writes no desktop shortcut and records the choice.
    Invoke-Engine "$uiOptions /NODESKTOP" $fresh 0
    Assert-True (-not (Test-Path -LiteralPath (Join-Path $fresh '.installer-smoke-shortcuts\Desktop.lnk'))) '/NODESKTOP still created a desktop shortcut.'
    Assert-True (Test-Path -LiteralPath (Join-Path $fresh '.installer-smoke-shortcuts\StartMenu.lnk')) 'Start menu shortcut missing with /NODESKTOP.'
    Assert-True ([IO.File]::ReadAllText((Join-Path $fresh 'install-state.ini')) -match 'DesktopShortcut=0') '/NODESKTOP was not recorded.'
    $progressLine = Get-Content -LiteralPath $progressFile -TotalCount 1
    Assert-True ($progressLine -match '^done (\d+) (\d+)$' -and $Matches[1] -eq $Matches[2] -and [int]$Matches[2] -gt 0) "Progress file did not finish at all files: $progressLine"
    $target = $fresh
    Invoke-Uninstall
    $deadline = [DateTime]::UtcNow.AddSeconds(45)
    while ((Test-Path -LiteralPath $smokeRegistry) -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 200 }
    Assert-True (-not (Test-Path -LiteralPath $smokeRegistry)) 'Uninstall of the /NODESKTOP install retained registration.'
    # COR-006: every line setup wrote during this test starts with a complete timestamp.
    $stream = [IO.File]::Open($smokeLog, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite)
    try { [void]$stream.Seek($logStart, [IO.SeekOrigin]::Begin); $newLog = (New-Object IO.StreamReader($stream, [Text.Encoding]::UTF8)).ReadToEnd() }
    finally { $stream.Dispose() }
    foreach ($line in ($newLog -split "`r?`n")) {
        if ($line.Trim().Length -eq 0) { continue }
        Assert-True ($line.TrimStart([char]0xFEFF) -match '^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}') "Malformed setup log line: $line"
    }
    Write-Output 'PASS: engine reasons name the full path, early cancel leaves no folder, /NODESKTOP and the progress file work, and every new log line has a full timestamp.'
}
finally {
    Assert-True ($sandbox.StartsWith($sandboxRoot + '\', [StringComparison]::OrdinalIgnoreCase)) 'Sandbox cleanup escaped its dedicated root.'
    if (Test-Path -LiteralPath $sandbox) { Remove-Item -LiteralPath $sandbox -Recurse -Force }
    if (Test-Path -LiteralPath $smokeRegistry) { Remove-Item -LiteralPath $smokeRegistry -Force }
}
