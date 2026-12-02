@echo off
rem Double-click to rebuild artifacts\PearlPhotos-dev-win-x64\Desktop\PearlPhotos.Desktop.exe
rem from the local repository (no fetch or pull: the repository is local only).
rem Optional: update-dev.cmd some-branch  (switches to that local branch first)
cd /d "%~dp0"
if "%~1"=="" (
    powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\update-dev.ps1"
) else (
    powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\update-dev.ps1" -Branch "%~1"
)
echo.
pause
