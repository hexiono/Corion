#Requires -Version 5.1
[CmdletBinding()]
param(
    [string]$ManifestPath = (Join-Path $PSScriptRoot 'runtime-manifest.json'),
    [switch]$CheckOnly,
    [string]$LogPath
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
$transcriptStarted = $false
if ($LogPath) {
    try { [void](Start-Transcript -LiteralPath $LogPath -Append -ErrorAction Stop); $transcriptStarted = $true }
    catch { Write-Output ('Setup log unavailable: ' + $_.Exception.Message) }
}

function Get-DotNetLocations {
    $locations = @()
    foreach ($view in @([Microsoft.Win32.RegistryView]::Registry64, [Microsoft.Win32.RegistryView]::Registry32)) {
        $baseKey = $null
        $key = $null
        try {
            $baseKey = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, $view)
            $key = $baseKey.OpenSubKey('SOFTWARE\dotnet\Setup\InstalledVersions\x64')
            if ($null -ne $key) {
                $location = [string]$key.GetValue('InstallLocation', '')
                if (-not [string]::IsNullOrWhiteSpace($location) -and [IO.Path]::IsPathRooted($location)) {
                    $locations += $location
                }
            }
        }
        catch [System.Security.SecurityException] { }
        catch [System.UnauthorizedAccessException] { }
        finally {
            if ($null -ne $key) { $key.Dispose() }
            if ($null -ne $baseKey) { $baseKey.Dispose() }
        }
    }

    # ProgramW6432 remains the native Program Files path in a 32-bit process.
    $nativeProgramFiles = [Environment]::GetEnvironmentVariable('ProgramW6432')
    if ([string]::IsNullOrWhiteSpace($nativeProgramFiles) -and [Environment]::Is64BitProcess) {
        $nativeProgramFiles = [Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFiles)
    }
    if (-not [string]::IsNullOrWhiteSpace($nativeProgramFiles)) {
        $locations += (Join-Path $nativeProgramFiles 'dotnet')
    }
    return @($locations | Select-Object -Unique)
}

function Get-FrameworkVersion {
    param([string]$Location, [string]$Framework, [string]$RequiredFile, [version]$MinimumVersion, [switch]$All)

    $frameworkDirectory = Join-Path (Join-Path $Location 'shared') $Framework
    if (-not (Test-Path -LiteralPath $frameworkDirectory -PathType Container)) { return $null }
    $versions = @()
    foreach ($directory in @(Get-ChildItem -LiteralPath $frameworkDirectory -Directory -ErrorAction SilentlyContinue)) {
        $candidate = $null
        if ([version]::TryParse($directory.Name, [ref]$candidate) -and
            $candidate.Major -eq $MinimumVersion.Major -and $candidate.Minor -eq $MinimumVersion.Minor -and $candidate -ge $MinimumVersion -and
            (Test-Path -LiteralPath (Join-Path $directory.FullName $RequiredFile) -PathType Leaf)) {
            $versions += $candidate
        }
    }
    $sortedVersions = @($versions | Sort-Object -Descending)
    if ($All) { return $sortedVersions }
    return ($sortedVersions | Select-Object -First 1)
}

