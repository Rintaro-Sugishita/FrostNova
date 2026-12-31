@echo off
setlocal
rem ============================================================
rem  Builds frostnova-sharepoint into .artifacts\bin\sharepoint-host:
rem    portable\   needs the .NET 10 runtime, runs on every OS
rem                (dotnet frostnova-sharepoint.dll)
rem    <rid>\      one file that needs no .NET
rem  Usage: publish-sharepoint-host.cmd [rid ...]
rem         such as win-x64 linux-x64 osx-arm64; default win-x64
rem  Publishes nothing to the outside.
rem ============================================================
cd /d "%~dp0"
set "PROJECT=FrostNova.Core.ExcelWork.SharePoint.Host"
set "OUT=.artifacts\bin\sharepoint-host"
set "RIDS=%*"
if "%RIDS%"=="" set "RIDS=win-x64"

rem nuget.config names a folder on a drive that not every machine has.
if not exist D:\ set "NUGET_PACKAGES=%~dp0.artifacts\bin\nuget"
if not exist ".localNuget" mkdir ".localNuget"

dotnet publish "%PROJECT%" -c Release -v q -nologo -p:UseAppHost=false -p:GeneratePackageOnBuild=false -o "%OUT%\portable" || goto failed
for %%r in (%RIDS%) do (
    dotnet publish "%PROJECT%" -c Release -v q -nologo -r %%r --self-contained true -p:GeneratePackageOnBuild=false -o "%OUT%\%%r" || goto failed
)
echo.
echo === Done: %~dp0%OUT% ===
exit /b 0

:failed
echo.
echo *** PUBLISH FAILED ***
exit /b 1
