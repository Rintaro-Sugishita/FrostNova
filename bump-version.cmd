@echo off
rem Raises the package version of FrostNova projects, rc versions included
rem (bump-version.ps1).
rem
rem   bump-version.cmd                        list the projects and their versions
rem   bump-version.cmd FrostNova.Core         rc: 1.1.5 -> 1.1.6-rc.1, 1.1.6-rc.1 -> 1.1.6-rc.2
rem   bump-version.cmd Core release           1.1.6-rc.2 -> 1.1.6
rem   bump-version.cmd Core patch             1.1.5 -> 1.1.6 (also minor, major)
rem   bump-version.cmd Core minor-rc          1.1.5 -> 1.2.0-rc.1 (also patch-rc, major-rc)
rem   bump-version.cmd Core 1.3.0-rc.1        exactly that
rem
rem Several projects may be named at once. Edits the .csproj only: no build,
rem no commit, no publish.
setlocal
set "PS=powershell"
where pwsh >nul 2>nul && set "PS=pwsh"
%PS% -NoProfile -ExecutionPolicy Bypass -File "%~dp0bump-version.ps1" %*
set "RC=%ERRORLEVEL%"
if not "%RC%"=="0" echo. & echo [FAILED] exit %RC%
pause
exit /b %RC%
