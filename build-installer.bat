@echo off
setlocal
cd /d "%~dp0"
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\build-installer.ps1" %*
if errorlevel 1 (
    echo Installer build failed. Read the error above.
    exit /b 1
)
echo Installer saved in dist\installers.
