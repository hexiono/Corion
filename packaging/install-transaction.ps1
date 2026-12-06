#Requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][ValidateSet('Validate', 'Begin', 'Commit', 'Rollback', 'RemoveShortcuts')][string]$Action,
    [Parameter(Mandatory = $true)][string]$InstallDirectory,
    [Parameter(Mandatory = $true)][ValidateSet('Corion', 'CorionEarly', 'CorionInstallerSmoke')][string]$AppId,
    [string]$TransactionDirectory,
    [string]$PayloadManifestPath,
    [string]$DesktopShortcutPath,
    [string]$StartMenuShortcutPath,
    # Shown app name (shortcut file names); defaults by AppId. "Corion Beta" for 5.0 Beta (AppId CorionEarly).
    [ValidatePattern('^$|^Corion( [A-Za-z]{1,16})?$')][string]$AppName,
    [string]$LogPath,
    # One-line, user-facing failure reason for the setup dialog (UTF-16LE).
    [string]$ReasonPath
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$localData = [Environment]::GetFolderPath('LocalApplicationData')
$setupRoot = Join-Path $localData ($AppId + 'Setup')
if (-not $TransactionDirectory) { $TransactionDirectory = Join-Path $setupRoot 'Recovery' }
$transaction = [IO.Path]::GetFullPath($TransactionDirectory).TrimEnd('\')
$target = [IO.Path]::GetFullPath($InstallDirectory).TrimEnd('\')
$journalPath = Join-Path $transaction 'transaction.json'
$registryPath = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\' + $AppId
$transactionLog = $LogPath
$transactionPayload = $PayloadManifestPath
$transactionReason = $ReasonPath
. (Join-Path $PSScriptRoot 'install-checks.ps1') -InstallDirectory $target -AppId $AppId -LibraryOnly
$LogPath = $transactionLog
$PayloadManifestPath = $transactionPayload
$ReasonPath = $transactionReason
if ($ReasonPath -and (Test-Path -LiteralPath $ReasonPath -PathType Leaf)) { Remove-Item -LiteralPath $ReasonPath -Force }

function Write-SetupMessage([string]$Message) {
    Write-Output $Message
    if ($LogPath) {
        [void][IO.Directory]::CreateDirectory((Split-Path -Parent $LogPath))
        Add-Content -LiteralPath $LogPath -Value ((Get-Date -Format o) + ' ' + $Message) -Encoding UTF8
    }
}
function Write-Journal($State) {
    # Keep the last published recovery record until the complete replacement
    # has reached disk. A failed write/rename must not truncate that record.
    $temporary = $journalPath + '.' + [guid]::NewGuid().ToString('N') + '.tmp'
    $bytes = (New-Object Text.UTF8Encoding $false).GetBytes(($State | ConvertTo-Json -Depth 12))
    $stream = $null
    try {
        $stream = New-Object IO.FileStream($temporary, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
        $stream.Write($bytes, 0, $bytes.Length)
        $stream.Flush($true)
        $stream.Dispose(); $stream = $null
        if (Test-Path -LiteralPath $journalPath) { [IO.File]::Replace($temporary, $journalPath, [NullString]::Value) }
        else { [IO.File]::Move($temporary, $journalPath) }
    }
    finally {
        if ($null -ne $stream) { $stream.Dispose() }
        if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary -Force }
    }
}
function Assert-RecoveryPath {
    [void](Get-SafeInstallTarget $target)
    if (-not $transaction.StartsWith($setupRoot.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Recovery files must stay inside this installer account directory.'
    }
    if ($target -eq $transaction -or $target.StartsWith($transaction + '\', [StringComparison]::OrdinalIgnoreCase) -or
        $transaction.StartsWith($target + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Installation and recovery directories must be separate.'
    }
    Assert-OrdinaryDirectoryPath $transaction
    Assert-OrdinaryDirectoryPath $target
}
function Get-RegistrySnapshot {
    $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey('CurrentUser', 'Registry64')
    $key = $null
    try {
        $key = $base.OpenSubKey($registryPath)
        $values = @()
        if ($null -ne $key) {
            if ($key.GetSubKeyNames().Count -gt 0) { throw 'Installer registration contains unexpected subkeys.' }
            foreach ($name in $key.GetValueNames()) {
                $kind = $key.GetValueKind($name).ToString()
                $value = $key.GetValue($name, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
                if ($kind -eq 'Binary' -or $kind -eq 'None') { $value = [Convert]::ToBase64String([byte[]]$value) }
                $values += @{ name = $name; kind = $kind; value = $value }
            }
        }
        return @{ present = ($null -ne $key); values = @($values) }
    }
    finally { if ($null -ne $key) { $key.Dispose() }; $base.Dispose() }
}
function Restore-Registry($Snapshot) {
    $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey('CurrentUser', 'Registry64')
    $key = $null
    try {
        $base.DeleteSubKeyTree($registryPath, $false)
        if ($Snapshot.present) {
            $key = $base.CreateSubKey($registryPath)
            foreach ($entry in $Snapshot.values) {
                $kind = [Microsoft.Win32.RegistryValueKind][Enum]::Parse([Microsoft.Win32.RegistryValueKind], $entry.kind)
                $value = $entry.value
                switch ($entry.kind) {
                    'DWord' { $value = [int]$entry.value }
                    'QWord' { $value = [long]$entry.value }
                    'MultiString' { $value = [string[]]$entry.value }
                    'Binary' { $value = [Convert]::FromBase64String([string]$entry.value) }
                    'None' { $value = [Convert]::FromBase64String([string]$entry.value) }
                    default { $value = [string]$entry.value }
                }
                $key.SetValue([string]$entry.name, $value, $kind)
            }
        }
    }
    finally { if ($null -ne $key) { $key.Dispose() }; $base.Dispose() }
}
function Assert-ShortcutPath([string]$Path, [string]$Kind) {
    # An empty path means this shortcut will not be written, so its folder is not checked.
    if (-not $Path) { return }
    $label = if ($Kind -eq 'desktop') { 'desktop shortcut' } else { 'Start menu shortcut' }
    try { Assert-ShortcutPathCore $Path $Kind }
    catch {
        $hint = if ($Kind -eq 'desktop') { ' Untick "Create a desktop shortcut" or fix that folder, then try again.' }
            else { ' Untick "Create a Start menu shortcut" or fix that folder, then try again.' }
        throw "The $label cannot be created at '$Path'. $($_.Exception.Message)$hint"
    }
}
function Assert-ShortcutPathCore([string]$Path, [string]$Kind) {
    $name = if ($AppName) { $AppName } else { switch ($AppId) { 'Corion' { 'Corion' } 'CorionEarly' { 'Corion Early' } default { 'Corion Installer Smoke' } } }
    $expected = if ($Kind -eq 'desktop') { Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) ($name + '.lnk') }
        else { Join-Path ([Environment]::GetFolderPath('Programs')) ($name + '\' + $name + '.lnk') }
    $absolute = [IO.Path]::GetFullPath($Path)
    $sandboxShortcut = $AppId -eq 'CorionInstallerSmoke' -and
        ($absolute.StartsWith((Join-Path $setupRoot 'Sandbox') + '\', [StringComparison]::OrdinalIgnoreCase) -or
         $absolute.StartsWith($target + '\.installer-smoke-shortcuts\', [StringComparison]::OrdinalIgnoreCase))
    if (-not $sandboxShortcut -and -not [string]::Equals($absolute, $expected, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Setup expected '$expected'."
    }
    Assert-OrdinaryDirectoryPath (Split-Path -Parent $absolute)
    if (Test-Path -LiteralPath $absolute) {
        $item = Get-Item -LiteralPath $absolute -Force
        if ($item.PSIsContainer -or (Test-LinkItem $item)) { throw 'A folder or link already exists with the shortcut name.' }
    }
}
function Read-Journal {
    $state = Get-Content -LiteralPath $journalPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($state.schema -ne 1 -or $state.appId -cne $AppId -or
        -not [string]::Equals($state.target, $target, [StringComparison]::OrdinalIgnoreCase) -or
        $state.phase -notin @('prepared', 'committed') -or $state.files -isnot [Array]) { throw 'Recovery journal does not match this installation.' }
    $safePayload = Join-Path $transaction 'recovery-files.json'
    $payloadFiles = @($state.files | Where-Object { $_.kind -eq 'payload' } | ForEach-Object { $_.relative })
    [IO.File]::WriteAllText($safePayload, (@{ appId = $AppId; files = $payloadFiles } | ConvertTo-Json -Depth 4))
    [void](Read-OwnedFileManifest $safePayload $target)
    $seen = New-Object 'Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($entry in $state.files) {
        if (-not $seen.Add([string]$entry.path)) { throw 'Duplicate recovery record.' }
        if ($entry.kind -eq 'payload') {
            if (-not [string]::Equals($entry.path, (Join-Path $target $entry.relative), [StringComparison]::OrdinalIgnoreCase)) { throw 'Recovery payload path is invalid.' }
        }
        elseif ($entry.kind -eq 'metadata') {
            if ($entry.relative -notin @('install-state.ini', 'installed-files.json', 'Uninstall.exe') -or
                -not [string]::Equals($entry.path, (Join-Path $target $entry.relative), [StringComparison]::OrdinalIgnoreCase)) { throw 'Recovery metadata path is invalid.' }
        }
        elseif ($entry.kind -in @('desktop', 'startmenu')) { Assert-ShortcutPath $entry.path $entry.kind }
        else { throw 'Unknown recovery record kind.' }
        if ($entry.present) {
            if ($entry.backup -notmatch '\A[0-9]+\.bin\z' -or $entry.sha256 -notmatch '\A[A-Fa-f0-9]{64}\z') { throw 'Invalid recovery checksum record.' }
            $backupPath = Join-Path $transaction $entry.backup
            $backupItem = Get-Item -LiteralPath $backupPath -Force
            if ($backupItem.PSIsContainer -or ($backupItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
                (Get-FileHash -LiteralPath $backupPath -Algorithm SHA256).Hash -ne $entry.sha256) { throw 'Recovery backup verification failed. Backup retained.' }
        }
    }
    return $state
}
function Remove-InstallShortcut([string]$Path) {
    if (-not $Path -or -not (Test-Path -LiteralPath $Path -PathType Leaf)) { return }
    $shell = $null; $shortcut = $null
    try {
        $shell = New-Object -ComObject WScript.Shell
        $shortcut = $shell.CreateShortcut($Path)
        $shortcutTarget = [Environment]::ExpandEnvironmentVariables([string]$shortcut.TargetPath)
    }
    catch [Runtime.InteropServices.COMException] {
        Write-SetupMessage "The shortcut could not be identified and was preserved: $Path"
        return
    }
    finally {
        if ($null -ne $shortcut) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shortcut) }
        if ($null -ne $shell) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell) }
    }
    $expected = Join-Path $target 'Corion.exe'
    if (-not [IO.Path]::IsPathRooted($shortcutTarget) -or
        -not [string]::Equals([IO.Path]::GetFullPath($shortcutTarget), $expected, [StringComparison]::OrdinalIgnoreCase)) {
        Write-SetupMessage "A shortcut targeting another application was preserved: $Path"
        return
    }
    Assert-UnlockedPayloadFile $Path
    Remove-Item -LiteralPath $Path -Force
    Write-SetupMessage "Removed shortcut targeting this installation: $Path"
}
function Clear-Recovery {
    Assert-RecoveryPath
    if (Test-Path -LiteralPath $transaction) {
        $links = @(Get-ChildItem -LiteralPath $transaction -Force -Recurse | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint })
        if ($links.Count -gt 0) { throw 'Recovery directory contains a link; retained for repair.' }
        Remove-Item -LiteralPath $transaction -Recurse -Force
    }
}
function Restore-Transaction($State) {
    # All backup hashes and boundaries are checked before any installed file changes.
    foreach ($entry in $State.files) { Assert-UnlockedPayloadFile $entry.path }
    foreach ($entry in $State.files) {
        Assert-OrdinaryDirectoryPath (Split-Path -Parent $entry.path)
        if ($entry.present) {
            [void][IO.Directory]::CreateDirectory((Split-Path -Parent $entry.path))
            Copy-Item -LiteralPath (Join-Path $transaction $entry.backup) -Destination $entry.path -Force
            if ((Get-FileHash -LiteralPath $entry.path -Algorithm SHA256).Hash -ne $entry.sha256) { throw 'Restored file checksum mismatch. Recovery retained.' }
        }
        elseif (Test-Path -LiteralPath $entry.path) { Remove-Item -LiteralPath $entry.path -Force }
    }
    Restore-Registry $State.registry
    # Remove only empty directories created for new payload files.
    foreach ($entry in $State.files | Where-Object { -not $_.present -and $_.kind -in @('payload', 'metadata') }) {
        $cursor = Split-Path -Parent $entry.path
        while ($cursor.StartsWith($target + '\', [StringComparison]::OrdinalIgnoreCase)) {
            if ((Test-Path -LiteralPath $cursor -PathType Container) -and @(Get-ChildItem -LiteralPath $cursor -Force).Count -eq 0) { [IO.Directory]::Delete($cursor, $false) }
            $cursor = Split-Path -Parent $cursor
        }
    }
    if (-not $State.targetPresent -and (Test-Path -LiteralPath $target -PathType Container) -and @(Get-ChildItem -LiteralPath $target -Force).Count -eq 0) { [IO.Directory]::Delete($target, $false) }
    Clear-Recovery
    Write-SetupMessage 'Rollback complete. Previous application files, shortcuts and registration were restored; local profiles were not modified.'
}

# Every check Begin makes before it writes anything. Validate runs only this,
# so the options page can report a problem while the user can still change it.
function Test-InstallPlan {
    if ($ReasonPath -and (Test-Path -LiteralPath $ReasonPath)) { Remove-Item -LiteralPath $ReasonPath -Force }
    $checkArguments = @('-NoLogo', '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $PSScriptRoot 'install-checks.ps1'),
        '-InstallDirectory', $target, '-AppId', $AppId)
    if ($LogPath) { $checkArguments += @('-LogPath', $LogPath) }
    if ($ReasonPath) { $checkArguments += @('-ReasonPath', $ReasonPath) }
    # Echo the child's lines to the console (setup's Details pane) without
    # letting them become this function's return value.
    $childLines = @(& (Join-Path $PSHOME 'powershell.exe') @checkArguments)
    $childExit = $LASTEXITCODE
    foreach ($line in $childLines) { Write-Host $line }
    if ($childExit -ne 0) {
        $childReason = $null
        if ($ReasonPath -and (Test-Path -LiteralPath $ReasonPath -PathType Leaf)) { $childReason = [IO.File]::ReadAllText($ReasonPath, [Text.Encoding]::Unicode) }
        if ([string]::IsNullOrWhiteSpace($childReason)) {
            $prefixed = @($childLines | Where-Object { "$_" -like 'Corion setup cannot continue: *' } | Select-Object -Last 1)
            if ($prefixed.Count -gt 0) { $childReason = "$($prefixed[0])".Substring('Corion setup cannot continue: '.Length) }
        }
        if ([string]::IsNullOrWhiteSpace($childReason)) { $childReason = "The installation folder check failed for '$target'." }
        throw $childReason
    }
    $newFiles = @(Read-OwnedFileManifest $PayloadManifestPath $target)
    $oldFiles = @()
    $installedManifest = Join-Path $target 'installed-files.json'
    if (Test-Path -LiteralPath $installedManifest) { $oldFiles = @(Read-OwnedFileManifest $installedManifest $target) }
    $oldNames = New-Object 'Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    $allNames = New-Object 'Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($file in $oldFiles) { [void]$oldNames.Add($file.RelativePath); [void]$allNames.Add($file.RelativePath) }
    foreach ($file in $newFiles) {
        if ((Test-Path -LiteralPath $file.FullPath) -and -not $oldNames.Contains($file.RelativePath)) { throw "New payload would overwrite a user-created file: '$($file.FullPath)'." }
        [void]$allNames.Add($file.RelativePath)
    }
    Assert-ShortcutPath $DesktopShortcutPath 'desktop'
    Assert-ShortcutPath $StartMenuShortcutPath 'startmenu'
    return @{ NewFiles = $newFiles; OldNames = $oldNames; AllNames = $allNames }
}

try {
    if ($Action -eq 'RemoveShortcuts') {
        [void](Get-SafeInstallTarget $target)
        # Inspect both fixed shortcut paths before deleting either. Creation
        # preferences do not establish ownership of an existing/replaced link.
        Assert-ShortcutPath $DesktopShortcutPath 'desktop'
        Assert-ShortcutPath $StartMenuShortcutPath 'startmenu'
        Remove-InstallShortcut $DesktopShortcutPath
        Remove-InstallShortcut $StartMenuShortcutPath
        exit 0
    }
    Assert-RecoveryPath
    if ($Action -eq 'Validate') {
        [void](Test-InstallPlan)
        Write-SetupMessage "Installation plan checked: $target"
        exit 0
    }
    if ($Action -eq 'Rollback') {
        if (-not (Test-Path -LiteralPath $journalPath)) { Write-SetupMessage 'No prepared installation transaction to roll back.'; exit 0 }
        $state = Read-Journal
        if ($state.phase -eq 'committed') { Clear-Recovery } else { Restore-Transaction $state }
        exit 0
    }
    if ($Action -eq 'Begin') {
        if (Test-Path -LiteralPath $journalPath) {
            $pending = Read-Journal
            if ($pending.phase -eq 'committed') { Clear-Recovery } else { Restore-Transaction $pending }
        }
        elseif (Test-Path -LiteralPath $transaction) { throw "Incomplete recovery preparation exists in '$transaction'. Inspect the setup log before retrying." }
        $plan = Test-InstallPlan
        $newFiles = $plan.NewFiles; $oldNames = $plan.OldNames; $allNames = $plan.AllNames
        $records = @()
        foreach ($name in $allNames) { $records += @{ kind = 'payload'; relative = $name; path = (Join-Path $target $name) } }
        foreach ($name in @('install-state.ini', 'installed-files.json', 'Uninstall.exe')) { $records += @{ kind = 'metadata'; relative = $name; path = (Join-Path $target $name) } }
        if ($DesktopShortcutPath) { $records += @{ kind = 'desktop'; relative = ''; path = $DesktopShortcutPath } }
        if ($StartMenuShortcutPath) { $records += @{ kind = 'startmenu'; relative = ''; path = $StartMenuShortcutPath } }
        # Prepare/verify every backup before NSIS is allowed to overwrite a byte.
        [void][IO.Directory]::CreateDirectory($transaction)
        $index = 0
        foreach ($record in $records) {
            $record.present = Test-Path -LiteralPath $record.path -PathType Leaf
            $record.backup = ''; $record.sha256 = ''
            if ($record.present) {
                Assert-UnlockedPayloadFile $record.path
                $record.backup = "$index.bin"
                $record.sha256 = (Get-FileHash -LiteralPath $record.path -Algorithm SHA256).Hash
                Copy-Item -LiteralPath $record.path -Destination (Join-Path $transaction $record.backup)
                if ((Get-FileHash -LiteralPath (Join-Path $transaction $record.backup) -Algorithm SHA256).Hash -ne $record.sha256) { throw 'Backup copy did not match its source.' }
            }
            $index++
        }
        Copy-Item -LiteralPath $PayloadManifestPath -Destination (Join-Path $transaction 'new-payload.json')
        $state = @{ schema = 1; appId = $AppId; target = $target; targetPresent = (Test-Path -LiteralPath $target); phase = 'prepared';
            files = @($records); oldNames = @($oldNames); newNames = @($newFiles | ForEach-Object { $_.RelativePath }); registry = (Get-RegistrySnapshot) }
        Write-Journal $state
        [void](Read-Journal)
        Write-SetupMessage 'Verified rollback backup prepared. Installing application files.'
        exit 0
    }
    $state = Read-Journal
    $newFiles = @(Read-OwnedFileManifest (Join-Path $transaction 'new-payload.json') $target)
    $newManifest = Get-Content -LiteralPath (Join-Path $transaction 'new-payload.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $newNames = New-Object 'Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($file in $newFiles) {
        [void]$newNames.Add($file.RelativePath)
        if (-not (Test-Path -LiteralPath $file.FullPath -PathType Leaf)) { throw "Installed payload is incomplete: $($file.RelativePath)" }
        if ($null -ne $newManifest.PSObject.Properties['sha256']) {
            $expectedHash = $newManifest.sha256.PSObject.Properties[$file.RelativePath]
            if ($null -eq $expectedHash -or $expectedHash.Value -notmatch '\A[A-Fa-f0-9]{64}\z' -or
                (Get-FileHash -LiteralPath $file.FullPath -Algorithm SHA256).Hash -ne $expectedHash.Value) { throw "Installed payload hash mismatch: $($file.RelativePath)" }
        }
    }
    foreach ($entry in $state.files | Where-Object { $_.kind -eq 'payload' -and -not $newNames.Contains($_.relative) }) { Assert-UnlockedPayloadFile $entry.path }
    foreach ($entry in $state.files | Where-Object { $_.kind -eq 'payload' -and -not $newNames.Contains($_.relative) }) {
        if (Test-Path -LiteralPath $entry.path) { Remove-Item -LiteralPath $entry.path -Force }
    }
    $state.phase = 'committed'
    Write-Journal $state
    try { Clear-Recovery } catch { Write-SetupMessage ('Installation completed; recovery cleanup deferred: ' + $_.Exception.Message) }
    Write-SetupMessage 'Installation transaction committed. Local profiles, extensions and settings were preserved.'
    exit 0
}
catch {
    $message = "Setup $Action failed: $($_.Exception.Message)"
    Write-Output $message
    Write-FailureReason -Path $ReasonPath -Reason $_.Exception.Message
    if ($LogPath) { Add-Content -LiteralPath $LogPath -Value ((Get-Date -Format o) + ' ' + $message) -Encoding UTF8 -ErrorAction SilentlyContinue }
    if ($Action -eq 'Begin' -and -not (Test-Path -LiteralPath $journalPath)) {
        try { Clear-Recovery } catch { }
    }
    exit 1
}
