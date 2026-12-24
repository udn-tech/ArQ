@echo off
rem Run a DGL script once with sd-cli (for tests): run_cli.bat <script.dgl> <image> [sd-cli arguments...]
rem Works in ..\work (output in work\output). Uses only the first Level Zero GPU (level_zero:0)
setlocal
call "%~dp0env.bat"
set ONEAPI_DEVICE_SELECTOR=level_zero:0
rem On Windows the VMM pool does not give VRAM back when freed, so use the plain pool (it returns unused memory when short)
set GGML_SYCL_ENABLE_VMM=0
if not exist "%~dp0..\work\output" mkdir "%~dp0..\work\output"
cd /d "%~dp0..\work"
"%~dp0..\sdcpp\build\bin\sd-cli.exe" -M dgl --script %1 --dgl-input image=@%2 %3 %4 %5 %6 %7 %8 %9
