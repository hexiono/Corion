#Requires -Version 5.1
[CmdletBinding()]
param([ValidateSet('corion-adblock', 'corion-music')][string]$NativeProject = 'corion-adblock')

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
$repositoryRoot = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$nativeRoot = Join-Path $repositoryRoot ('native\' + $NativeProject)
$manifestPath = Join-Path $nativeRoot 'Cargo.toml'
$targetDirectory = Join-Path $nativeRoot 'target'
$localTools = Join-Path $repositoryRoot '.tools\adblock-native'
$localCargo = Join-Path $localTools 'cargo\bin\cargo.exe'
$originalEnvironment = @{}
$nativeLocationPushed = $false

function Set-BuildEnvironment {
    param([string]$Name, [AllowNull()][string]$Value)
    if (-not $originalEnvironment.ContainsKey($Name)) {
        $originalEnvironment[$Name] = [Environment]::GetEnvironmentVariable($Name, 'Process')
    }
    [Environment]::SetEnvironmentVariable($Name, $Value, 'Process')
}

function Initialize-MsvcEnvironment {
    $linker = Get-Command link.exe -CommandType Application -ErrorAction SilentlyContinue
    if ($linker -and $linker.Source -match '\\VC\\Tools\\MSVC\\[^\\]+\\bin\\Host[^\\]+\\x64\\link\.exe$' -and $env:LIB) {
        return
    }

    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    $installation = $null
    if (Test-Path -LiteralPath $vswhere) {
        $installation = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    }
    if ([string]::IsNullOrWhiteSpace($installation)) {
        $fallback = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\2022\BuildTools'
        if (Test-Path -LiteralPath $fallback) { $installation = $fallback }
    }
    if ([string]::IsNullOrWhiteSpace($installation)) {
        throw 'Install Visual Studio 2022 Build Tools with Desktop development with C++ (MSVC x64/x86 and Windows SDK), then rerun tools\build-adblock-native.ps1.'
    }
    $vcvars = Join-Path $installation 'VC\Auxiliary\Build\vcvars64.bat'
    if (-not (Test-Path -LiteralPath $vcvars)) {
        throw "Missing x64 MSVC build environment: $vcvars. Install the Visual Studio Desktop development with C++ workload."
    }

    # Capture a child cmd.exe environment and import it into this process only.
    # The original values are restored in finally; no user/system settings change.
    $environmentLines = & $env:ComSpec /d /s /c "call `"$vcvars`" >nul && set"
    if ($LASTEXITCODE -ne 0) { throw 'Unable to initialize the x64 MSVC linker and Windows SDK.' }
    foreach ($line in $environmentLines) {
        $separator = $line.IndexOf('=')
        if ($separator -gt 0) {
            Set-BuildEnvironment -Name $line.Substring(0, $separator) -Value $line.Substring($separator + 1)
        }
    }
}

try {
    $cargoCommand = Get-Command cargo.exe -CommandType Application -ErrorAction SilentlyContinue
    if ($cargoCommand) {
        $cargoPath = $cargoCommand.Source
    }
    elseif (Test-Path -LiteralPath $localCargo) {
        $cargoPath = $localCargo
    }
    else {
        throw 'Rust Cargo was not found. Install current stable Rust for x86_64-pc-windows-msvc, or place a project-local toolchain at .tools\adblock-native\cargo and .tools\adblock-native\rustup, then rerun tools\build-adblock-native.ps1.'
    }

    if ([string]::Equals($cargoPath, $localCargo, [StringComparison]::OrdinalIgnoreCase)) {
        Set-BuildEnvironment -Name 'RUSTUP_HOME' -Value (Join-Path $localTools 'rustup')
        Set-BuildEnvironment -Name 'CARGO_HOME' -Value (Join-Path $localTools 'cargo')
        Set-BuildEnvironment -Name 'PATH' -Value ((Split-Path -Parent $localCargo) + ';' + $env:PATH)
    }

    Initialize-MsvcEnvironment
    Set-BuildEnvironment -Name 'CARGO_TARGET_DIR' -Value $targetDirectory
    Push-Location -LiteralPath $nativeRoot
    $nativeLocationPushed = $true
    Write-Host "Building $NativeProject native bridge (Windows x64)..."
    & $cargoPath build --manifest-path $manifestPath --target x86_64-pc-windows-msvc --release --locked | Out-Host
    if ($LASTEXITCODE -ne 0) {
        throw "Native $NativeProject build failed. Use current stable Rust and MSVC x64 Build Tools; see the compiler output above."
    }
    $artifact = Join-Path $targetDirectory ('x86_64-pc-windows-msvc\release\' + $NativeProject.Replace('-', '_') + '.dll')
    if (-not (Test-Path -LiteralPath $artifact -PathType Leaf)) {
        throw "Cargo completed without the expected native DLL: $artifact"
    }
    Write-Output $artifact
}
finally {
    if ($nativeLocationPushed) { Pop-Location }
    foreach ($name in $originalEnvironment.Keys) {
        [Environment]::SetEnvironmentVariable($name, $originalEnvironment[$name], 'Process')
    }
}
