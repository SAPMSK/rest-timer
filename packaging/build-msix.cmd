@echo off
rem ============================================================================
rem  RestTimer → RestTimer.msix (Microsoft Store / сайдлоад)
rem  Требуется makeappx.exe из Windows SDK (winget install Microsoft.WindowsSDK.10.0.26100
rem  или Visual Studio Build Tools). На GitHub Actions (windows-latest) он уже есть.
rem ============================================================================
setlocal
cd /d "%~dp0"

set "MAKEAPPX="
for /d %%D in ("%ProgramFiles(x86)%\Windows Kits\10\bin\10.*") do if exist "%%D\x64\makeappx.exe" set "MAKEAPPX=%%D\x64\makeappx.exe"
if not defined MAKEAPPX for /f "delims=" %%F in ('where makeappx.exe 2^>nul') do set "MAKEAPPX=%%F"
if not defined MAKEAPPX (
  echo [ERROR] makeappx.exe не найден.
  echo         Установите Windows SDK:  winget install Microsoft.WindowsSDK.10.0.26100
  exit /b 1
)

if not exist "..\RestTimer.exe" (
  echo [ERROR] ..\RestTimer.exe не найден — сначала запустите build.cmd в корне репозитория.
  exit /b 1
)

if exist stage rmdir /s /q stage
mkdir stage
copy /y "..\RestTimer.exe" "stage\RestTimer.exe" >nul
copy /y "AppxManifest.xml" "stage\AppxManifest.xml" >nul
xcopy /y /e /q "Assets" "stage\Assets\" >nul

"%MAKEAPPX%" pack /d stage /p RestTimer.msix /o
if errorlevel 1 (
  echo [ERROR] makeappx не смог собрать пакет
  exit /b 1
)

for %%A in (RestTimer.msix) do echo [OK] %%~fA  (%%~zA байт)
echo.
echo Дальше:
echo   * в Microsoft Store: загрузите RestTimer.msix в Partner Center (подпись Store сделает сам);
echo   * для сайдлоада: подпишите сертификатом разработчика
echo       signtool sign /fd SHA256 /a /f ^<cert.pfx^> /p ^<пароль^> RestTimer.msix
endlocal
