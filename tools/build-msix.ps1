#Requires -Version 5.1
# Microsoft Store package (launch playbook 3.1). Builds an UNSIGNED .msix of Corion for upload to
# Partner Center; Microsoft signs it for free, which removes the SmartScreen warning.
#
#   tools\build-msix.ps1 -Version 5.0.0 -IdentityName <from Partner Center> -Publisher "CN=<from Partner Center>"
#
# IdentityName and Publisher come from Partner Center > the app > Product identity. With the
# placeholder defaults the package builds and validates, but the Store will reject it.
# Notes: the Store version updates through the Store (Corion's own updater stays off because the
# app is not in Programs\Corion), and Windows only offers it as default browser through the
# associations declared below. Self-contained: Store installs can't run Corion's .NET installer step.
[CmdletBinding()]
param(
    [string]$Version = '5.0.0',
    [string]$IdentityName = 'CoritexNetwork.Corion',
    [string]$Publisher = 'CN=00000000-0000-0000-0000-000000000000',
    [string]$PublisherDisplayName = 'Coritex Network'
)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$work = Join-Path $root 'obj\msix'
$app = Join-Path $work 'app'
$dist = Join-Path $root 'dist\msix'
$makeappx = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\makeappx.exe" -ErrorAction SilentlyContinue | Sort-Object FullName | Select-Object -Last 1
if (-not $makeappx) { throw 'makeappx.exe not found. Install the Windows 10/11 SDK.' }
$dn = Join-Path $env:LOCALAPPDATA 'CorionDev\dotnet'
if (Test-Path (Join-Path $dn 'dotnet.exe')) { $env:DOTNET_ROOT = $dn; $env:PATH = "$dn;$env:PATH"; $env:DOTNET_MULTILEVEL_LOOKUP = '0' }

if (Test-Path $work) { Remove-Item $work -Recurse -Force }
[void](New-Item -ItemType Directory -Force $app, (Join-Path $app 'Assets'), $dist)
$quad = "$Version.0"
Write-Host "Publishing Corion $Version (self-contained) for the Store package."
& dotnet.exe publish (Join-Path $root 'Corion.csproj') -c Release -r win-x64 --self-contained true -o $app `
    '-p:PublishSingleFile=false' '-p:PublishTrimmed=false' '-p:DebugType=None' '-p:DebugSymbols=false' `
    "-p:Version=$Version" "-p:InformationalVersion=$Version" "-p:AssemblyVersion=$quad" "-p:FileVersion=$quad" '-warnaserror'
if ($LASTEXITCODE -ne 0) { throw 'Corion publish failed.' }
# Same trimming as the installer: English Chromium locale only.
Get-ChildItem (Join-Path $app 'locales') -File | Where-Object { $_.Name -notlike 'en-US*.pak' } | Remove-Item -Force
Get-ChildItem $app -Recurse -File -Filter '*.pdb' | Remove-Item -Force
Copy-Item (Join-Path $root 'packaging\THIRD_PARTY_NOTICES.md') $app -Force

# Store tiles from the Corion logo, centred on transparent squares.
Add-Type -AssemblyName System.Drawing
$logo = [Drawing.Image]::FromFile((Join-Path $root 'assets\brand\corion-logo.png'))
foreach ($tile in @(@{ n = 'Square44x44Logo.png'; w = 44; h = 44 }, @{ n = 'Square150x150Logo.png'; w = 150; h = 150 },
                    @{ n = 'Wide310x150Logo.png'; w = 310; h = 150 }, @{ n = 'StoreLogo.png'; w = 50; h = 50 })) {
    $bmp = New-Object Drawing.Bitmap $tile.w, $tile.h
    $g = [Drawing.Graphics]::FromImage($bmp); $g.InterpolationMode = 'HighQualityBicubic'; $g.Clear([Drawing.Color]::Transparent)
    $side = [Math]::Min($tile.w, $tile.h) * 0.8
    $g.DrawImage($logo, [single](($tile.w - $side) / 2), [single](($tile.h - $side) / 2), [single]$side, [single]$side)
    $bmp.Save((Join-Path $app "Assets\$($tile.n)"), [Drawing.Imaging.ImageFormat]::Png); $g.Dispose(); $bmp.Dispose()
}
$logo.Dispose()