function Get-DesktopCoreRequirement {
    param([string]$Location, [version]$DesktopVersion)

    # Missing or unreadable metadata conservatively requires the desktop patch.
    $requiredVersion = $DesktopVersion
    $desktopDirectory = Join-Path (Join-Path (Join-Path $Location 'shared') 'Microsoft.WindowsDesktop.App') $DesktopVersion.ToString()
    $configurationPath = Join-Path $desktopDirectory 'Microsoft.WindowsDesktop.App.runtimeconfig.json'
    if (-not (Test-Path -LiteralPath $configurationPath -PathType Leaf)) { return $requiredVersion }
    try {
        $configuration = Get-Content -LiteralPath $configurationPath -Raw -Encoding UTF8 | ConvertFrom-Json
        $runtimeOptions = $configuration.runtimeOptions
        $frameworks = @()
        $singleFramework = $runtimeOptions.PSObject.Properties['framework']
        $multipleFrameworks = $runtimeOptions.PSObject.Properties['frameworks']
        if ($null -ne $singleFramework) { $frameworks += $singleFramework.Value }
        if ($null -ne $multipleFrameworks) { $frameworks += @($multipleFrameworks.Value) }
        foreach ($framework in $frameworks) {
            if ($framework.name -ne 'Microsoft.NETCore.App') { continue }
            $candidate = $null
            if ([version]::TryParse([string]$framework.version, [ref]$candidate)) {
                if ($candidate.Major -ne $DesktopVersion.Major -or $candidate.Minor -ne $DesktopVersion.Minor) { return $null }
                $requiredVersion = $candidate
                break
            }
        }
    }
    catch { }
    return $requiredVersion
}

