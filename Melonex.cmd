@echo off
rem Melonex launcher. Same as: powershell -NoProfile -File realtime\start.ps1
rem Build first with: powershell -NoProfile -File realtime\build.ps1 -InstallSdk
powershell -NoProfile -File "%~dp0realtime\start.ps1"
