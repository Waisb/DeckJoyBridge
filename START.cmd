@echo off
cd /d "%~dp0"
powershell.exe -NoProfile -STA -ExecutionPolicy Bypass -File "%~dp0DeckJoyBridge.ps1" %*
if errorlevel 1 pause
