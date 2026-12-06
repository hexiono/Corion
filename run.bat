@echo off
setlocal

rem Build from this repository even when launched from another directory.
pushd "%~dp0" >nul 2>&1
if errorlevel 1 (
    echo Could not open the Corion repository folder.
    pause
    exit /b 1
)

set "CORION_DOTNET=dotnet"
if exist "%LOCALAPPDATA%\CorionDev\dotnet\dotnet.exe" set "CORION_DOTNET=%LOCALAPPDATA%\CorionDev\dotnet\dotnet.exe"
"%CORION_DOTNET%" --version >nul 2>&1
if errorlevel 1 (
    echo The .NET 10 SDK is required. Install it, then run this launcher again.
    goto :failed
)

"%CORION_DOTNET%" build "%~dp0Corion.csproj" --configuration Debug --nologo
if errorlevel 1 (
    echo Corion could not be built. Close any running Corion preview and check the build errors above.
    goto :failed
)

set "CORION_OUTPUT=%~dp0bin\Debug\net10.0-windows10.0.19041.0\win-x64"
set "CORION_EXE=%CORION_OUTPUT%\Corion.exe"
if not exist "%CORION_EXE%" (
    echo The build did not produce the expected executable: "%CORION_EXE%"
    goto :failed
)

if exist "%LOCALAPPDATA%\CorionDev\dotnet\dotnet.exe" set "DOTNET_ROOT=%LOCALAPPDATA%\CorionDev\dotnet"

rem START returns immediately so this console does not wait for Corion to close.
start "" /D "%CORION_OUTPUT%" "%CORION_EXE%"
if errorlevel 1 (
    echo Windows could not launch Corion. Try opening "%CORION_EXE%" directly.
    goto :failed
)

popd
exit /b 0

:failed
popd
pause
exit /b 1
