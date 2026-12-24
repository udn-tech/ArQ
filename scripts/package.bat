@echo off
setlocal
for /f "tokens=2 delims=:" %%a in ('chcp') do set /a ARQ_CP=%%a
chcp 65001 >nul
rem ArQ: pack the built sd-server etc. into a zip named after the version (does not build)
rem Usage: package.bat VERSION   e.g. package.bat v0.1.0
rem Makes: ..\dist\windows\v0.1.0\ArQ-v0.1.0-windows-x64-sycl.zip (stops if it exists; never overwrites)
rem The code page is UTF-8 (65001) while this runs and is restored at the end
set RC=0
if "%~1"=="" (
  echo usage: package.bat v0.1.0
  set RC=1
) else (
  powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0package.ps1" -Version %~1 || set RC=1
)
if %RC%==0 echo PACKAGE_OK
chcp %ARQ_CP% >nul
exit /b %RC%