function Get-DotNetCompatibility {
    param([version]$MinimumVersion)

    foreach ($location in @(Get-DotNetLocations)) {
        if (-not (Test-Path -LiteralPath (Join-Path $location 'dotnet.exe') -PathType Leaf)) { continue }
        $desktopVersions = @(Get-FrameworkVersion -Location $location -Framework 'Microsoft.WindowsDesktop.App' `
            -RequiredFile 'PresentationFramework.dll' -MinimumVersion $MinimumVersion -All)
        # The app host rolls to the highest available Desktop patch; it does
        # not promise a fallback to an older Desktop when Core is incomplete.
        $desktop = $desktopVersions | Select-Object -First 1
        if ($null -eq $desktop) { continue }
        $coreMinimum = Get-DesktopCoreRequirement -Location $location -DesktopVersion $desktop
        if ($null -eq $coreMinimum) { continue }
        if ($coreMinimum -lt $MinimumVersion) { $coreMinimum = $MinimumVersion }
        $core = Get-FrameworkVersion -Location $location -Framework 'Microsoft.NETCore.App' `
            -RequiredFile 'coreclr.dll' -MinimumVersion $coreMinimum
        if ($null -ne $core) {
            return [pscustomobject]@{ Compatible = $true; DesktopVersion = $desktop; CoreVersion = $core }
        }
    }
    return [pscustomobject]@{ Compatible = $false; DesktopVersion = $null; CoreVersion = $null }
}

function Get-VcCompatibility {
    param([version]$MinimumVersion)

    $installedVersion = $null
    foreach ($view in @([Microsoft.Win32.RegistryView]::Registry64, [Microsoft.Win32.RegistryView]::Registry32)) {
        $baseKey = $null
        $key = $null
        try {
            $baseKey = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, $view)
            $key = $baseKey.OpenSubKey('SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64')
            if ($null -eq $key -or [int]$key.GetValue('Installed', 0) -ne 1) { continue }
            $versionText = ([string]$key.GetValue('Version', '')).TrimStart([char[]]@('v', 'V'))
            $candidate = $null
            if (-not [version]::TryParse($versionText, [ref]$candidate)) {
                $candidate = New-Object version ([int]$key.GetValue('Major', 0)), ([int]$key.GetValue('Minor', 0)), `
                    ([int]$key.GetValue('Bld', 0)), ([int]$key.GetValue('Rbld', 0))
            }
            if ($null -eq $installedVersion -or $candidate -gt $installedVersion) { $installedVersion = $candidate }
        }
        catch [System.Security.SecurityException] { }
        catch [System.UnauthorizedAccessException] { }
        finally {
            if ($null -ne $key) { $key.Dispose() }
            if ($null -ne $baseKey) { $baseKey.Dispose() }
        }
    }
    return [pscustomobject]@{
        Compatible = ($null -ne $installedVersion -and $installedVersion -ge $MinimumVersion)
        Version = $installedVersion
    }
}

function Test-MicrosoftDownloadUri {
    param([uri]$Uri)

    return ($Uri.IsAbsoluteUri -and $Uri.Scheme -eq 'https' -and [string]::IsNullOrEmpty($Uri.UserInfo) -and
        $Uri.Port -eq 443 -and $Uri.DnsSafeHost -in @(
            'builds.dotnet.microsoft.com', 'download.visualstudio.microsoft.com',
            'download.microsoft.com', 'dotnetcli.azureedge.net', 'aka.ms'
        ))
}

function Get-VerifiedInstaller {
    param($Dependency, [string]$Destination)

    $downloadUri = [uri]$Dependency.url
    if (-not (Test-MicrosoftDownloadUri -Uri $downloadUri)) { throw 'Prerequisite URL is not an approved HTTPS Microsoft download.' }
    $expectedHash = [string]$Dependency.sha512
    if ($expectedHash -notmatch '\A[0-9a-fA-F]{128}\z') { throw 'Prerequisite manifest has an invalid SHA-512 digest.' }

    $previousProtocol = [Net.ServicePointManager]::SecurityProtocol
    try {
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        $ProgressPreference = 'SilentlyContinue'
        $response = Invoke-WebRequest -Uri $downloadUri -OutFile $Destination -PassThru -UseBasicParsing `
            -MaximumRedirection 10 -TimeoutSec 180
        if (-not (Test-MicrosoftDownloadUri -Uri $response.BaseResponse.ResponseUri)) {
            throw 'Prerequisite download redirected outside approved HTTPS Microsoft download hosts.'
        }
    }
    finally { [Net.ServicePointManager]::SecurityProtocol = $previousProtocol }

    $actualHash = (Get-FileHash -LiteralPath $Destination -Algorithm SHA512).Hash
    if (-not [string]::Equals($actualHash, $expectedHash, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Prerequisite SHA-512 verification failed. The downloaded installer will not run.'
    }
    $signature = Get-AuthenticodeSignature -LiteralPath $Destination
    if ($signature.Status -ne 'Valid' -or $null -eq $signature.SignerCertificate -or
        $signature.SignerCertificate.Subject -notmatch '(^|,\s*)O=Microsoft Corporation(,|$)') {
        throw 'Prerequisite Authenticode verification failed. A valid Microsoft Corporation signature is required.'
    }
}

function Invoke-MicrosoftInstaller {
    param([string]$Path)

    $process = Start-Process -FilePath $Path -ArgumentList @('/install', '/quiet', '/norestart') `
        -Verb RunAs -WindowStyle Hidden -Wait -PassThru
    try {
        $process.Refresh()
        $result = $process.ExitCode
        if ($result -notin @(0, 3010)) { throw "Microsoft prerequisite installer failed with exit code $result." }
        return $result
    }
    finally { $process.Dispose() }
}

$temporaryDirectory = $null
$downloadedFiles = @()
$scriptExitCode = 1
try {
    if (-not [Environment]::Is64BitOperatingSystem) { throw 'Corion requires 64-bit Windows.' }
    $manifest = Get-Content -LiteralPath $ManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $dotnetMinimum = [version]$manifest.dotnet.minimumVersion
    $vcMinimum = [version]$manifest.vcRedist.minimumVersion
    # The runtime channel comes from the manifest, which build-installer.ps1 derives from the
    # project's target framework (net10.0 since 4.0). Hardcoding 8.0 rejected every 4.x manifest.
    if ($dotnetMinimum.Major -lt 8 -or $vcMinimum.Major -ne 14) {
        throw 'Prerequisite manifest must target .NET 8.0 or later and Visual C++ v14.'
    }
    $dotnetChannel = "$($dotnetMinimum.Major).$($dotnetMinimum.Minor)"
    $dotnet = Get-DotNetCompatibility -MinimumVersion $dotnetMinimum
    $vc = Get-VcCompatibility -MinimumVersion $vcMinimum
    if ($dotnet.Compatible) {
        Write-Output "Compatible .NET x64: Desktop $($dotnet.DesktopVersion), Core $($dotnet.CoreVersion)."
    }
    else { Write-Output "Missing .NET Desktop and Core $dotnetChannel x64 runtime, minimum $dotnetMinimum." }
    if ($vc.Compatible) { Write-Output "Compatible Visual C++ x64: $($vc.Version)." }
    else { Write-Output "Missing compatible Visual C++ x64 runtime, minimum $vcMinimum." }

    if ($dotnet.Compatible -and $vc.Compatible) { $scriptExitCode = 0 }
    elseif ($CheckOnly) {
        Write-Output 'Prerequisite check failed. No downloads or installations were performed.'
        $scriptExitCode = 1
    }
    else {
        $temporaryDirectory = Join-Path ([IO.Path]::GetTempPath()) ('CorionPrerequisites-' + [guid]::NewGuid().ToString('N'))
        [void][IO.Directory]::CreateDirectory($temporaryDirectory)
        $restartNeeded = $false
        if (-not $dotnet.Compatible) {
            Write-Output "Downloading Microsoft .NET Desktop Runtime $($manifest.dotnet.version) x64."
            $installerPath = Join-Path $temporaryDirectory 'windowsdesktop-runtime-x64.exe'
            $downloadedFiles += $installerPath
            Get-VerifiedInstaller -Dependency $manifest.dotnet -Destination $installerPath
            Write-Output 'Installing Microsoft .NET Desktop Runtime. Windows may request administrator approval.'
            $result = Invoke-MicrosoftInstaller -Path $installerPath
            if ($result -eq 3010) { $restartNeeded = $true }
            elseif (-not (Get-DotNetCompatibility -MinimumVersion $dotnetMinimum).Compatible) {
                throw 'Microsoft .NET installation returned success, but compatible x64 Desktop and Core runtimes were not found.'
            }
        }
        if (-not $vc.Compatible) {
            Write-Output "Downloading Microsoft Visual C++ Runtime $($manifest.vcRedist.version) x64."
            $installerPath = Join-Path $temporaryDirectory 'vc-redist-x64.exe'
            $downloadedFiles += $installerPath
            Get-VerifiedInstaller -Dependency $manifest.vcRedist -Destination $installerPath
            Write-Output 'Installing Microsoft Visual C++ Runtime. Windows may request administrator approval.'
            $result = Invoke-MicrosoftInstaller -Path $installerPath
            if ($result -eq 3010) { $restartNeeded = $true }
            elseif (-not (Get-VcCompatibility -MinimumVersion $vcMinimum).Compatible) {
                throw 'Microsoft Visual C++ installation returned success, but a compatible x64 runtime was not found.'
            }
        }
        if ($restartNeeded) {
            Write-Output 'Prerequisites installed. Restart Windows before launching Corion.'
            $scriptExitCode = 3010
        }
        else {
            Write-Output 'Corion prerequisites are ready.'
            $scriptExitCode = 0
        }
    }
}
catch {
    Write-Error -Message ('Corion prerequisites: ' + $_.Exception.Message) -ErrorAction Continue
    $scriptExitCode = 1
}
finally {
    if ($transcriptStarted) { [void](Stop-Transcript -ErrorAction SilentlyContinue) }
    # Delete only the two known downloads; do not recurse through temporary paths.
    foreach ($downloadedFile in $downloadedFiles) {
        Remove-Item -LiteralPath $downloadedFile -Force -ErrorAction SilentlyContinue
    }
    if ($null -ne $temporaryDirectory) {
        try { [IO.Directory]::Delete($temporaryDirectory, $false) }
        catch [System.IO.IOException] { }
        catch [System.UnauthorizedAccessException] { }
    }
}
exit $scriptExitCode
