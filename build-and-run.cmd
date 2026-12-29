@echo off
setlocal
cd /d "%~dp0"
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1" -SkipTests
if errorlevel 1 (
  echo Build failed. Run powershell -ExecutionPolicy Bypass -File build.ps1 to see full test output.
  pause
  exit /b 1
)
start "" "%~dp0out\release\AI-Quota-Pet.exe"
