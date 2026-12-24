@echo off
rem ArQ: start sd-server. Weights stay in main memory once read (--weight-residency-ttl -1)
rem Usage: start_server.bat [port] [sd-server arguments...]
rem   e.g. start_server.bat 7861 --max-ram 40 --max-vram "SYCL0=14"
rem Listens on 127.0.0.1 only (sd-server has no key). From another machine, forward the port with ssh -L
rem ARQ_MODEL_DIR is the folder of the weights. Put per-machine values in scripts\local.bat (read by env.bat; not in git)
setlocal
call "%~dp0env.bat"
set PORT=%~1
if "%PORT%"=="" set PORT=7861
set ONEAPI_DEVICE_SELECTOR=level_zero:0
rem On Windows the VMM pool does not give VRAM back when freed, so use the plain pool (it returns unused memory when short)
set GGML_SYCL_ENABLE_VMM=0
if not defined ARQ_MODEL_DIR echo ARQ_MODEL_DIR is not set (scripts\local.bat) & exit /b 1
if not exist "%~dp0..\work\output" mkdir "%~dp0..\work\output"
cd /d "%~dp0..\work"
"%~dp0..\sdcpp\build\bin\sd-server.exe" -l 127.0.0.1 --listen-port %PORT% --model-dir "%ARQ_MODEL_DIR%" --output-dir "%~dp0..\work\output" --weight-residency-ttl -1 %2 %3 %4 %5 %6 %7 %8 %9
