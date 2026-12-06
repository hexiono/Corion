#Requires -Version 5.1
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repository = Split-Path -Parent $PSScriptRoot
$helper = Join-Path $repository 'packaging\install-transaction.ps1'
$sandbox = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) ('CorionInstallerSmokeSetup\Sandbox\' + [guid]::NewGuid().ToString('N'))
$target = Join-Path $sandbox 'App'
$recovery = Join-Path $sandbox 'Recovery'
$manifestPath = Join-Path $sandbox 'payload.json'
$shortcut = Join-Path $sandbox 'Desktop.lnk'
$powershell = Join-Path $PSHOME 'powershell.exe'
function Assert-True([bool]$Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
function Invoke-Transaction([string]$Action, [int]$Expected = 0) {
    & $powershell -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $helper -Action $Action `
        -InstallDirectory $target -AppId CorionInstallerSmoke -TransactionDirectory $recovery `
        -PayloadManifestPath $manifestPath -DesktopShortcutPath $shortcut -LogPath (Join-Path $sandbox 'setup.log')
    Assert-True ($LASTEXITCODE -eq $Expected) "$Action returned $LASTEXITCODE, expected $Expected"
}
[void][IO.Directory]::CreateDirectory($target)
[IO.File]::WriteAllText((Join-Path $target 'Corion.exe'), 'old app')
[IO.File]::WriteAllText((Join-Path $target 'obsolete.dll'), 'old library')
[IO.File]::WriteAllText((Join-Path $target 'user-note.txt'), 'preserve user file')
[IO.File]::WriteAllText((Join-Path $target 'install-state.ini'), "[Corion]`r`nAppId=CorionInstallerSmoke`r`nVersion=2.13.0`r`n")
[IO.File]::WriteAllText((Join-Path $target 'installed-files.json'), '{"appId":"CorionInstallerSmoke","files":["Corion.exe","obsolete.dll"]}')
[IO.File]::WriteAllText((Join-Path $target 'Uninstall.exe'), 'old uninstaller')
[IO.File]::WriteAllText($shortcut, 'old shortcut')
[IO.File]::WriteAllText($manifestPath, '{"appId":"CorionInstallerSmoke","files":["Corion.exe","new.dll"]}')
$before = @{}
foreach ($file in Get-ChildItem -LiteralPath $target -File) { $before[$file.Name] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash }
try {
    $lock = [IO.File]::Open((Join-Path $target 'Corion.exe'), [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::None)
    try { Invoke-Transaction Begin 1 } finally { $lock.Dispose() }
    Assert-True (-not (Test-Path -LiteralPath $recovery)) 'Locked-file rejection retained recovery preparation'
    [IO.File]::WriteAllText((Join-Path $target 'new.dll'), 'user-owned collision')
    Invoke-Transaction Begin 1
    Assert-True ([IO.File]::ReadAllText((Join-Path $target 'new.dll')) -eq 'user-owned collision') 'Collision rejection changed a user file'
    Remove-Item -LiteralPath (Join-Path $target 'new.dll') -Force
    & $powershell -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File (Join-Path $repository 'packaging\install-checks.ps1') -InstallDirectory $target -AppId CorionInstallerSmoke -PrepareUpgrade -PayloadManifestPath $manifestPath
    Assert-True ($LASTEXITCODE -eq 1) 'Legacy direct upgrade cleanup was accepted'
    Assert-True ([IO.File]::ReadAllText((Join-Path $target 'obsolete.dll')) -eq 'old library') 'Direct upgrade cleanup removed an old file'
    Invoke-Transaction Begin
    [IO.File]::WriteAllText((Join-Path $target 'Corion.exe'), 'partially extracted new app')
    [IO.File]::WriteAllText((Join-Path $target 'new.dll'), 'new library')
    [IO.File]::WriteAllText((Join-Path $target 'install-state.ini'), 'partially replaced metadata')
    [IO.File]::WriteAllText($shortcut, 'new shortcut')
    $backupFile = Get-ChildItem -LiteralPath $recovery -Filter '*.bin' -File | Select-Object -First 1
    $backupBytes = [IO.File]::ReadAllBytes($backupFile.FullName)
    [IO.File]::WriteAllText($backupFile.FullName, 'corrupted backup')
    Invoke-Transaction Rollback 1
    Assert-True ([IO.File]::ReadAllText((Join-Path $target 'Corion.exe')) -eq 'partially extracted new app') 'Corrupt-backup rollback changed files before verification'
    [IO.File]::WriteAllBytes($backupFile.FullName, $backupBytes)
    Invoke-Transaction Rollback
    foreach ($name in $before.Keys) {
        Assert-True ((Get-FileHash -LiteralPath (Join-Path $target $name) -Algorithm SHA256).Hash -eq $before[$name]) "Rollback changed $name"
    }
    Assert-True (-not (Test-Path -LiteralPath (Join-Path $target 'new.dll'))) 'Rollback retained a new payload file'
    Assert-True ([IO.File]::ReadAllText($shortcut) -eq 'old shortcut') 'Rollback changed the prior shortcut'
    Invoke-Transaction Begin
    [IO.File]::WriteAllText((Join-Path $target 'Corion.exe'), 'new app before failed commit')
    [IO.File]::WriteAllText((Join-Path $target 'new.dll'), 'new library before failed commit')
    $journal = Join-Path $recovery 'transaction.json'
    $preparedHash = (Get-FileHash -LiteralPath $journal -Algorithm SHA256).Hash
    # Permit ordinary writes but deny atomic replacement. A failed publication
    # must leave the prepared journal byte-for-byte intact for rollback.
    $journalLock = [IO.File]::Open($journal, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite)
    try {
        Invoke-Transaction Commit 1
        Assert-True ((Get-FileHash -LiteralPath $journal -Algorithm SHA256).Hash -eq $preparedHash) 'Failed journal publication replaced the prepared recovery record'
        Assert-True ((Get-Content -LiteralPath $journal -Raw | ConvertFrom-Json).phase -eq 'prepared') 'Failed commit lost its prepared recovery phase'
    }
    finally { $journalLock.Dispose() }
    # An interrupted temporary write is not a published journal and cannot
    # prevent recovery from the last complete prepared record.
    [IO.File]::WriteAllText((Join-Path $recovery 'transaction.json.interrupted.tmp'), '{"phase":')
    Invoke-Transaction Rollback
    foreach ($name in $before.Keys) {
        Assert-True ((Get-FileHash -LiteralPath (Join-Path $target $name) -Algorithm SHA256).Hash -eq $before[$name]) "Journal failure rollback changed $name"
    }
    Assert-True (-not (Test-Path -LiteralPath (Join-Path $target 'new.dll'))) 'Journal failure rollback retained a new payload file'
    Assert-True (-not (Test-Path -LiteralPath $recovery)) 'Journal failure rollback retained recovery files'
    Write-Output 'PASS: failed atomic journal publication preserves the prepared journal and supports complete rollback; interrupted temporary journals do not block recovery.'
    Invoke-Transaction Begin
    [IO.File]::WriteAllText((Join-Path $target 'Corion.exe'), 'new app')
    [IO.File]::WriteAllText((Join-Path $target 'new.dll'), 'new library')
    Invoke-Transaction Commit
    Assert-True (-not (Test-Path -LiteralPath (Join-Path $target 'obsolete.dll'))) 'Commit retained obsolete owned file'
    Assert-True ([IO.File]::ReadAllText((Join-Path $target 'user-note.txt')) -eq 'preserve user file') 'Commit changed user file'
    Assert-True (-not (Test-Path -LiteralPath $recovery)) 'Commit retained recovery backup'
    $checks = Join-Path $repository 'packaging\install-checks.ps1'
    foreach ($unsafeTarget in @('C:\', $env:WINDIR, (Join-Path $env:WINDIR 'Corion'), $env:ProgramFiles, $env:ProgramData,
        $env:USERPROFILE, $env:LOCALAPPDATA, (Join-Path $env:LOCALAPPDATA 'Corion\Profiles\fixture'),
        (Join-Path $env:LOCALAPPDATA 'Corion\Shell'), (Join-Path $sandbox 'App\..\Other'), (Join-Path $sandbox 'NUL'))) {
        if (-not $unsafeTarget) { continue }
        & $powershell -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $checks -InstallDirectory $unsafeTarget -AppId CorionInstallerSmoke
        Assert-True ($LASTEXITCODE -eq 1) "Unsafe target was accepted: $unsafeTarget"
    }
    $junction = Join-Path $sandbox 'LinkedApp'
    [void](New-Item -ItemType Junction -Path $junction -Target $target)
    try {
        & $powershell -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $checks -InstallDirectory $junction -AppId CorionInstallerSmoke
        Assert-True ($LASTEXITCODE -eq 1) 'Linked directory was accepted'
    }
    finally { [IO.Directory]::Delete($junction, $false) }
    Write-Output 'PASS: cancellation restores all prior hashes; locked files, user-file collisions, corrupt backups, system/profile paths and links are rejected; commit preserves user files.'

    # COR-002 / COR-003 / COR-006 (QA report COR-WIN-4.30.0-INST-001).
    $reason = Join-Path $sandbox 'reason.txt'
    $fresh = Join-Path $sandbox 'Fresh\Corion'
    $linkedDesktop = Join-Path $sandbox 'LinkedDesktop'
    $realDesktop = Join-Path $sandbox 'RealDesktop'
    [void][IO.Directory]::CreateDirectory($realDesktop)
    [void](New-Item -ItemType Junction -Path $linkedDesktop -Target $realDesktop)
    function Invoke-Plan([string]$Action, [string]$Target, [string[]]$Extra) {
        $arguments = @('-NoLogo', '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', $helper, '-Action', $Action,
            '-InstallDirectory', $Target, '-AppId', 'CorionInstallerSmoke', '-TransactionDirectory', $recovery,
            '-PayloadManifestPath', $manifestPath, '-LogPath', (Join-Path $sandbox 'setup.log'), '-ReasonPath', $reason) + $Extra
        $null = & $powershell @arguments
        return $LASTEXITCODE
    }
    try {
        $linkedShortcut = Join-Path $linkedDesktop 'Desktop.lnk'
        # COR-002: the failure names the real cause and the full path, in a reason file setup can show.
        Assert-True ((Invoke-Plan Validate $fresh @('-DesktopShortcutPath', $linkedShortcut)) -eq 1) 'Validate accepted a desktop shortcut inside a junction'
        $bytes = [IO.File]::ReadAllBytes($reason)
        Assert-True ($bytes.Length -gt 2 -and -not ($bytes[0] -eq 0xFF -and $bytes[1] -eq 0xFE)) 'Reason file is empty or has a BOM'
        $text = [IO.File]::ReadAllText($reason, [Text.Encoding]::Unicode)
        Assert-True ($text.Contains($linkedShortcut) -and $text.Contains($linkedDesktop + "'") -and $text -match 'desktop shortcut' -and $text -match 'junction') "Reason does not name the desktop shortcut and full path: $text"
        Assert-True ($text -notmatch 'rollback backup') 'Reason still shows the generic rollback message'
        Assert-True (-not $text.Contains("`n")) 'Reason file is not a single line'
        # Begin reports the same reason (it used to say only "could not prepare a verified rollback backup").
        Assert-True ((Invoke-Plan Begin $fresh @('-DesktopShortcutPath', $linkedShortcut)) -eq 1) 'Begin accepted a desktop shortcut inside a junction'
        Assert-True ([IO.File]::ReadAllText($reason, [Text.Encoding]::Unicode).Contains($linkedDesktop)) 'Begin reason lost the offending path'
        # The install-directory check passes its own reason through Begin, untruncated.
        [void][IO.Directory]::CreateDirectory($fresh); [IO.File]::WriteAllText((Join-Path $fresh 'someone-elses.txt'), 'not Corion')
        Assert-True ((Invoke-Plan Validate $fresh @()) -eq 1) 'Validate accepted a foreign nonempty folder'
        Assert-True ([IO.File]::ReadAllText($reason, [Text.Encoding]::Unicode).Contains("'$fresh'")) 'Install-directory reason lost the full path'
        Remove-Item -LiteralPath (Join-Path $sandbox 'Fresh') -Recurse -Force
        # COR-003: an unwritten shortcut is not checked, so the same junction no longer blocks setup.
        Assert-True ((Invoke-Plan Validate $fresh @()) -eq 0) 'Validate checked a desktop shortcut that will not be written'
        Assert-True (-not (Test-Path -LiteralPath $reason)) 'A successful check left a stale reason file'
        Assert-True ((Invoke-Plan Validate $fresh @('-StartMenuShortcutPath', (Join-Path $sandbox 'Shortcuts\StartMenu.lnk'))) -eq 0) 'Start menu shortcut alone was rejected'
        # COR-006: checks and a failed Begin never create the target or leave recovery files.
        Assert-True ((Invoke-Plan Begin $fresh @('-DesktopShortcutPath', $linkedShortcut)) -eq 1) 'Begin accepted a linked desktop folder'
        Assert-True (-not (Test-Path -LiteralPath $fresh)) 'A failed pre-copy check created the target folder'
        Assert-True (-not (Test-Path -LiteralPath $recovery)) 'A failed pre-copy check left recovery files'
        # A fresh Begin that is rolled back removes the folder it created, and only when empty.
        Assert-True ((Invoke-Plan Begin $fresh @()) -eq 0) 'Fresh Begin failed'
        [void][IO.Directory]::CreateDirectory($fresh); [IO.File]::WriteAllText((Join-Path $fresh 'Corion.exe'), 'partial')
        Assert-True ((Invoke-Plan Rollback $fresh @()) -eq 0) 'Fresh rollback failed'
        Assert-True (-not (Test-Path -LiteralPath $fresh)) 'Rollback left the empty target folder it created'
        # Every setup.log line starts with a complete timestamp.
        foreach ($line in Get-Content -LiteralPath (Join-Path $sandbox 'setup.log') -Encoding UTF8) {
            if ($line -match '^\s') { continue }
            Assert-True ($line -match '^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}') "Malformed log timestamp: $line"
        }
    }
    finally { [IO.Directory]::Delete($linkedDesktop, $false) }
    Write-Output 'PASS: failures name the real cause and full path in one line; unwritten shortcuts are not checked; pre-copy failures create no folder; log timestamps are complete.'

    # NSIS runs the scripts from its plugin folder, which holds NSIS's own System.dll.
    # The reparse-tag helper must still compile there (4.30 r2 failed every install on this).
    $pluginLike = Join-Path $sandbox 'nsis-plugins'
    [void][IO.Directory]::CreateDirectory($pluginLike)
    [IO.File]::WriteAllText((Join-Path $pluginLike 'System.dll'), 'not a .NET assembly')
    $checkTarget = Join-Path $sandbox 'PluginDirTarget\Corion'
    $run = Start-Process -FilePath $powershell -WorkingDirectory $pluginLike -Wait -PassThru -WindowStyle Hidden -ArgumentList @(
        '-NoLogo', '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', ('"' + (Join-Path $repository 'packaging\install-checks.ps1') + '"'),
        '-InstallDirectory', ('"' + $checkTarget + '"'), '-AppId', 'CorionInstallerSmoke')
    Assert-True ($run.ExitCode -eq 0) "install-checks.ps1 failed when run from a folder containing another System.dll (exit $($run.ExitCode))"
    $run = Start-Process -FilePath $powershell -WorkingDirectory $pluginLike -Wait -PassThru -WindowStyle Hidden -ArgumentList @(
        '-NoLogo', '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', ('"' + $helper + '"'), '-Action', 'Rollback',
        '-InstallDirectory', ('"' + $checkTarget + '"'), '-AppId', 'CorionInstallerSmoke', '-TransactionDirectory', ('"' + $recovery + '"'))
    Assert-True ($run.ExitCode -eq 0) "install-transaction.ps1 failed when run from a folder containing another System.dll (exit $($run.ExitCode))"
    Write-Output 'PASS: the checks still run from a folder that holds NSIS System.dll (the setup plugin folder).'
}
finally {
    $allowed = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'CorionInstallerSmokeSetup\Sandbox'
    Assert-True ($sandbox.StartsWith($allowed + '\', [StringComparison]::OrdinalIgnoreCase)) 'Sandbox cleanup escaped smoke root'
    Remove-Item -LiteralPath $sandbox -Recurse -Force -ErrorAction SilentlyContinue
}
