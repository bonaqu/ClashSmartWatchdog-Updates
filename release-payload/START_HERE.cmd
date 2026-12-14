@echo off
setlocal EnableExtensions DisableDelayedExpansion
rem Prefer Windows PowerShell modules even when launched from PowerShell 7.
set "PSModulePath=%SystemRoot%\System32\WindowsPowerShell\v1.0\Modules;%ProgramFiles%\WindowsPowerShell\Modules;%PSModulePath%"
title Clash Smart Watchdog 14.9.61 Setup
set "ROOT=%~dp0"
set "PS=%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"
chcp 65001 >nul
echo.
echo =============================================================
echo  Clash Smart Watchdog 14.9.61 - full installer / safe upgrade
echo =============================================================
echo Folder: "%ROOT%"
echo.
if not exist "%PS%" goto missing_ps
if not exist "%ROOT%Scripts\Run-Setup.ps1" goto missing_scripts
"%PS%" -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%ROOT%Scripts\Run-Setup.ps1"
set "ERR=%ERRORLEVEL%"
echo.
if "%ERR%"=="0" echo V14.9.61 FINAL INSTALL: PASS
if not "%ERR%"=="0" echo V14.9.61 INSTALL FAILED. See %%LOCALAPPDATA%%\ClashSmartWatchdogBackups\InstallLogs
echo Press any key to close this installer...
pause >nul
exit /b %ERR%
:missing_ps
echo ERROR: Cannot locate Windows PowerShell 5.1.
goto missing_end
:missing_scripts
echo ERROR: Full release not extracted. Missing Scripts\Run-Setup.ps1
echo Extract the ZIP to a folder before running START_HERE.cmd.
:missing_end
echo.
pause
exit /b 3
