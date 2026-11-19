@echo off
setlocal
chcp 65001 >nul
title SerialHub Installer
if not exist "%~dp0install.ps1" (
  echo install.ps1 not found next to this file.
  pause
  exit /b 1
)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1" %*
echo.
pause