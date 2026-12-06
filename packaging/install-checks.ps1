#Requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$InstallDirectory,
    [Parameter(Mandatory = $true)][ValidateSet('Corion', 'CorionEarly', 'CorionInstallerSmoke')][string]$AppId,
    [switch]$Uninstall,
    [switch]$PrepareUpgrade,
    [string]$PayloadManifestPath,
    [string]$LogPath,
    [string]$ReasonPath,
    [switch]$LibraryOnly
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if (-not ('CorionReparseTag' -as [type])) {
    # Setup runs this script with the current directory set to NSIS's plugin folder,
    # which contains NSIS's own System.dll. The C# compiler resolves "System.dll" from
    # the current directory first, so compile from $PSHOME instead (4.30 r2 failed here).
    $compileDirectory = [Environment]::CurrentDirectory
    [Environment]::CurrentDirectory = $PSHOME
    try {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class CorionReparseTag {
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FindData {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
        public uint SizeHigh, SizeLow, Reserved0, Reserved1;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string ShortName;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindFirstFileW(string path, out FindData data);
    [DllImport("kernel32.dll")]
    private static extern bool FindClose(IntPtr handle);
    // Reparse tag of the entry itself (dwReserved0): 0 if it has none, -1 if it cannot be read.
    public static long Get(string path) {
        FindData data;
        IntPtr handle = FindFirstFileW(path, out data);
        if (handle == new IntPtr(-1)) return -1;
        FindClose(handle);
        if ((data.Attributes & 0x400) == 0) return 0;
        return data.Reserved0;
    }
}
'@
    }
    finally { [Environment]::CurrentDirectory = $compileDirectory }
}

# True for real links: junctions, symlinks, mount points and any unknown reparse point.
# Cloud-file placeholders (OneDrive Files On-Demand and other sync providers, tags
# IO_REPARSE_TAG_CLOUD and CLOUD_1..CLOUD_F = 0x9000x01A) are ordinary folders and files
# to every program, so a OneDrive Desktop or Documents folder passes.
function Test-LinkItem {
    param([IO.FileSystemInfo]$Item)

    if (($Item.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0) { return $false }
    $tag = [CorionReparseTag]::Get($Item.FullName.TrimEnd('\'))
    if ($tag -lt 0) { return $true }
    # Decimal on purpose: PowerShell 5.1 reads 0x9000001A as a negative Int32.
    return (($tag -band [long]4294905855) -ne [long]2415919130)  # mask 0xFFFF0FFF, tag 0x9000001A
}

# Setup shows this one line to the user, so it names the real cause and the full path.
# UTF-16LE without a BOM: NSIS reads it with FileReadUTF16LE.
function Write-FailureReason {
    param([string]$Path, [string]$Reason)
    if (-not $Path) { return }
    try {
        $line = ($Reason -replace '[
]+', ' ').Trim()
        [IO.File]::WriteAllText($Path, $line, (New-Object Text.UnicodeEncoding($false, $false)))
    }
    catch { }
}

function Assert-OrdinaryDirectoryPath {
    param([string]$Path)

    $ancestor = $Path
    while (-not [string]::IsNullOrEmpty($ancestor)) {
        if (Test-Path -LiteralPath $ancestor) {
            $item = Get-Item -LiteralPath $ancestor -Force
            if (-not $item.PSIsContainer -or (Test-LinkItem $item)) {
                if (-not $item.PSIsContainer) { throw "This path is a file, not a folder: '$ancestor'." }
                throw "This folder is a junction, symbolic link or mount point, which setup does not follow: '$ancestor'."
            }
        }
        $parent = Split-Path -Parent $ancestor
        if ($parent -eq $ancestor) { break }
        $ancestor = $parent
    }
}

function Read-OwnedFileManifest {
    param([string]$Path, [string]$TargetDirectory)

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "The owned-file manifest is missing: '$Path'. This installation cannot be updated or uninstalled safely."
    }
    $manifest = Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($null -eq $manifest -or $null -eq $manifest.PSObject.Properties['appId'] -or
        $manifest.appId -isnot [string] -or $manifest.appId -cne $AppId -or
        $null -eq $manifest.PSObject.Properties['files'] -or $manifest.files -isnot [Array]) {
        throw "The owned-file manifest must identify '$AppId' and contain an array of relative filenames: '$Path'."
    }
    if ($manifest.files.Count -eq 0) { throw "The owned-file manifest contains no payload files: '$Path'." }

    $prefix = $TargetDirectory.TrimEnd('\') + '\'
    $seen = New-Object 'Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    $files = New-Object 'Collections.Generic.List[object]'
    foreach ($entry in $manifest.files) {
        if ($entry -isnot [string] -or [string]::IsNullOrWhiteSpace($entry) -or
            [IO.Path]::IsPathRooted($entry) -or $entry -match '[\x00-\x1F\x7F<>:"|?*]') {
            throw "An owned-file manifest entry is not a safe relative filename: '$Path'."
        }
        $relativePath = $entry.Replace('/', '\')
        foreach ($component in @($relativePath.Split([char]'\'))) {
            if ([string]::IsNullOrEmpty($component) -or $component -in @('.', '..') -or
                $component.EndsWith('.') -or $component.EndsWith(' ') -or
                $component -match '\A(?i:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|\z)') {
                throw "The owned-file manifest contains an unsafe path: '$entry'."
            }
        }
        # These are recovery metadata, managed separately by NSIS. A payload
        # manifest must never authorize their deletion during upgrade cleanup.
        if ($relativePath -in @('install-state.ini', 'installed-files.json', 'Uninstall.exe')) {
            throw "The payload manifest includes a reserved recovery filename: '$entry'."
        }
        if (-not $seen.Add($relativePath)) {
            throw "The owned-file manifest contains duplicate filenames: '$entry'."
        }
        $fullPath = [IO.Path]::GetFullPath((Join-Path $TargetDirectory $relativePath))
        if (-not $fullPath.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
            throw "The owned-file manifest points outside the installation directory: '$entry'."
        }
        Assert-OrdinaryDirectoryPath -Path (Split-Path -Parent $fullPath)
        if (Test-Path -LiteralPath $fullPath) {
            $item = Get-Item -LiteralPath $fullPath -Force
            if ($item.PSIsContainer -or (Test-LinkItem $item)) {
                throw "The payload filename is a directory or link: '$entry'."
            }
        }
        $files.Add([pscustomobject]@{ RelativePath = $relativePath; FullPath = $fullPath })
    }
    return $files.ToArray()
}

function Assert-UnlockedPayloadFile {
    param([string]$Path)

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return }
    $stream = $null
    try {
        $stream = [IO.File]::Open($Path, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::None)
    }
    catch { throw "Close Corion and applications using its installed files before continuing. '$Path' is in use or cannot be accessed." }
    finally { if ($null -ne $stream) { $stream.Dispose() } }
}

function Get-SafeInstallTarget {
    param([string]$InstallDirectory)
    if ($InstallDirectory -notmatch '\A[A-Za-z]:[\\/]' -or $InstallDirectory -match '[\x00-\x1F\x7F<>"|?*]' -or
        $InstallDirectory.Substring(2).Contains(':')) {
        throw "Choose a local absolute installation directory (for example C:\Apps\Corion), not '$InstallDirectory'."
    }
    $target = [IO.Path]::GetFullPath($InstallDirectory).TrimEnd([char[]]@('\', '/'))
    if ($target -eq [IO.Path]::GetPathRoot($target).TrimEnd('\')) {
        throw "A drive root cannot be used as an installation directory: '$target'. Choose a folder inside it."
    }
    foreach ($component in $InstallDirectory.Substring(3).Replace('/', '\').Split([char]'\')) {
        if ($component -in @('.', '..') -or $component.EndsWith('.') -or $component.EndsWith(' ') -or
            $component -match '\A(?i:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|\z)') {
            throw "Choose a directory without reserved names or relative path components: '$InstallDirectory'."
        }
    }
    foreach ($protected in @($env:WINDIR,
        [Environment]::GetFolderPath([Environment+SpecialFolder]::UserProfile),
        [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData),
        [Environment]::GetFolderPath([Environment+SpecialFolder]::ApplicationData),
        [Environment]::GetFolderPath([Environment+SpecialFolder]::DesktopDirectory),
        [Environment]::GetFolderPath([Environment+SpecialFolder]::MyDocuments),
        (Split-Path -Parent ([Environment]::GetFolderPath([Environment+SpecialFolder]::UserProfile))),
        (Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)) 'Programs'))) {
        if ([string]::IsNullOrWhiteSpace($protected)) { continue }
        if ([string]::Equals($target, $protected.TrimEnd('\'), [StringComparison]::OrdinalIgnoreCase)) {
            throw "The installation directory must be a dedicated application folder, not '$target' itself."
        }
    }
    foreach ($protectedTree in @($env:WINDIR, $env:ProgramFiles, ${env:ProgramFiles(x86)}, $env:ProgramW6432, $env:ProgramData,
        $env:PUBLIC,
        (Join-Path ([IO.Path]::GetPathRoot($env:WINDIR)) '$Recycle.Bin'),
        (Join-Path ([IO.Path]::GetPathRoot($env:WINDIR)) 'System Volume Information'),
        (Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)) 'Corion'),
        (Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)) 'CorionEarly'),
        (Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::ApplicationData)) 'Corion'))) {
        if ([string]::IsNullOrWhiteSpace($protectedTree)) { continue }
        if ([string]::Equals($target, $protectedTree, [StringComparison]::OrdinalIgnoreCase) -or
            $target.StartsWith($protectedTree.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
            throw "System, shared application, and Corion browsing-data directories cannot be installation targets: '$target' is inside '$protectedTree'."
        }
    }
    $profile = [Environment]::GetFolderPath([Environment+SpecialFolder]::UserProfile).TrimEnd('\')
    $profilesRoot = (Split-Path -Parent $profile).TrimEnd('\')
    if ($target.StartsWith($profilesRoot + '\', [StringComparison]::OrdinalIgnoreCase) -and
        -not $target.StartsWith($profile + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw "Choose a folder for this Windows account, outside other user profiles: '$target'."
    }
    Assert-OrdinaryDirectoryPath -Path $target
    return $target
}

if ($LibraryOnly) { return }

try {
    if ($Uninstall -and $PrepareUpgrade) { throw 'Uninstall and PrepareUpgrade cannot be used together.' }
    if ($PrepareUpgrade) {
        throw 'Upgrade cleanup must use install-transaction.ps1 so a verified rollback backup is prepared before any installed file changes.'
    }
    $target = Get-SafeInstallTarget $InstallDirectory
    $oldFiles = @()
    if (Test-Path -LiteralPath $target -PathType Container) {
        # File operations below use known relative filenames. Reject nested links
        # before NSIS can follow one while overwriting or deleting an owned file.
        $links = @(Get-ChildItem -LiteralPath $target -Force -Recurse | Where-Object { Test-LinkItem $_ })
        if ($links.Count -gt 0) { throw "Remove linked files/directories from the installation folder before continuing: '$($links[0].FullName)'." }
        $marker = Join-Path $target 'install-state.ini'
        $recognized = (Test-Path -LiteralPath $marker -PathType Leaf) -and
            ((Get-Content -LiteralPath $marker -Raw) -match ('(?m)^AppId=' + [regex]::Escape($AppId) + '\s*$'))
        if (-not $recognized -and ($Uninstall -or @(Get-ChildItem -LiteralPath $target -Force).Count -gt 0)) {
            throw "This folder already contains files and is not a Corion installation: '$target'. Choose an empty or new folder."
        }
        if ($recognized) {
            $oldFiles = @(Read-OwnedFileManifest -Path (Join-Path $target 'installed-files.json') -TargetDirectory $target)
        }
        $lockPaths = New-Object 'Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
        foreach ($file in $oldFiles) { [void]$lockPaths.Add($file.FullPath) }
        foreach ($filename in @('Corion.exe', 'CefSharp.BrowserSubprocess.exe', 'libcef.dll')) {
            [void]$lockPaths.Add((Join-Path $target $filename))
        }
        foreach ($path in $lockPaths) { Assert-UnlockedPayloadFile -Path $path }
    }
    elseif ($Uninstall) { throw "The installation directory no longer exists: '$target'." }

    $message = "Installation directory checked: $target"
    Write-Output $message
    if ($LogPath) { Add-Content -LiteralPath $LogPath -Value ((Get-Date -Format o) + ' ' + $message) -Encoding UTF8 }
    exit 0
}
catch {
    $message = "Corion setup cannot continue: $($_.Exception.Message)"
    Write-Output $message
    Write-FailureReason -Path $ReasonPath -Reason $_.Exception.Message
    if ($LogPath) { Add-Content -LiteralPath $LogPath -Value ((Get-Date -Format o) + ' ' + $message) -Encoding UTF8 -ErrorAction SilentlyContinue }
    exit 1
}
