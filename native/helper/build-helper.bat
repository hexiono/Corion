@echo off
rem Builds CorionHelper.exe (native Chromium helper) with the MSVC Build Tools.
rem Usage: build-helper.bat <output folder>
rem Needs the .NET SDK's Microsoft.NETCore.App.Host.win-x64 pack (nethost.h + libnethost.lib, linked statically).
setlocal
set OUT=%~1
if "%OUT%"=="" set OUT=%~dp0out
set "VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
for /f "usebackq delims=" %%i in (`call "%%VSWHERE%%" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VS=%%i"
call "%VS%\Common7\Tools\VsDevCmd.bat" -arch=amd64 -host_arch=amd64 >nul || exit /b 1
set NETHOST=
for /d %%d in ("%LOCALAPPDATA%\CorionDev\dotnet\packs\Microsoft.NETCore.App.Host.win-x64\*" "%ProgramFiles%\dotnet\packs\Microsoft.NETCore.App.Host.win-x64\*") do if exist "%%~d\runtimes\win-x64\native\libnethost.lib" set "NETHOST=%%~d\runtimes\win-x64\native"
if "%NETHOST%"=="" (echo nethost pack not found & exit /b 1)
if not exist "%OUT%" mkdir "%OUT%"
rem Version resource (Firewall/Task Manager show "Corion" by Coritex Network). %2 = Corion's file version, e.g. 4.35.0.0
set "VER=%~2"
if "%VER%"=="" set "VER=0.0.0.0"
set "VERC=%VER:.=,%"
rc /nologo /d CORION_VER=%VERC% /d CORION_VER_STR=\"%VER%\" /fo "%TEMP%\corion_helper.res" "%~dp0corion_helper.rc" || exit /b 1
cl /nologo /O1 /GS /guard:cf /W4 /MT /DUNICODE /D_UNICODE /I"%NETHOST%" "%~dp0corion_helper.c" /Fo"%TEMP%\corion_helper.obj" /Fe"%OUT%\CorionHelper.exe" ^
  /link /MANIFEST:EMBED /MANIFESTINPUT:"%~dp0corion_helper.manifest" /SUBSYSTEM:WINDOWS /NOIMPLIB /NOEXP /DYNAMICBASE /NXCOMPAT /HIGHENTROPYVA /guard:cf ^
  "%TEMP%\corion_helper.res" "%NETHOST%\libnethost.lib" kernel32.lib shell32.lib advapi32.lib || exit /b 1
echo Built %OUT%\CorionHelper.exe
