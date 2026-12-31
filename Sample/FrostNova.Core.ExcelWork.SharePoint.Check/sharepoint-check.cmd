@echo off
setlocal
rem ============================================================
rem  Tries FrostNova.Core.ExcelWork.SharePoint on a real
rem  SharePoint. Needs only the .NET 10 SDK; everything it
rem  downloads or builds stays in this repository.
rem  See README.md in this folder.
rem ============================================================
for %%d in ("%~dp0..\..") do set "ROOT=%%~fd"
cd /d "%ROOT%"

dotnet --list-sdks 2>nul | findstr /b "10." >nul
if errorlevel 1 (
    echo The .NET 10 SDK is missing. Install it, open a new window and try again:
    echo     winget install Microsoft.DotNet.SDK.10
    pause
    exit /b 1
)

rem nuget.config names folders that only exist on the development machine.
set "NUGET_PACKAGES=%ROOT%\.artifacts\bin\nuget"
if not exist ".localNuget" mkdir ".localNuget"

echo Building. The first time takes a few minutes.
dotnet build "Sample\FrostNova.Core.ExcelWork.SharePoint.Check" -c Debug -v q -nologo -p:GeneratePackageOnBuild=false
if errorlevel 1 (
    echo.
    echo *** BUILD FAILED ***
    pause
    exit /b 1
)
echo.
dotnet run --project "Sample\FrostNova.Core.ExcelWork.SharePoint.Check" -c Debug --no-build -- "%~dp0sharepoint-check-result.txt"
pause
