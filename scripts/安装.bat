@echo off
setlocal
cd /d "%~dp0"
if exist "%~dp0Setup.exe" (
    start "" "%~dp0Setup.exe"
    exit /b 0
)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1"
exit /b %errorlevel%
