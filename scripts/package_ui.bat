@echo off
setlocal
for /f "tokens=2 delims=:" %%a in ('chcp') do set /a ARQ_CP=%%a
chcp 65001 >nul
rem ArQ UI: build ArQ-UI.exe (one self-contained exe) and zip it with the sd-server and DLLs of the ArQ zip of the same version (win-x64)
rem Usage: package_ui.bat VERSION   e.g. package_ui.bat v0.13.0 (after package.bat v0.13.0)
rem Makes: ..\dist\windows\v0.13.0\ArQ-UI-v0.13.0-windows-x64.zip (stops if it exists; never overwrites)
rem The code page is UTF-8 (65001) while this runs and is restored at the end
set RC=0
if "%~1"=="" (
  echo usage: package_ui.bat v0.13.0
  set RC=1
) else (
  powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0package_ui.ps1" -Version %~1 || set RC=1
)
if %RC%==0 echo PACKAGE_UI_OK
chcp %ARQ_CP% >nul
exit /b %RC%
