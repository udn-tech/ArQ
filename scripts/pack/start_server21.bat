@echo off
setlocal
for /f "tokens=2 delims=:" %%a in ('chcp') do set /a ARQ_CP=%%a
chcp 65001 >nul
rem ArQ (packed): start the sd-server of the 2.1 runtime (sd-server-qwen21.exe, for Qwen-Image 2.1). No oneAPI environment is needed (the DLLs are in bin)
rem Usage: start_server21.bat [port] [sd-server arguments]
rem   e.g. start_server21.bat 7862 --max-ram 40 --max-vram "SYCL0=13"
rem ARQ_MODEL_DIR is the folder of the weights (default: models in this folder). Images go to work\output
rem Listens on 127.0.0.1 only (sd-server has no key). From another machine, forward the port with ssh -L
rem The code page is UTF-8 (65001) while this runs and is restored at the end
set PORT=%~1
if "%PORT%"=="" set PORT=7862
if not defined ARQ_MODEL_DIR set ARQ_MODEL_DIR=%~dp0models
if not defined ONEAPI_DEVICE_SELECTOR set ONEAPI_DEVICE_SELECTOR=level_zero:0
rem On Windows the VMM pool does not give VRAM back when freed, so use the plain pool (GGML_SYCL_ENABLE_VMM=0)
set GGML_SYCL_ENABLE_VMM=0
set PATH=%~dp0bin;%PATH%
if not exist "%~dp0work\output" mkdir "%~dp0work\output"
cd /d "%~dp0work"
"%~dp0bin\sd-server-qwen21.exe" -l 127.0.0.1 --listen-port %PORT% --model-dir "%ARQ_MODEL_DIR%" --output-dir "%~dp0work\output" --weight-residency-ttl -1 %2 %3 %4 %5 %6 %7 %8 %9
set RC=%ERRORLEVEL%
chcp %ARQ_CP% >nul
exit /b %RC%
