@echo off
rem ArQ: start the sd-server of the 2.1 runtime (sdcpp21, Qwen-Image 2.1)
rem Usage: start_server21.bat [port] [sd-server arguments...] (default port 7862)
rem   e.g. start_server21.bat 7862 --max-ram 36 --max-vram "SYCL0=13"
rem Listens on 127.0.0.1 only. The rest is as in start_server.bat
setlocal
call "%~dp0env.bat"
set PORT=%~1
if "%PORT%"=="" set PORT=7862
set ONEAPI_DEVICE_SELECTOR=level_zero:0
set GGML_SYCL_ENABLE_VMM=0
if not defined ARQ_MODEL_DIR echo ARQ_MODEL_DIR is not set (scripts\local.bat) & exit /b 1
if not exist "%~dp0..\work\output" mkdir "%~dp0..\work\output"
cd /d "%~dp0..\work"
"%~dp0..\sdcpp21\build\bin\sd-server.exe" -l 127.0.0.1 --listen-port %PORT% --model-dir "%ARQ_MODEL_DIR%" --output-dir "%~dp0..\work\output" --weight-residency-ttl -1 %2 %3 %4 %5 %6 %7 %8 %9
