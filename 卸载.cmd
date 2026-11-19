@echo off
setlocal
chcp 65001 >nul
title SerialHub Uninstaller
if not exist "%~dp0uninstall.ps1" (
  echo uninstall.ps1 not found next to this file.
  pause
  exit /b 1
)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0uninstall.ps1" %*
echo.
pause