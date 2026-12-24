@echo off
rem Run a DGL script once with the sd-cli of the 2.1 runtime (sdcpp21)
rem Usage: run_cli21.bat <script.dgl> <image, or - for none> [sd-cli arguments...]
rem   Pass further images as arguments: --dgl-input image2=@b.png
setlocal
call "%~dp0env.bat"
set ONEAPI_DEVICE_SELECTOR=level_zero:0
rem No VMM pool (as in run_cli.bat)
set GGML_SYCL_ENABLE_VMM=0
if not exist "%~dp0..\work\output" mkdir "%~dp0..\work\output"
cd /d "%~dp0..\work"
set IMG=--dgl-input image=@%2
if "%~2"=="-" set IMG=
"%~dp0..\sdcpp21\build\bin\sd-cli.exe" -M dgl --script %1 %IMG% %3 %4 %5 %6 %7 %8 %9
