@echo off
setlocal
for /f "tokens=2 delims=:" %%a in ('chcp') do set /a ARQ_CP=%%a
chcp 65001 >nul
rem ArQ (packed): run a DGL script once with the sd-cli of the 2.1 runtime (for tests; no oneAPI environment needed)
rem Usage: run_cli21.bat script.dgl image [sd-cli arguments]
rem The weights are the paths in the DGL. Images go to work\output
rem The code page is UTF-8 (65001) while this runs and is restored at the end
if not defined ONEAPI_DEVICE_SELECTOR set ONEAPI_DEVICE_SELECTOR=level_zero:0
rem On Windows the VMM pool does not give VRAM back when freed, so use the plain pool (GGML_SYCL_ENABLE_VMM=0)
set GGML_SYCL_ENABLE_VMM=0
set PATH=%~dp0bin;%PATH%
if not exist "%~dp0work\output" mkdir "%~dp0work\output"
cd /d "%~dp0work"
"%~dp0bin\sd-cli-qwen21.exe" -M dgl --script %1 --dgl-input image=@%2 %3 %4 %5 %6 %7 %8 %9
set RC=%ERRORLEVEL%
chcp %ARQ_CP% >nul
exit /b %RC%