function X([string]$s) { [Security.SecurityElement]::Escape($s) }
$manifest = @"
<?xml version="1.0" encoding="utf-8"?>
<Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
         xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10"
         xmlns:uap3="http://schemas.microsoft.com/appx/manifest/uap/windows10/3"
         xmlns:rescap="http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities"
         IgnorableNamespaces="uap uap3 rescap">
  <Identity Name="$(X $IdentityName)" Publisher="$(X $Publisher)" Version="$quad" ProcessorArchitecture="x64"/>
  <Properties>
    <DisplayName>Corion</DisplayName>
    <PublisherDisplayName>$(X $PublisherDisplayName)</PublisherDisplayName>
    <Logo>Assets\StoreLogo.png</Logo>
    <Description>Free Windows web browser with a built-in ad and tracker blocker.</Description>
  </Properties>
  <Dependencies>
    <TargetDeviceFamily Name="Windows.Desktop" MinVersion="10.0.19041.0" MaxVersionTested="10.0.26100.0"/>
    <PackageDependency Name="Microsoft.VCLibs.140.00.UWPDesktop" MinVersion="14.0.33519.0" Publisher="CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US"/>
  </Dependencies>
  <Resources><Resource Language="en-us"/></Resources>
  <Applications>
    <Application Id="Corion" Executable="Corion.exe" EntryPoint="Windows.FullTrustApplication">
      <uap:VisualElements DisplayName="Corion" Description="Corion web browser" BackgroundColor="transparent"
                          Square150x150Logo="Assets\Square150x150Logo.png" Square44x44Logo="Assets\Square44x44Logo.png">
        <uap:DefaultTile Wide310x150Logo="Assets\Wide310x150Logo.png"/>
      </uap:VisualElements>
      <Extensions>
        <uap3:Extension Category="windows.protocol"><uap3:Protocol Name="http" Parameters="--corion-url=&quot;%1&quot;"><uap:DisplayName>Corion URL</uap:DisplayName></uap3:Protocol></uap3:Extension>
        <uap3:Extension Category="windows.protocol"><uap3:Protocol Name="https" Parameters="--corion-url=&quot;%1&quot;"><uap:DisplayName>Corion URL</uap:DisplayName></uap3:Protocol></uap3:Extension>
        <uap3:Extension Category="windows.fileTypeAssociation">
          <uap3:FileTypeAssociation Name="webdocument" Parameters="--corion-url=&quot;%1&quot;">
            <uap:DisplayName>Corion web document</uap:DisplayName>
            <uap:SupportedFileTypes><uap:FileType>.htm</uap:FileType><uap:FileType>.html</uap:FileType><uap:FileType>.pdf</uap:FileType><uap:FileType>.svg</uap:FileType><uap:FileType>.webp</uap:FileType></uap:SupportedFileTypes>
          </uap3:FileTypeAssociation>
        </uap3:Extension>
      </Extensions>
    </Application>
  </Applications>
  <Capabilities>
    <Capability Name="internetClient"/>
    <rescap:Capability Name="runFullTrust"/>
  </Capabilities>
</Package>
"@
[IO.File]::WriteAllText((Join-Path $app 'AppxManifest.xml'), $manifest, (New-Object Text.UTF8Encoding $false))
$out = Join-Path $dist "Corion-$Version-x64.msix"
& $makeappx.FullName pack /d $app /p $out /o /h SHA256
if ($LASTEXITCODE -ne 0) { throw 'makeappx failed.' }
Write-Host ("Created {0} ({1:N1} MiB), unsigned, for Partner Center." -f $out, ((Get-Item $out).Length / 1MB))
