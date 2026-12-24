@echo off
setlocal
cd /d "%~dp0"
if exist "%~dp0Uninstall.exe" (
    start "" "%~dp0Uninstall.exe"
    exit /b 0
)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0uninstall.ps1"
exit /b %errorlevel%
