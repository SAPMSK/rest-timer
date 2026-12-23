@echo off
rem RestTimer build script.
rem Uses csc.exe that ships with Windows (.NET Framework 4.x) - nothing to download.
setlocal
cd /d "%~dp0"

set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo [ERROR] csc.exe not found. Install .NET Framework 4.x.
  exit /b 1
)

set "ICON="
if exist "app.ico" set "ICON=/win32icon:app.ico"

"%CSC%" /nologo /target:winexe /optimize+ /debug- /platform:anycpu ^
  /win32manifest:app.manifest %ICON% ^
  /out:RestTimer.exe Program.cs ^
  /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Core.dll
if errorlevel 1 (
  echo [ERROR] build failed
  exit /b 1
)

for %%A in (RestTimer.exe) do echo [OK] %%~fA  (%%~zA bytes)
endlocal
