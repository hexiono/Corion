@echo off
setlocal
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -STA -NoProfile -ExecutionPolicy Bypass -File "%~dp0Corion-Troubleshooter.ps1"
if errorlevel 1 pause
endlocal
