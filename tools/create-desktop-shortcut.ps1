#Requires -Version 5.1
[CmdletBinding()]
param(
    # Override this for a Visual Studio, Release, or published output folder.
    [Parameter(Position = 0)]
    [string]$ExecutablePath,
    # Explicitly switch existing launchers from the per-user installation to
    # this development build without replacing the installed app or installer.
    [switch]$RefreshInstalledShortcuts,
    # Existing copies outside the Windows Desktop/Start Menu/taskbar locations.
    [string[]]$AdditionalShortcutPaths = @()
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path -Parent $PSScriptRoot

if ([string]::IsNullOrWhiteSpace($ExecutablePath)) {
    $ExecutablePath = Join-Path $repositoryRoot 'bin\Debug\net10.0-windows10.0.19041.0\win-x64\Corion.exe'
}

if (-not (Test-Path -LiteralPath $ExecutablePath -PathType Leaf)) {
    throw "Corion.exe was not found at '$ExecutablePath'. Run run.bat or build Corion.csproj first, then run this script again."
}

$resolvedExecutable = (Resolve-Path -LiteralPath $ExecutablePath).ProviderPath
$iconPath = Join-Path $repositoryRoot 'assets\brand\corion.ico'
if (-not (Test-Path -LiteralPath $iconPath -PathType Leaf)) {
    throw "The Corion shortcut icon is missing: '$iconPath'."
}

# Uses the real Windows Desktop location, including a redirected OneDrive Desktop.
$desktopPath = [Environment]::GetFolderPath([Environment+SpecialFolder]::DesktopDirectory)
if ([string]::IsNullOrWhiteSpace($desktopPath) -or -not (Test-Path -LiteralPath $desktopPath -PathType Container)) {
    throw 'Windows did not provide an existing Desktop folder for this user.'
}

$shortcutPath = Join-Path $desktopPath 'Corion.lnk'
$repositoryPrefix = [IO.Path]::GetFullPath($repositoryRoot).TrimEnd([char[]]@('\', '/')) + [IO.Path]::DirectorySeparatorChar
$installedExecutable = Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)) 'Programs\Corion\Corion.exe'
$taskbarPath = Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::ApplicationData)) 'Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar'
$shortcutUpdateErrors = @()
Add-Type -Path (Join-Path $repositoryRoot 'packaging\WindowsShortcutIdentity.cs')
$shortcutShell = $null
$shortcut = $null

function Save-ShortcutBackup([string]$Path) {
    $backupDirectory = Join-Path $repositoryRoot 'obj\shortcut-backups'
    [void][IO.Directory]::CreateDirectory($backupDirectory)
    $backupPath = Join-Path $backupDirectory (([Guid]::NewGuid().ToString('N')) + '-' + [IO.Path]::GetFileName($Path))
    Copy-Item -LiteralPath $Path -Destination $backupPath
    Write-Output "Previous shortcut saved: $backupPath"
}

