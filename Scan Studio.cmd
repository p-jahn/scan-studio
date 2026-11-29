@echo off
if not exist "%~dp0dist\ScanStudio\ScanStudio.exe" (
  echo Run build.ps1 first. See README.md for build instructions.
  pause
  exit /b 1
)
start "" "%~dp0dist\ScanStudio\ScanStudio.exe"
