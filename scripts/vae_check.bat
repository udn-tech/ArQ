@echo off
rem Run the fast VAE paths (v0.10.0) next to the old ones and compare: vae_check.bat <script.dgl> <image>
rem Make the DGL with: python tools\vae_check.py dgl > vae_check.dgl. The log is work\output\vae_check.log
rem Then sum it up with: python tools\vae_check.py log vae_check.log (VAE_CHECK_OK means they match)
setlocal
set GGML_SYCL_ARQ_CONV=2
set GGML_SYCL_ARQ_VAE_RMS=2
if not exist "%~dp0..\work\output" mkdir "%~dp0..\work\output"
call "%~dp0run_cli.bat" %1 %2 > "%~dp0..\work\output\vae_check.log" 2>&1
findstr /c:"cmp " "%~dp0..\work\output\vae_check.log" | find /c "cmp "
endlocal
