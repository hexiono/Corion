# Building Corion

> The source arrives with the 5.0 release. This is how it builds.

## What you need

- Windows 10 or 11, x64.
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).
- Visual Studio 2022 or newer (or the Build Tools) with **Desktop development with C++**: it builds the small
  native helper that Chromium's page processes run.
- [Rust](https://rustup.rs), stable, `x86_64-pc-windows-msvc`: it builds Shield's filter engine
  (adblock-rust) and the music recognition library.
- [NSIS 3](https://nsis.sourceforge.io), only to build the installer.

CefSharp and Chromium come from NuGet on the first build.

## Build and run

```powershell
git clone https://github.com/hexiono/Corion.git
cd Corion
dotnet build Corion.csproj -c Release
.\bin\Release\net10.0-windows10.0.19041.0\win-x64\Corion.exe
```

The first build also compiles the Rust libraries, so it takes a few minutes; later builds only redo what changed.

To test without touching your everyday browsing, make a second profile (≡ menu → Profiles) and start Corion
straight into it: `Corion.exe --corion-profile=<profile id>`.

## Tests

Each folder in `tests/` is a small console project that checks one area (Shield, tabs, startup speed, profiles
and more):

```powershell
dotnet run --project tests\Corion.Privacy.Tests -c Release
```

## Installer

```powershell
.\build-installer.bat
```

The installer is written to `dist\installers\`.

## MP4 video (optional)

The official Chromium Embedded Framework can't play MP4 (H.264/AAC). Corion's build with those codecs comes
from [hexiono/corion-cef](https://github.com/hexiono/corion-cef). Run `tools\get-mp4-cef.ps1` and the next build
uses it; without it, Corion builds with the official engine.
