@echo off
setlocal
for /f "tokens=2 delims=:" %%a in ('chcp') do set /a ARQ_CP=%%a
chcp 65001 >nul
rem ArQ (packed): list the GPUs SYCL sees (no oneAPI environment needed)
rem ONEAPI_DEVICE_SELECTOR chooses the GPU (default level_zero:0)
rem The code page is UTF-8 (65001) while this runs and is restored at the end
if not defined ONEAPI_DEVICE_SELECTOR set ONEAPI_DEVICE_SELECTOR=level_zero:0
set PATH=%~dp0bin;%PATH%
"%~dp0bin\sd-cli.exe" --list-devices
set RC=%ERRORLEVEL%
chcp %ARQ_CP% >nul
exit /b %RC%
