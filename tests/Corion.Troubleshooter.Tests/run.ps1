#Requires -Version 5.1
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
$repositoryRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$tool = Join-Path $repositoryRoot 'packaging\troubleshooter\Corion-Troubleshooter.ps1'
function Assert-True([bool]$Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
Assert-True (Test-Path -LiteralPath $tool -PathType Leaf) 'The standalone troubleshooter has not been implemented.'
$sandbox = Join-Path $PSScriptRoot ('fixture-' + [guid]::NewGuid().ToString('N'))
$canary = 'PRIVATE_CANARY_0d8f5f55_password_https_secret_example_history'
$originalLocalAppData = $env:LOCALAPPDATA
$originalUserName = $env:USERNAME
$originalComputerName = $env:COMPUTERNAME
$powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
$fixture = Join-Path $sandbox $canary
$profile = Join-Path $sandbox 'LocalAppData\Corion'
$requiredFiles = @(
    'Corion.exe', 'Corion.dll', 'Corion.deps.json', 'Corion.runtimeconfig.json',
    'CefSharp.dll', 'CefSharp.Core.dll', 'CefSharp.Core.Runtime.dll', 'CefSharp.Wpf.dll',
    'CefSharp.BrowserSubprocess.exe', 'CefSharp.BrowserSubprocess.dll',
    'CefSharp.BrowserSubprocess.Core.dll', 'CefSharp.BrowserSubprocess.runtimeconfig.json',
    'Ijwhost.dll', 'libcef.dll', 'chrome_elf.dll', 'icudtl.dat', 'resources.pak',
    'chrome_100_percent.pak', 'chrome_200_percent.pak', 'v8_context_snapshot.bin',
    'd3dcompiler_47.dll', 'dxcompiler.dll', 'dxil.dll', 'vulkan-1.dll',
    'vk_swiftshader.dll', 'vk_swiftshader_icd.json', 'locales/en-US.pak',
    'corion_adblock.dll', 'corion_music.dll', 'QRCoder.dll',
    'Microsoft.Toolkit.Uwp.Notifications.dll', 'Microsoft.Windows.SDK.NET.dll', 'WinRT.Runtime.dll',
    'Pages/start.html', 'Pages/private.html', 'Pages/settings.html', 'Pages/error.html',
    'Pages/research.html', 'Pages/reader.html', 'Pages/clock.js', 'Pages/clock.css',
    'Pages/homepage-reference.css', 'Pages/home-folders.js', 'Pages/home-folders.css',
    'Pages/ambient-background.js', 'Pages/mods-layout.js', 'Pages/mods-editor.js',
    'Pages/mods-editor.css', 'Pages/release-summary.js', 'Pages/release-summary.css',
    'Pages/release-notes.json', 'assets/brand/corion-logo.png',
    'assets/backgrounds/bhimbetka-hunt.jpg', 'assets/backgrounds/bhimbetka-horse.jpg',
    'assets/backgrounds/bhimbetka-boar.jpg', 'assets/backgrounds/private-cave.jpg',
    'assets/adblock/manifest.json', 'assets/adblock/resources.json',
    'assets/adblock/easylist.txt', 'assets/adblock/easyprivacy.txt'
)
function Get-FixtureSnapshot {
    $snapshot = @{}
    foreach ($file in @(Get-ChildItem -LiteralPath $fixture, $profile -File -Recurse -Force)) {
        $snapshot[$file.FullName] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
    }
    return $snapshot
}
function Assert-SameSnapshot($Before) {
    $after = Get-FixtureSnapshot
    Assert-True ($after.Count -eq $Before.Count) 'Diagnostics changed the fixture or profile file count.'
    foreach ($name in $Before.Keys) { Assert-True ($after[$name] -ceq $Before[$name]) 'Diagnostics changed fixture or profile content.' }
}
function Get-VcSnapshot {
    $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryView]::Registry64)
    $key = $null
    try {
        $key = $base.OpenSubKey('SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64', $false)
        if ($null -eq $key) { return '<absent>' }
        return (($key.GetValueNames() | Sort-Object | ForEach-Object { $_ + '=' + [string]$key.GetValue($_) }) -join '|')
    }
    finally { if ($null -ne $key) { $key.Dispose() }; $base.Dispose() }
}
function Invoke-Report([string]$Directory, [string]$Output, [int]$ExpectedExitCode = 0) {
    $console = @(& $powershell -NoProfile -ExecutionPolicy Bypass -File $tool -NoGui -InstallDirectory $Directory -OutputPath $Output 2>&1)
    Assert-True ($LASTEXITCODE -eq $ExpectedExitCode) ('Unexpected diagnostics exit code: ' + $LASTEXITCODE + '. ' + ($console -join ' '))
    Assert-True (($console -join ' ') -notmatch [regex]::Escape($canary)) 'Console disclosed the input path or private contents.'
    if ($ExpectedExitCode -eq 0) { return (Get-Content -LiteralPath $Output -Raw -Encoding UTF8 | ConvertFrom-Json) }
}
try {
    [void][IO.Directory]::CreateDirectory($fixture)
    [void][IO.Directory]::CreateDirectory($profile)
    $env:LOCALAPPDATA = Join-Path $sandbox 'LocalAppData'
    $env:USERNAME = $canary
    $env:COMPUTERNAME = $canary
    foreach ($name in @('settings.json', 'cookies', 'history.json', 'crash.log', 'passwords.json')) {
        [IO.File]::WriteAllText((Join-Path $profile $name), $canary)
    }
    foreach ($name in $requiredFiles) {
        $path = Join-Path $fixture $name
        [void][IO.Directory]::CreateDirectory((Split-Path -Parent $path))
        [IO.File]::WriteAllText($path, $canary)
    }
    [IO.File]::WriteAllText((Join-Path $fixture 'installed-files.json'), ('{"files":["' + $canary + '"]}'))
    [IO.File]::WriteAllText((Join-Path $fixture 'crash.log'), ('System.Exception: ' + $canary))
    $before = Get-FixtureSnapshot
    $registryBefore = Get-VcSnapshot
    $reportPath = Join-Path $sandbox 'report.json'
    $report = Invoke-Report $fixture $reportPath
    Assert-True ($report.schemaVersion -eq 1) 'Report schema is not versioned.'
    Assert-True ($report.installation.directoryStatus -eq 'present') 'A harmless installation fixture was not inspected.'
    Assert-True ($report.installation.files.Count -eq 60) 'The fixed installation allowlist is incomplete or accepts untrusted entries.'
    Assert-True (@($report.installation.files | Where-Object { $_.status -ne 'present' }).Count -eq 0) 'Present fixture files were not recognized.'
    Assert-True (($report.installation.files | Where-Object { $_.name -eq 'corion_adblock.dll' }).status -eq 'present') 'Adblock bridge is not checked.'
    Assert-True (($report.installation.files | Where-Object { $_.name -eq 'corion_music.dll' }).status -eq 'present') 'Music bridge is not checked.'
    $json = [IO.File]::ReadAllText($reportPath)
    foreach ($forbidden in @($canary, $sandbox, 'https:', 'cookies', 'passwords', 'crash.log')) {
        Assert-True ($json.IndexOf($forbidden, [StringComparison]::OrdinalIgnoreCase) -lt 0) 'Saved report disclosed private or unapproved data.'
    }
    Assert-True (-not $report.privacy.networkUsed -and -not $report.privacy.profileDataRead -and -not $report.privacy.rawLogsRead -and -not $report.privacy.dllsLoaded) 'Privacy scope is not explicit.'
    Assert-True ($report.system.osArchitecture -in @('x64', 'x86', 'arm64', 'unknown')) 'Architecture is not normalized.'
    Assert-True ($report.system.windowsVersion -match '\A[0-9]+\.[0-9]+\.[0-9]+(?:\.[0-9]+)?\z') 'OS version is not a safe numeric value.'
    Assert-SameSnapshot $before
    Assert-True ((Get-VcSnapshot) -ceq $registryBefore) 'Diagnostics modified the VC runtime registry key.'
    Write-Output 'PASS: fixed file checks, native bridges, secret canaries, no execution, and fixture/profile/registry preservation.'

    Remove-Item -LiteralPath (Join-Path $fixture 'libcef.dll')
    [IO.File]::WriteAllText((Join-Path $fixture 'corion_music.dll'), '')
    $report = Invoke-Report $fixture (Join-Path $sandbox 'missing.json')
    Assert-True (($report.installation.files | Where-Object { $_.name -eq 'libcef.dll' }).status -eq 'missing') 'Missing CEF runtime did not produce a useful result.'
    Assert-True (($report.installation.files | Where-Object { $_.name -eq 'corion_music.dll' }).status -eq 'empty') 'Empty native bridge was accepted.'
    Assert-True ($report.summary.status -eq 'attention') 'Missing runtime did not request attention.'
    $report = Invoke-Report (Join-Path $sandbox 'not-installed') (Join-Path $sandbox 'absent.json')
    Assert-True ($report.installation.directoryStatus -eq 'missing') 'Missing install directory is not reported safely.'
    Write-Output 'PASS: missing installation, absent CEF file, and empty native bridge produce clear results.'

    $before = Get-FixtureSnapshot
    Invoke-Report $fixture (Join-Path $fixture 'new-report.json') 1
    Invoke-Report $fixture (Join-Path $profile 'new-report.json') 1
    Invoke-Report $fixture $reportPath 1
    Invoke-Report ('\\' + $canary + '\share') (Join-Path $sandbox 'remote.json') 1
    Assert-SameSnapshot $before
    Write-Output 'PASS: protected output directories, existing files, and network installation paths are rejected without disclosure.'

    # A junction proves the scanner refuses traversal into arbitrary data.
    $linked = Join-Path $sandbox 'linked-installation'
    [void](New-Item -ItemType Junction -Path $linked -Target $fixture)
    $report = Invoke-Report $linked (Join-Path $sandbox 'link.json')
    Assert-True ($report.installation.directoryStatus -eq 'skipped-link') 'Installation junction was followed.'
    Assert-True (@($report.installation.files | Where-Object { $_.status -ne 'not-checked' }).Count -eq 0) 'Files under an installation junction were inspected.'
    # Remove only the junction; never recursively traverse its target.
    [IO.Directory]::Delete($linked)
    Write-Output 'PASS: installation junctions are skipped.'

    $childLinked = Join-Path $sandbox 'child-linked-installation'
    [void][IO.Directory]::CreateDirectory($childLinked)
    [void](New-Item -ItemType Junction -Path (Join-Path $childLinked 'Pages') -Target $profile)
    $report = Invoke-Report $childLinked (Join-Path $sandbox 'child-link.json')
    Assert-True (@($report.installation.files | Where-Object { $_.name -like 'Pages/*' -and $_.status -ne 'skipped-link' }).Count -eq 0) 'Nested page directory junction was followed.'
    [IO.Directory]::Delete((Join-Path $childLinked 'Pages'))
    Copy-Item -LiteralPath $powershell -Destination (Join-Path $fixture 'Corion.exe') -Force
    $report = Invoke-Report $fixture (Join-Path $sandbox 'versions.json')
    Assert-True ($report.installation.browserFileVersion -match '\A[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+\z') 'File resource metadata did not produce a numeric version.'
    Assert-True ($report.installation.releaseComparison -eq 'different-release') 'Different version is incorrectly identified as the target release.'
    Write-Output 'PASS: nested directory links are skipped and numeric version differences are informational.'

    $builder = Join-Path $repositoryRoot 'tools\build-troubleshooter.ps1'
    Assert-True (Test-Path -LiteralPath $builder -PathType Leaf) 'The allowlisted troubleshooter package builder has not been implemented.'
    $packageDirectory = Join-Path $sandbox 'packages'
    & $builder -Version '3.24.0' -OutputDirectory $packageDirectory | Out-Null
    $archive = Join-Path $packageDirectory 'Corion-3.24.0-troubleshooter.zip'
    Assert-True (Test-Path -LiteralPath $archive -PathType Leaf) 'The public package filename is incorrect.'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        $names = @($zip.Entries | ForEach-Object { $_.FullName } | Sort-Object)
        Assert-True (($names -join '|') -ceq 'Corion-Troubleshooter.ps1|README.md|Start-Corion-Troubleshooter.cmd') 'Package includes non-allowlisted files.'
        foreach ($entry in $zip.Entries) {
            $reader = New-Object IO.StreamReader($entry.Open())
            try { Assert-True ($reader.ReadToEnd().IndexOf($canary, [StringComparison]::Ordinal) -lt 0) 'Package includes fixture or profile data.' }
            finally { $reader.Dispose() }
        }
    }
    finally { $zip.Dispose() }
    $recordedHash = ([IO.File]::ReadAllText($archive + '.sha256') -split '\s+')[0]
    Assert-True ($recordedHash -ceq (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash) 'Published SHA256 does not match the archive.'
    $rejected = $false
    try { & $builder -Version '3.24.0' -PayloadDirectory $fixture -OutputDirectory $packageDirectory | Out-Null }
    catch { $rejected = $true }
    Assert-True $rejected 'A release payload missing CEF or an empty native bridge was accepted by the package builder.'
    [IO.File]::WriteAllText((Join-Path $fixture 'libcef.dll'), 'harmless CEF fixture')
    [IO.File]::WriteAllText((Join-Path $fixture 'corion_music.dll'), 'harmless native bridge fixture')
    & $builder -Version '3.24.0' -PayloadDirectory $fixture -OutputDirectory $packageDirectory | Out-Null
    Assert-True (Test-Path -LiteralPath $archive -PathType Leaf) 'A complete harmless payload cannot be packaged.'
    Write-Output 'PASS: public ZIP allowlist, checksum, privacy, and optional payload validation.'
}
finally {
    $env:LOCALAPPDATA = $originalLocalAppData
    $env:USERNAME = $originalUserName
    $env:COMPUTERNAME = $originalComputerName
    $resolvedSandbox = [IO.Path]::GetFullPath($sandbox)
    Assert-True ($resolvedSandbox.StartsWith($PSScriptRoot.TrimEnd('\') + '\fixture-', [StringComparison]::OrdinalIgnoreCase)) 'Fixture cleanup escaped its owned directory.'
    $linkedPath = Join-Path $resolvedSandbox 'linked-installation'
    if (Test-Path -LiteralPath $linkedPath) { [IO.Directory]::Delete($linkedPath) }
    $nestedLinkPath = Join-Path $resolvedSandbox 'child-linked-installation\Pages'
    if (Test-Path -LiteralPath $nestedLinkPath) { [IO.Directory]::Delete($nestedLinkPath) }
    if (Test-Path -LiteralPath $resolvedSandbox) { Remove-Item -LiteralPath $resolvedSandbox -Recurse -Force }
}
