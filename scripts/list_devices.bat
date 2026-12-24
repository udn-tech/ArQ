@echo off
rem List the GPUs SYCL sees (ONEAPI_DEVICE_SELECTOR=level_zero:0 keeps only the first one)
call "%~dp0env.bat"
set ONEAPI_DEVICE_SELECTOR=level_zero:0
"%~dp0..\sdcpp\build\bin\sd-cli.exe" --list-devices
