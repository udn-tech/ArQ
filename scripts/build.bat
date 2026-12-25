@echo off
setlocal
for /f "tokens=2 delims=:" %%a in ('chcp') do set /a ARQ_CP=%%a
chcp 65001 >nul
rem ArQ: patch sd.cpp (a fixed commit) and build it with SYCL (Intel GPU)
rem Usage: build.bat [work folder]  (default: the folder above this script)
rem The code page is UTF-8 (65001) while this runs and is restored at the end. Keep this file ASCII only: over ssh chcp may
rem have no effect, and other characters could then swallow a line break (test_bat_files_are_ascii_and_crlf)
set ARQ_RC=1
set ROOT=%~1
if "%ROOT%"=="" set ROOT=%~dp0..
rem Make the work folder a path without .. (the prefix strip_paths.cmake removes from __FILE__)
for %%i in ("%ROOT%") do set ROOT=%%~fi
set ROOT_FWD=%ROOT:\=/%
set STRIP_CMAKE=%~dp0strip_paths.cmake
set STRIP_CMAKE=%STRIP_CMAKE:\=/%
set SDCPP_COMMIT=571e42f
call "%~dp0env.bat"
if not exist "%ROOT%\sdcpp" (
  git clone https://github.com/leejet/stable-diffusion.cpp "%ROOT%\sdcpp" || goto :end
)
cd /d "%ROOT%\sdcpp"
git checkout -q %SDCPP_COMMIT% || goto :end
git submodule update --init --depth 1 ggml thirdparty/libwebp || goto :end
rem Patches (applied unless they already are)
git apply --check "%ROOT%\patches\0001-sdcpp-qwen-edit-sycl.patch" >nul 2>&1 && git apply "%ROOT%\patches\0001-sdcpp-qwen-edit-sycl.patch"
cd ggml
git apply --check "%ROOT%\patches\0002-ggml-sycl-fp8-e4m3.patch" >nul 2>&1 && git apply "%ROOT%\patches\0002-ggml-sycl-fp8-e4m3.patch"
cd ..
rem Keep the work folder path (it has the user name) out of __FILE__ in the binaries (v0.15.0, for distribution)
cmake -S . -B build -G Ninja -DCMAKE_BUILD_TYPE=Release -DSD_SYCL=ON -DCMAKE_C_COMPILER=cl -DCMAKE_CXX_COMPILER=icx -DGGML_SYCL_TARGET=INTEL "-DCMAKE_PROJECT_INCLUDE=%STRIP_CMAKE%" "-DARQ_STRIP_ROOT=%ROOT_FWD%" || goto :end
cmake --build build --config Release -j 12 || goto :end
set ARQ_RC=0
echo BUILD_OK
:end
chcp %ARQ_CP% >nul
exit /b %ARQ_RC%