try {
    $shortcutShell = New-Object -ComObject WScript.Shell
    $shortcut = $shortcutShell.CreateShortcut($shortcutPath)
    if ((Test-Path -LiteralPath $shortcutPath -PathType Leaf) -and
        -not [string]::Equals($shortcut.TargetPath, $resolvedExecutable, [StringComparison]::OrdinalIgnoreCase)) {
        Save-ShortcutBackup $shortcutPath
    }
    $shortcut.TargetPath = $resolvedExecutable
    $shortcut.Arguments = ''
    $shortcut.WorkingDirectory = Split-Path -Parent $resolvedExecutable
    $shortcut.IconLocation = "$iconPath,0"
    $shortcut.Description = 'Corion browser development shell'
    $shortcut.WindowStyle = 1
    $shortcut.Save()
    if (-not [Corion.WindowsIntegration.ShortcutIdentity]::SetAppId($shortcutPath, $resolvedExecutable, 'CoritexStudio.Corion')) {
        throw 'Could not assign the Corion desktop shortcut identity.'
    }

    Write-Output "Created desktop shortcut: $shortcutPath"
    Write-Output "Target: $resolvedExecutable"

    # Refresh only identified Corion launchers; do not create/remove taskbar pins.
    $existingShortcutPaths = @()
    if (Test-Path -LiteralPath $taskbarPath -PathType Container) {
        $pinnedShortcuts = @(Get-ChildItem -LiteralPath $taskbarPath -Filter 'Corion*.lnk' -File)
        if ($pinnedShortcuts.Count -eq 0) {
            Write-Output "No existing Corion taskbar shortcuts found: $taskbarPath"
        }

        $existingShortcutPaths += @($pinnedShortcuts | ForEach-Object { $_.FullName })
    }
    else {
        Write-Output "No existing taskbar shortcut folder found: $taskbarPath"
    }
    if ($RefreshInstalledShortcuts) {
        $startMenuShortcut = Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::ApplicationData)) 'Microsoft\Windows\Start Menu\Programs\Corion\Corion.lnk'
        if (Test-Path -LiteralPath $startMenuShortcut -PathType Leaf) {
            $existingShortcutPaths += $startMenuShortcut
        }
        $existingShortcutPaths += @(Get-ChildItem -LiteralPath $desktopPath -Filter 'Corion*.lnk' -File | ForEach-Object { $_.FullName })
    }
    $existingShortcutPaths += $AdditionalShortcutPaths

    foreach ($existingShortcutPath in ($existingShortcutPaths | Select-Object -Unique)) {
        if ([string]::Equals([IO.Path]::GetFullPath($existingShortcutPath), $shortcutPath, [StringComparison]::OrdinalIgnoreCase)) {
            continue
        }
        if (-not (Test-Path -LiteralPath $existingShortcutPath -PathType Leaf) -or
            -not [string]::Equals([IO.Path]::GetExtension($existingShortcutPath), '.lnk', [StringComparison]::OrdinalIgnoreCase)) {
            throw "An existing .lnk file is required: '$existingShortcutPath'."
        }
        $existingShortcutPath = (Resolve-Path -LiteralPath $existingShortcutPath).ProviderPath
        $existingShortcut = $null
        try {
            $existingShortcut = $shortcutShell.CreateShortcut($existingShortcutPath)
            $existingTarget = [Environment]::ExpandEnvironmentVariables($existingShortcut.TargetPath)
            if ([string]::IsNullOrWhiteSpace($existingTarget) -or -not [IO.Path]::IsPathRooted($existingTarget)) {
                Write-Output "Skipped shortcut with no absolute executable target: $existingShortcutPath"
                continue
            }

            $existingTarget = [IO.Path]::GetFullPath($existingTarget)
            if (-not [string]::Equals([IO.Path]::GetFileName($existingTarget), 'Corion.exe', [StringComparison]::OrdinalIgnoreCase)) {
                Write-Output "Skipped shortcut whose target is not Corion.exe: $existingShortcutPath"
                continue
            }
            $targetsChosenBuild = [string]::Equals($existingTarget, $resolvedExecutable, [StringComparison]::OrdinalIgnoreCase)
            $targetsRepository = $existingTarget.StartsWith($repositoryPrefix, [StringComparison]::OrdinalIgnoreCase)
            $targetsInstalledApp = [string]::Equals($existingTarget, $installedExecutable, [StringComparison]::OrdinalIgnoreCase)
            if (-not $targetsChosenBuild -and -not ($RefreshInstalledShortcuts -and ($targetsRepository -or $targetsInstalledApp))) {
                Write-Output "Skipped shortcut targeting another build: $existingShortcutPath"
                continue
            }

            if (-not $targetsChosenBuild) { Save-ShortcutBackup $existingShortcutPath }

            $existingShortcut.TargetPath = $resolvedExecutable
            # Preserve intentional launch arguments on existing shortcuts.
            $existingShortcut.WorkingDirectory = Split-Path -Parent $resolvedExecutable
            $existingShortcut.IconLocation = "$iconPath,0"
            $existingShortcut.Description = 'Corion browser development shell'
            $existingShortcut.WindowStyle = 1
            $existingShortcut.Save()
            if (-not [Corion.WindowsIntegration.ShortcutIdentity]::SetAppId($existingShortcutPath, $resolvedExecutable, 'CoritexStudio.Corion')) {
                throw 'Could not assign the Corion shortcut identity.'
            }
            Write-Output "Refreshed existing shortcut: $existingShortcutPath"
        }
        catch {
            $shortcutUpdateErrors += $existingShortcutPath
            Write-Warning "Could not refresh shortcut '$existingShortcutPath': $($_.Exception.Message)"
        }
        finally {
            if ($null -ne $existingShortcut) {
                [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($existingShortcut)
            }
        }
    }
}
finally {
    if ($null -ne $shortcut) {
        [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shortcut)
    }
    if ($null -ne $shortcutShell) {
        [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shortcutShell)
    }
}

if ($shortcutUpdateErrors.Count -gt 0) {
    throw "The desktop shortcut was created, but $($shortcutUpdateErrors.Count) existing shortcut(s) could not be refreshed. See the warnings above."
}

# Publish saved destinations for the closed-app menu. This mode never starts
# Chromium or opens a window; older executables do not support the command.
$buildVersion = $null
$versionText = (Get-Item -LiteralPath $resolvedExecutable).VersionInfo.FileVersion
if ([Version]::TryParse($versionText, [ref]$buildVersion) -and $buildVersion -ge [Version]'0.64.0.0') {
    $menuPublisher = Start-Process -FilePath $resolvedExecutable -ArgumentList '--corion-task=refresh-taskbar' `
        -WorkingDirectory (Split-Path -Parent $resolvedExecutable) -WindowStyle Hidden -PassThru
    try {
        if (-not $menuPublisher.WaitForExit(20000)) {
            throw 'The taskbar registration helper did not finish within 20 seconds. Check %LOCALAPPDATA%\Corion\Shell\crash.log.'
        }
        if ($menuPublisher.ExitCode -ne 0) {
            throw "Windows taskbar registration returned exit code $($menuPublisher.ExitCode). Check %LOCALAPPDATA%\Corion\Shell\crash.log."
        }
        Write-Output 'Published Corion taskbar menu without opening the browser.'
    }
    finally { $menuPublisher.Dispose() }
}
