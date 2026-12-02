@echo off
setlocal
cd /d "%~dp0"

set "CSC=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" (
    set "CSC=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
)
if not exist "%CSC%" (
    echo [ERROR] .NET Framework csc.exe not found.
    exit /b 1
)

echo Building GoldTicker.exe using %CSC% ...
"%CSC%" /nologo /target:winexe /platform:anycpu /optimize+ /warn:4 /warnaserror+ ^
    /utf8output ^
    /reference:System.Drawing.dll ^
    /out:GoldTicker.exe ^
    src\NativeMethods.cs ^
    src\Config.cs ^
    src\ThemePalette.cs ^
    src\TrendData.cs ^
    src\GoldDataService.cs ^
    src\FloatingWindow.cs ^
    src\Program.cs

if errorlevel 1 (
    echo [ERROR] Build failed.
    exit /b 1
)

for %%F in (GoldTicker.exe) do echo [OK] Built %%~fF (%%~zF bytes)
endlocal
