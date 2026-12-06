#Requires -Version 5.1
[CmdletBinding()]
param(
    [string]$Version,
    # Tester edition, e.g. -Edition Early: installs as its own app ("Corion Early").
    [ValidatePattern('^$|^[A-Za-z]{1,16}$')][string]$Edition = '',
    # Name shown for that edition (app, Apps list, shortcuts) when it differs from the install id,
    # e.g. -Edition Early -EditionLabel Beta: installs over Corion Early (same folder, profile, update
    # channel) and shows as "Corion Beta".
    [ValidatePattern('^$|^[A-Za-z]{1,16}$')][string]$EditionLabel = '',
    [string]$ReleaseName,
    [switch]$TestBuild,
    [string]$FixturePayloadPath
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
$repositoryRoot = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$cacheDirectory = Join-Path $repositoryRoot '.tools\installer'
$generatedDirectory = Join-Path $repositoryRoot $(if ($TestBuild) { 'obj\installer-smoke' } else { 'obj\installer' })
$payloadDirectory = Join-Path $generatedDirectory 'payload'
$outputDirectory = Join-Path $repositoryRoot 'dist\installers'
$nsisVersion = '3.13'
$nsisArchiveHash = 'BA63DFFC4410EE89193E1CB5A41989991BD77C61068DA17E3156D136B7B0B3D8'
$projectXml = [xml][IO.File]::ReadAllText((Join-Path $repositoryRoot 'Corion.csproj'))
$projectVersion = $projectXml.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
$releaseName = if ($ReleaseName) { $ReleaseName } else { $projectXml.SelectSingleNode('/Project/PropertyGroup/ReleaseName').InnerText }
$targetFramework = $projectXml.SelectSingleNode('/Project/PropertyGroup/TargetFramework').InnerText
$runtimeChannel = [regex]::Match($targetFramework, '^net(?<channel>[0-9]+\.[0-9]+)').Groups['channel'].Value
if ([string]::IsNullOrWhiteSpace($runtimeChannel)) { throw 'Cannot determine the desktop runtime channel from the project target.' }
$runtimeChannelVersion = [version]$runtimeChannel
if ([string]::IsNullOrWhiteSpace($Version)) { $Version = $projectVersion }
$editionLabel = if ($EditionLabel) { $EditionLabel } else { $Edition }

function Write-Utf8File {
    param([string]$Path, [string]$Text)
    [IO.File]::WriteAllText($Path, $Text, (New-Object Text.UTF8Encoding $false))
}

function Assert-OwnedDirectory {
    param([string]$Path)

    $absolutePath = [IO.Path]::GetFullPath($Path)
    $prefix = $repositoryRoot.TrimEnd('\') + '\'
    if (-not $absolutePath.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Build directory is outside this repository: $absolutePath"
    }
    $cursor = $absolutePath
    while ($cursor.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) -or
        [string]::Equals($cursor, $repositoryRoot, [StringComparison]::OrdinalIgnoreCase)) {
        if (Test-Path -LiteralPath $cursor) {
            $item = Get-Item -LiteralPath $cursor -Force
            if (-not $item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw "Build directory or ancestor is a file or reparse point: $cursor"
            }
        }
        if ([string]::Equals($cursor, $repositoryRoot, [StringComparison]::OrdinalIgnoreCase)) { break }
        $cursor = Split-Path -Parent $cursor
    }
}

function Initialize-Payload {
    Assert-OwnedDirectory -Path $payloadDirectory
    $expectedPath = [IO.Path]::GetFullPath((Join-Path $generatedDirectory 'payload'))
    if (-not [string]::Equals($payloadDirectory, $expectedPath, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Refusing to clean a directory other than the owned installer payload.'
    }
    if (Test-Path -LiteralPath $payloadDirectory) {
        $linkedItems = @(Get-ChildItem -LiteralPath $payloadDirectory -Recurse -Force |
            Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint })
        if ($linkedItems.Count -gt 0) { throw "Payload contains a reparse point: $($linkedItems[0].FullName)" }
        # Absolute target, its ancestors, and its children were checked above.
        Remove-Item -LiteralPath $payloadDirectory -Recurse -Force
    }
    [void][IO.Directory]::CreateDirectory($payloadDirectory)
}

function Invoke-HttpsDownload {
    param([string]$Url, [string]$Destination)

    $uri = [uri]$Url
    if (-not $uri.IsAbsoluteUri -or $uri.Scheme -ne 'https') { throw 'Build downloads require HTTPS.' }
    $temporaryDownload = $Destination + '.download-' + [guid]::NewGuid().ToString('N')
    try {
        & curl.exe --silent --show-error --fail --location --retry 2 --connect-timeout 30 --max-time 300 `
            --proto '=https' --proto-redir '=https' --output $temporaryDownload $Url
        if ($LASTEXITCODE -ne 0) { throw "Download failed: $Url" }
        Move-Item -LiteralPath $temporaryDownload -Destination $Destination -Force
    }
    finally { Remove-Item -LiteralPath $temporaryDownload -Force -ErrorAction SilentlyContinue }
}

function Assert-MicrosoftInstaller {
    param([string]$Path, [string]$ExpectedSha512)

    $actualHash = (Get-FileHash -LiteralPath $Path -Algorithm SHA512).Hash
    if ($ExpectedSha512 -and -not [string]::Equals($actualHash, $ExpectedSha512, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Microsoft installer SHA-512 mismatch: $Path"
    }
    $signature = Get-AuthenticodeSignature -LiteralPath $Path
    if ($signature.Status -ne 'Valid' -or $null -eq $signature.SignerCertificate -or
        $signature.SignerCertificate.Subject -notmatch '(^|,\s*)O=Microsoft Corporation(,|$)') {
        throw "A valid Microsoft Corporation Authenticode signature is required: $Path"
    }
    return $actualHash
}

function Test-MicrosoftUri {
    param([uri]$Uri)
    return ($Uri.IsAbsoluteUri -and $Uri.Scheme -eq 'https' -and $Uri.Port -eq 443 -and
        [string]::IsNullOrEmpty($Uri.UserInfo) -and $Uri.DnsSafeHost -in @(
            'builds.dotnet.microsoft.com', 'download.visualstudio.microsoft.com',
            'download.microsoft.com', 'dotnetcli.azureedge.net', 'aka.ms'
        ))
}

function Get-DotNetManifest {
    $metadataUri = "https://builds.dotnet.microsoft.com/dotnet/release-metadata/$runtimeChannel/releases.json"
    $metadata = Invoke-RestMethod -Uri $metadataUri -TimeoutSec 120
    $release = $metadata.releases | Where-Object {
        $_.'release-version' -notmatch '-' -and $null -ne $_.windowsdesktop -and $_.windowsdesktop.version -notmatch '-'
    } | Sort-Object { [version]$_.'release-version' } -Descending | Select-Object -First 1
    if ($null -eq $release) { throw "Microsoft release metadata contains no stable .NET $runtimeChannel Desktop runtime." }
    $runtime = $release.windowsdesktop
    $runtimeVersion = [version]$runtime.version
    if ($runtimeVersion.Major -ne $runtimeChannelVersion.Major -or $runtimeVersion.Minor -ne $runtimeChannelVersion.Minor) { throw 'Unexpected .NET runtime major version.' }
    $download = @($runtime.files | Where-Object { $_.rid -eq 'win-x64' -and $_.name -like '*.exe' })
    if ($download.Count -ne 1 -or $download[0].hash -notmatch '\A[0-9a-fA-F]{128}\z' -or
        -not (Test-MicrosoftUri -Uri ([uri]$download[0].url))) {
        throw 'Microsoft release metadata contains an invalid x64 Desktop runtime download.'
    }
    $installerPath = Join-Path $cacheDirectory ("windowsdesktop-runtime-$($runtime.version)-win-x64.exe")
    if (-not (Test-Path -LiteralPath $installerPath -PathType Leaf)) {
        Write-Host "Caching Microsoft .NET Desktop Runtime $($runtime.version) for release verification."
        Invoke-HttpsDownload -Url $download[0].url -Destination $installerPath
    }
    $verifiedHash = Assert-MicrosoftInstaller -Path $installerPath -ExpectedSha512 $download[0].hash
    return [ordered]@{
        minimumVersion = ($runtimeChannel + '.0')
        version = [string]$runtime.version
        url = [string]$download[0].url
        sha512 = $verifiedHash
    }
}

function Get-VcManifest {
    $installerPath = Join-Path $cacheDirectory 'vc_redist.x64.exe'
    $recordPath = Join-Path $cacheDirectory 'vc-runtime-cache.json'
    if ((Test-Path -LiteralPath $recordPath -PathType Leaf) -and (Test-Path -LiteralPath $installerPath -PathType Leaf)) {
        $record = Get-Content -LiteralPath $recordPath -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($record.sha512 -notmatch '\A[0-9a-fA-F]{128}\z' -or
            -not (Test-MicrosoftUri -Uri ([uri]$record.url)) -or [version]$record.version -lt [version]'14.44.0.0') {
            throw 'Visual C++ cache record is invalid. Remove the cache record and rebuild to refresh it.'
        }
        $verifiedHash = Assert-MicrosoftInstaller -Path $installerPath -ExpectedSha512 $record.sha512
        return [ordered]@{
            minimumVersion = '14.44.0.0'
            version = [string]$record.version
            url = [string]$record.url
            sha512 = $verifiedHash
        }
    }

    # Pin the permanent Microsoft redirect target, not the mutable aka.ms URL.
    $response = Invoke-WebRequest -Uri 'https://aka.ms/vc14/vc_redist.x64.exe' -Method Head -UseBasicParsing `
        -MaximumRedirection 10 -TimeoutSec 120
    $downloadUri = $response.BaseResponse.ResponseUri
    if (-not (Test-MicrosoftUri -Uri $downloadUri) -or $downloadUri.DnsSafeHost -eq 'aka.ms') {
        throw 'The Visual C++ download did not resolve to an approved immutable Microsoft download URL.'
    }
    Write-Host 'Caching Microsoft Visual C++ Runtime for release verification.'
    # First discovery refreshes any unrecorded copy; subsequent builds reuse the verified record.
    Invoke-HttpsDownload -Url $downloadUri.AbsoluteUri -Destination $installerPath
    $verifiedHash = Assert-MicrosoftInstaller -Path $installerPath
    $fileVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($installerPath)
    $runtimeVersion = '{0}.{1}.{2}.{3}' -f $fileVersion.FileMajorPart, $fileVersion.FileMinorPart, `
        $fileVersion.FileBuildPart, $fileVersion.FilePrivatePart
    if ([version]$runtimeVersion -lt [version]'14.44.0.0') { throw 'Cached Visual C++ Runtime is older than the required toolset.' }
    $record = [ordered]@{
        minimumVersion = '14.44.0.0'
        version = $runtimeVersion
        url = $downloadUri.AbsoluteUri
        sha512 = $verifiedHash
    }
    Write-Utf8File -Path $recordPath -Text ($record | ConvertTo-Json -Depth 5)
    return $record
}

function ConvertTo-NsisText {
    param([string]$Text)
    if ($Text -match '[\r\n]') { throw 'NSIS paths cannot contain line breaks.' }
    return $Text.Replace('$', '$$').Replace('"', '$\"')
}

function Write-PayloadIncludes {
    $files = @(Get-ChildItem -LiteralPath $payloadDirectory -File -Recurse | Sort-Object FullName)
    if ($files.Count -eq 0) { throw 'Published payload is empty.' }
    $installLines = New-Object 'Collections.Generic.List[string]'
    $uninstallLines = New-Object 'Collections.Generic.List[string]'
    $directories = New-Object 'Collections.Generic.HashSet[string]'
    $installLines.Add('; Generated by tools/build-installer.ps1. Do not edit.')
    $uninstallLines.Add('; Generated by tools/build-installer.ps1. Delete only installer-owned files.')
    foreach ($group in @($files | Group-Object DirectoryName | Sort-Object Name)) {
        $relativeDirectory = $group.Name.Substring($payloadDirectory.Length).TrimStart('\')
        $suffix = if ($relativeDirectory) { '\' + (ConvertTo-NsisText $relativeDirectory) } else { '' }
        $installLines.Add('SetOutPath "$INSTDIR' + $suffix + '"')
        foreach ($file in @($group.Group | Sort-Object Name)) {
            $relativePath = $file.FullName.Substring($payloadDirectory.Length + 1)
            $escapedPath = ConvertTo-NsisText $relativePath
            $installLines.Add('!insertmacro InstallOwnedFile "${PAYLOAD_DIR}\' + $escapedPath + '"')
            $uninstallLines.Add('!insertmacro DeleteOwnedFile "$INSTDIR\' + $escapedPath + '"')
            $parentDirectory = Split-Path -Parent $relativePath
            while ($parentDirectory) {
                [void]$directories.Add($parentDirectory)
                $parentDirectory = Split-Path -Parent $parentDirectory
            }
        }
    }
    foreach ($directory in @($directories | Sort-Object { ($_ -split '\\').Count }, { $_.Length } -Descending)) {
        $uninstallLines.Add('RMDir "$INSTDIR\' + (ConvertTo-NsisText $directory) + '"')
    }
    Write-Utf8File -Path (Join-Path $generatedDirectory 'install-files.nsh') -Text (($installLines -join "`r`n") + "`r`n")
    Write-Utf8File -Path (Join-Path $generatedDirectory 'uninstall-files.nsh') -Text (($uninstallLines -join "`r`n") + "`r`n")
    return $files
}

if ($Version -notmatch '\A(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\z' -or
    @($Version.Split('.') | Where-Object { [long]$_ -gt 65534 }).Count -gt 0) {
    throw 'Version must be x.y.z with numeric components between 0 and 65534, without leading zeroes.'
}
$versionQuad = $Version + '.0'
foreach ($directory in @($cacheDirectory, $generatedDirectory, $outputDirectory)) {
    Assert-OwnedDirectory -Path $directory
    [void][IO.Directory]::CreateDirectory($directory)
}
[void](Get-Command curl.exe -ErrorAction Stop)
[void](Get-Command dotnet.exe -ErrorAction Stop)
if ($FixturePayloadPath -and -not $TestBuild) { throw 'Fixture payloads are allowed only with -TestBuild.' }
foreach ($requiredScript in @('packaging\Corion.nsi', 'packaging\install-prerequisites.ps1', 'packaging\install-checks.ps1', 'packaging\install-transaction.ps1')) {
    if (-not (Test-Path -LiteralPath (Join-Path $repositoryRoot $requiredScript) -PathType Leaf)) {
        throw "Installer source is missing: $requiredScript"
    }
}

$previousProtocol = [Net.ServicePointManager]::SecurityProtocol
try {
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    $ProgressPreference = 'SilentlyContinue'
    $nsisArchive = Join-Path $cacheDirectory "nsis-$nsisVersion.zip"
    if (-not (Test-Path -LiteralPath $nsisArchive -PathType Leaf)) {
        Invoke-HttpsDownload -Url 'https://downloads.sourceforge.net/project/nsis/NSIS%203/3.13/nsis-3.13.zip?download=1' `
            -Destination $nsisArchive
    }
    if ((Get-FileHash -LiteralPath $nsisArchive -Algorithm SHA256).Hash -ne $nsisArchiveHash) {
        throw 'NSIS compiler archive SHA-256 verification failed. Remove the invalid cached archive and rebuild.'
    }
    $nsisDirectory = Join-Path $cacheDirectory "nsis-$nsisVersion"
    Assert-OwnedDirectory -Path $nsisDirectory
    Expand-Archive -LiteralPath $nsisArchive -DestinationPath $cacheDirectory -Force
    $compilerPath = Join-Path $nsisDirectory 'makensis.exe'
    if (-not (Test-Path -LiteralPath $compilerPath -PathType Leaf)) { throw 'Verified NSIS archive did not contain makensis.exe.' }

    if ($FixturePayloadPath) {
        $fixture = [IO.Path]::GetFullPath($FixturePayloadPath)
        Assert-OwnedDirectory -Path $fixture
        if (-not (Test-Path -LiteralPath $fixture -PathType Container) -or
            -not (Test-Path -LiteralPath (Join-Path $fixture 'Corion.exe') -PathType Leaf)) { throw 'Fixture payload must contain Corion.exe.' }
        if (@(Get-ChildItem -LiteralPath $fixture -Force -Recurse | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }).Count -gt 0) { throw 'Fixture payload contains a reparse point.' }
        $runtimeManifest = [ordered]@{ sandboxFixture = $true }
        Initialize-Payload
        Get-ChildItem -LiteralPath $fixture -Force | Copy-Item -Destination $payloadDirectory -Recurse
        Write-Host 'Packaging isolated fixture payload. The browser is not published and Microsoft runtimes are not modified.'
    }
    else {
        $runtimeManifest = [ordered]@{ dotnet = Get-DotNetManifest; vcRedist = Get-VcManifest }
        Initialize-Payload
        Write-Host "Publishing Corion $Version for Windows x64."
        & dotnet.exe publish (Join-Path $repositoryRoot 'Corion.csproj') -c Release -r win-x64 --self-contained false `
            -o $payloadDirectory '-p:PublishSingleFile=false' '-p:PublishTrimmed=false' '-p:DebugSymbols=false' `
            '-p:DebugType=None' "-p:Version=$Version" "-p:InformationalVersion=$Version" "-p:CorionEdition=$Edition" "-p:CorionEditionLabel=$editionLabel" ("-p:Product=" + $(if ($Edition) { "Corion $editionLabel" } else { 'Corion' })) "-p:AssemblyVersion=$versionQuad" "-p:FileVersion=$versionQuad" `
            '-warnaserror'
        if ($LASTEXITCODE -ne 0) { throw 'Corion publish failed. Installer was not compiled.' }
        Write-Host 'Publishing Corion Updater next to Corion.exe.'
        & dotnet.exe publish (Join-Path $repositoryRoot 'packaging\updater-ui\CorionUpdater.csproj') -c Release -r win-x64 --self-contained false `
            -o $payloadDirectory '-p:DebugSymbols=false' '-p:DebugType=None' "-p:Version=$Version" "-p:FileVersion=$versionQuad" '-warnaserror'
        if ($LASTEXITCODE -ne 0) { throw 'Corion Updater publish failed. Installer was not compiled.' }

        $localeDirectory = Join-Path $payloadDirectory 'locales'
        foreach ($file in @(Get-ChildItem -LiteralPath $localeDirectory -File | Where-Object { $_.Name -notlike 'en-US*.pak' })) {
            Remove-Item -LiteralPath $file.FullName -Force
        }
        foreach ($file in @(Get-ChildItem -LiteralPath $payloadDirectory -File -Recurse -Filter '*.pdb')) {
            Remove-Item -LiteralPath $file.FullName -Force
        }
        Copy-Item -LiteralPath (Join-Path $repositoryRoot 'assets\brand\corion.ico') `
            -Destination (Join-Path $payloadDirectory 'assets\brand\corion.ico') -Force
        $licensesDirectory = Join-Path $payloadDirectory 'licenses'
        [void][IO.Directory]::CreateDirectory($licensesDirectory)
        $nugetDirectory = [Environment]::GetEnvironmentVariable('NUGET_PACKAGES')
        if ([string]::IsNullOrWhiteSpace($nugetDirectory)) { $nugetDirectory = Join-Path $env:USERPROFILE '.nuget\packages' }
        $assets = Get-Content -LiteralPath (Join-Path $repositoryRoot 'obj\project.assets.json') -Raw -Encoding UTF8 | ConvertFrom-Json
        $cefSharpVersion = @($assets.libraries.PSObject.Properties.Name | Where-Object { $_ -like 'CefSharp.Common.NETCore/*' })[0].Split('/')[1]
        $cefVersion = @($assets.libraries.PSObject.Properties.Name | Where-Object { $_ -like 'chromiumembeddedframework.runtime.win-x64/*' })[0].Split('/')[1]
        $nativePackageDirectory = Join-Path $nugetDirectory ("chromiumembeddedframework.runtime.win-x64\$cefVersion\runtimes\win-x64\native")
        foreach ($nativeFile in @(Get-ChildItem -LiteralPath $nativePackageDirectory -File)) {
            if (-not (Test-Path -LiteralPath (Join-Path $payloadDirectory $nativeFile.Name) -PathType Leaf)) {
                throw "Published engine file missing from the exact resolved CEF package: $($nativeFile.Name)"
            }
        }
        $licenseSources = [ordered]@{
            'Corion.txt' = (Join-Path $repositoryRoot 'LICENSE')
            'Legacy-Corion-Unlicense.txt' = (Join-Path $repositoryRoot 'packaging\LEGACY_UNLICENSE.txt')
            'CefSharp.txt' = (Join-Path $nugetDirectory "cefsharp.common.netcore\$cefSharpVersion\LICENSE")
            'CEF.txt' = (Join-Path $nugetDirectory "chromiumembeddedframework.runtime.win-x64\$cefVersion\LICENSE.txt")
            'NSIS.txt' = (Join-Path $nsisDirectory 'COPYING')
        }
        foreach ($entry in $licenseSources.GetEnumerator()) {
            Copy-Item -LiteralPath $entry.Value -Destination (Join-Path $licensesDirectory $entry.Key) -Force
        }
        Copy-Item -LiteralPath (Join-Path $repositoryRoot 'docs\ASSET_CREDITS.md') -Destination $payloadDirectory -Force
        Copy-Item -LiteralPath (Join-Path $repositoryRoot 'packaging\THIRD_PARTY_NOTICES.md') -Destination $payloadDirectory -Force
        $requiredPayload = @(
            'Corion.exe', 'Corion.dll', 'Corion.deps.json', 'Corion.runtimeconfig.json',
            'CefSharp.BrowserSubprocess.exe', 'CefSharp.BrowserSubprocess.dll', 'CefSharp.BrowserSubprocess.Core.dll',
            'CefSharp.BrowserSubprocess.runtimeconfig.json', 'CefSharp.Core.dll', 'CefSharp.Core.Runtime.dll', 'CefSharp.dll',
            'CefSharp.Wpf.dll', 'Ijwhost.dll', 'libcef.dll', 'chrome_elf.dll', 'icudtl.dat', 'v8_context_snapshot.bin',
            'resources.pak', 'chrome_100_percent.pak', 'chrome_200_percent.pak', 'd3dcompiler_47.dll', 'dxcompiler.dll',
            'vk_swiftshader.dll', 'vk_swiftshader_icd.json', 'vulkan-1.dll', 'locales\en-US.pak',
            'Pages\start.html', 'Pages\settings.html', 'Pages\error.html', 'assets\brand\corion.ico', 'assets\brand\corion-logo.png',
            'Pages\research.html', 'Pages\reader.html', 'Pages\release-notes.json',
            'QRCoder.dll', 'licenses\QRCoder\LICENSE.txt', 'licenses\QRCoder\NOTICE.md',
            'licenses\Readability\LICENSE.md', 'licenses\Readability\NOTICE.md',
            'Microsoft.Toolkit.Uwp.Notifications.dll', 'Microsoft.Windows.SDK.NET.dll', 'WinRT.Runtime.dll',
            'licenses\WindowsNotifications\LICENSE.md', 'licenses\WindowsNotifications\NOTICE.md',
            'licenses\WindowsSDK\SDK-LICENSE.rtf', 'licenses\WindowsSDK\CSWINRT-LICENSE.txt',
            'Update\update-helper.ps1', 'Pages\release-notes.json', 'CorionUpdater.exe', 'CorionUpdater.dll',
            'corion_adblock.dll', 'assets\adblock\manifest.json', 'assets\adblock\resources.json',
            'assets\backgrounds\bhimbetka-hunt.jpg', 'assets\backgrounds\bhimbetka-horse.jpg', 'assets\backgrounds\bhimbetka-boar.jpg'
        )
        foreach ($relativePath in $requiredPayload) {
            if (-not (Test-Path -LiteralPath (Join-Path $payloadDirectory $relativePath) -PathType Leaf)) {
                throw "Required published runtime file is missing: $relativePath"
            }
        }

    }
    Write-Utf8File -Path (Join-Path $generatedDirectory 'runtime-manifest.json') -Text ($runtimeManifest | ConvertTo-Json -Depth 6)

    $payloadFiles = @(Write-PayloadIncludes)
    $payloadBytes = [long]($payloadFiles | Measure-Object -Property Length -Sum).Sum
    $estimatedSize = [int][math]::Ceiling($payloadBytes / 1KB)
    $appName = if ($TestBuild) { 'Corion Installer Smoke' } elseif ($Edition) { "Corion $editionLabel" } else { 'Corion' }
    $appId = if ($TestBuild) { 'CorionInstallerSmoke' } elseif ($Edition) { "Corion$Edition" } else { 'Corion' }
    $taskbarAppId = if ($Edition -and -not $TestBuild) { "CoritexStudio.Corion$Edition" } else { 'CoritexStudio.Corion' }
    $payloadManifest = [ordered]@{
        appId = $appId
        files = @($payloadFiles | ForEach-Object { $_.FullName.Substring($payloadDirectory.Length + 1) })
        sha256 = [ordered]@{}
    }
    foreach ($file in $payloadFiles) { $payloadManifest.sha256[$file.FullName.Substring($payloadDirectory.Length + 1)] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash }
    Write-Utf8File -Path (Join-Path $generatedDirectory 'payload-files.json') -Text ($payloadManifest | ConvertTo-Json -Depth 4)
    $testSuffix = if ($TestBuild) { '-test' } else { '' }
    $outputFile = Join-Path $outputDirectory "Corion-$Version-win-x64-setup$testSuffix.exe"
    # Release builds wrap the NSIS engine in the animated Corion Setup window (4.35).
    # Test builds keep the bare engine so tools/verify-installer-package.ps1 can drive it silently.
    $engineFile = if ($TestBuild) { $outputFile } else { Join-Path $generatedDirectory "engine\Corion-$Version-win-x64-engine.exe" }
    if (-not $TestBuild) { [void][IO.Directory]::CreateDirectory((Split-Path -Parent $engineFile)) }
    $defines = [ordered]@{
        APP_VERSION = $Version
        APP_DISPLAY_VERSION = ($Version -replace '\.0$', '')
        RELEASE_NAME = $releaseName
        APP_VERSION_QUAD = $versionQuad
        APP_NAME = $appName
        APP_ID = $appId
        TASKBAR_APP_ID = $taskbarAppId
        PAYLOAD_DIR = $payloadDirectory
        GENERATED_DIR = $generatedDirectory
        OUTPUT_FILE = $engineFile
        BRAND_ICON = (Join-Path $repositoryRoot 'assets\brand\corion.ico')
        PREREQUISITE_SCRIPT = (Join-Path $repositoryRoot 'packaging\install-prerequisites.ps1')
        INSTALL_CHECK_SCRIPT = (Join-Path $repositoryRoot 'packaging\install-checks.ps1')
        TRANSACTION_SCRIPT = (Join-Path $repositoryRoot 'packaging\install-transaction.ps1')
        ESTIMATED_SIZE = [string]$estimatedSize
        PAYLOAD_FILE_COUNT = [string]$payloadFiles.Count
    }
    if ($TestBuild) { $defines.TEST_BUILD = '1' }
    $compilerArguments = @('/V3', '/WX', '/INPUTCHARSET', 'UTF8')
    foreach ($entry in $defines.GetEnumerator()) {
        $compilerArguments += ('/D' + $entry.Key + '=' + (ConvertTo-NsisText ([string]$entry.Value)))
    }
    $compilerArguments += (Join-Path $repositoryRoot 'packaging\Corion.nsi')
    Write-Host 'Compressing the installer with NSIS.'
    & $compilerPath @compilerArguments
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $engineFile -PathType Leaf)) {
        throw 'NSIS installer compilation failed.'
    }
    $engineHash = (Get-FileHash -LiteralPath $engineFile -Algorithm SHA256).Hash
    if (-not $TestBuild) {
        Write-Host 'Building the Corion Setup window around the engine.'
        $setupOut = Join-Path $generatedDirectory 'setup-ui'
        # Forward slash: a trailing backslash inside a quoted argument would escape the closing quote.
        $setupObj = (Join-Path $generatedDirectory 'setup-ui-obj') + '/'
        & dotnet.exe build (Join-Path $repositoryRoot 'packaging\setup-ui\CorionSetup.csproj') -c Release -nologo -v minimal -o $setupOut `
            "-p:BaseIntermediateOutputPath=$setupObj" "-p:CorionVersion=$Version" ("-p:CorionDisplayVersion=" + ($Version -replace '\.0$', '')) `
            "-p:CorionReleaseName=$releaseName" "-p:CorionAppId=$appId" "-p:CorionAppName=$appName" `
            ("-p:CorionBrandIcon=" + (Join-Path $repositoryRoot 'assets\brand\corion.ico')) ("-p:CorionLogoPng=" + (Join-Path $repositoryRoot 'assets\brand\corion-logo.png')) `
            "-p:CorionEnginePath=$engineFile" ("-p:CorionPayloadManifest=" + (Join-Path $generatedDirectory 'payload-files.json')) `
            ("-p:CorionChecksScript=" + (Join-Path $repositoryRoot 'packaging\install-checks.ps1')) ("-p:CorionTransactionScript=" + (Join-Path $repositoryRoot 'packaging\install-transaction.ps1'))
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath (Join-Path $setupOut 'CorionSetup.exe') -PathType Leaf)) {
            throw 'Corion Setup window build failed.'
        }
        Copy-Item -LiteralPath (Join-Path $setupOut 'CorionSetup.exe') -Destination $outputFile -Force
    }
    $installerHash = (Get-FileHash -LiteralPath $outputFile -Algorithm SHA256).Hash
    Write-Utf8File -Path ($outputFile + '.sha256') -Text ($installerHash + '  ' + [IO.Path]::GetFileName($outputFile) + "`r`n")
    $sourceCommit = & git.exe -C $repositoryRoot rev-parse HEAD
    if ($LASTEXITCODE -ne 0) { throw 'Could not record the source commit.' }
    $sourceChanges = @(& git.exe -C $repositoryRoot status --porcelain)
    if ($LASTEXITCODE -ne 0) { throw 'Could not record source workspace status.' }
    $installerBytes = (Get-Item -LiteralPath $outputFile).Length
    $buildRecord = [ordered]@{
        version = $Version
        releaseName = $releaseName
        assemblyVersion = $versionQuad
        architecture = 'win-x64'
        testBuild = [bool]$TestBuild
        installerUi = $(if ($TestBuild) { 'corion-native-revisit-v3' } else { 'corion-setup-wpf-v1 (NSIS engine inside)' })
        engineSha256 = $engineHash
        transactionalUpgrade = $true
        fixturePayload = [bool]$FixturePayloadPath
        taskbarAppId = $taskbarAppId
        sourceCommit = [string]$sourceCommit
        sourceDirty = ($sourceChanges.Count -gt 0)
        installerFile = [IO.Path]::GetFileName($outputFile)
        sha256 = $installerHash
        sizeBytes = $installerBytes
        sizeMiB = [math]::Round($installerBytes / 1MB, 2)
        installedSizeBytes = $payloadBytes
        payloadFileCount = $payloadFiles.Count
        selfContained = $false
        locales = @('en-US')
        compiler = [ordered]@{ name = 'NSIS'; version = $nsisVersion; archiveSha256 = $nsisArchiveHash }
        runtimes = $runtimeManifest
    }
    Write-Utf8File -Path ($outputFile + '.json') -Text ($buildRecord | ConvertTo-Json -Depth 8)
    Write-Host ("Created {0} ({1:N2} MiB; installed payload {2:N2} MiB)." -f $outputFile, ($installerBytes / 1MB), ($payloadBytes / 1MB))
    Write-Host "SHA-256: $installerHash"
}
finally { [Net.ServicePointManager]::SecurityProtocol = $previousProtocol }
