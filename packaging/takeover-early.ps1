# Corion 5.0 replaces the tester app (Corion Early / Beta / Alpha, install id CorionEarly).
# Runs after a successful Corion install. Once, only while the old app is still registered:
#   1. copies its data (%LOCALAPPDATA%\CorionEarly) to Corion's (%LOCALAPPDATA%\Corion); an existing Corion data
#      folder is renamed to Corion-before-5.0-<time> first, so nothing is lost; the old folder stays as a backup;
#   2. runs the old app's own silent uninstaller (it keeps user data) so its shortcuts and Apps entry go.
# Never fails the install: anything that can't be done is logged and left as it was.
param([string]$LogPath, [string]$InstallDirectory, [string]$LocalData = [Environment]::GetFolderPath('LocalApplicationData'),
    [string]$RegistryKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\CorionEarly')
$ErrorActionPreference = 'Stop'

function Write-Step([string]$Message) {
    $line = 'Corion Alpha takeover: ' + $Message
    Write-Output $line
    if ($LogPath) { try { Add-Content -LiteralPath $LogPath -Value ((Get-Date -Format s) + ' ' + $line) -Encoding UTF8 } catch { } }
}

try {
    $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey('CurrentUser', 'Registry64')
    $key = $base.OpenSubKey($RegistryKey)
    if (-not $key) { Write-Step 'no older tester install.'; exit 0 }
    $oldApp = [string]$key.GetValue('InstallLocation', '')
    $key.Dispose()
    $oldApp = $oldApp.TrimEnd('\')
    if (-not $oldApp -or -not (Test-Path -LiteralPath (Join-Path $oldApp 'Uninstall.exe') -PathType Leaf)) { Write-Step 'older install has no uninstaller; left as is.'; exit 0 }

    # Both apps must be closed: their data is copied and the old one is removed.
    $folders = @($oldApp, $InstallDirectory) | Where-Object { $_ } | ForEach-Object { $_.TrimEnd('\') + '\' }
    $running = Get-Process -ErrorAction SilentlyContinue | Where-Object { $path = $_.Path; $path -and ($folders | Where-Object { $path.StartsWith($_, [StringComparison]::OrdinalIgnoreCase) }) }
    if ($running) { Write-Step 'Corion or Corion Alpha is open; close it and run setup again to move Alpha over.'; exit 0 }

    $source = Join-Path $LocalData 'CorionEarly'
    $target = Join-Path $LocalData 'Corion'
    if (Test-Path -LiteralPath $source -PathType Container) {
        if (Test-Path -LiteralPath $target) {
            $aside = Join-Path $LocalData ('Corion-before-5.0-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
            Move-Item -LiteralPath $target -Destination $aside
            Write-Step "earlier Corion data kept in $aside."
        }
        & robocopy.exe $source $target /E /COPY:DAT /DCOPY:DAT /R:1 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
        if ($LASTEXITCODE -ge 8) { throw "copying Alpha's data failed (robocopy $LASTEXITCODE)." }
        Write-Step "Alpha's tabs, settings and logins copied; the old folder stays as a backup ($source)."
    }
    else { Write-Step 'Alpha has no data folder; nothing to copy.' }

    # The old app's own uninstaller keeps every profile and data folder. Not run in place (_?=): there it can't delete
    # itself and stops before clearing its Apps entry (6 Dec 2026). It copies itself to Temp and returns at once, so
    # wait for its Apps entry to go.
    Start-Process -FilePath (Join-Path $oldApp 'Uninstall.exe') -ArgumentList '/S' | Out-Null
    $deadline = (Get-Date).AddMinutes(3)
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 500
        $left = $base.OpenSubKey($RegistryKey); if (-not $left) { break }; $left.Dispose()
    }
    if ($base.OpenSubKey($RegistryKey)) { Write-Step "the old app's uninstaller didn't finish; remove Corion Alpha in Windows Settings."; exit 0 }
    # Its uninstaller only knows its own first name: shortcuts renamed by later builds ("Corion Beta", "Corion Alpha")
    # stay behind pointing at nothing. Remove only links whose target is inside the old app folder.
    $shell = New-Object -ComObject WScript.Shell
    foreach ($folder in @([Environment]::GetFolderPath('Desktop'), [Environment]::GetFolderPath('Programs'))) {
        foreach ($link in @(Get-ChildItem -LiteralPath $folder -Filter 'Corion *.lnk' -Recurse -Depth 1 -ErrorAction SilentlyContinue)) {
            $pointsAt = $shell.CreateShortcut($link.FullName).TargetPath
            if ($pointsAt -and $pointsAt.StartsWith($oldApp + '\', [StringComparison]::OrdinalIgnoreCase)) {
                Remove-Item -LiteralPath $link.FullName -Force
                if ($link.Directory.FullName -ne $folder -and -not (Get-ChildItem -LiteralPath $link.Directory.FullName -Force)) { Remove-Item -LiteralPath $link.Directory.FullName -Force }
            }
        }
    }
    # Files the old build didn't install itself (extra language files) stay behind; remove the empty folder only.
    if (-not (Get-ChildItem -LiteralPath $oldApp -Force -ErrorAction SilentlyContinue)) { Remove-Item -LiteralPath $oldApp -Force -ErrorAction SilentlyContinue }
    Write-Step 'old Corion Alpha app removed.'
}
catch { Write-Step ('stopped: ' + $_.Exception.Message) }
exit 0
