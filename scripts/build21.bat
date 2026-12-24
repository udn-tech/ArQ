@echo off
setlocal
for /f "tokens=2 delims=:" %%a in ('chcp') do set /a ARQ_CP=%%a
chcp 65001 >nul
rem ArQ: build the Qwen-Image 2.1 runtime (a newer sd.cpp) with SYCL (Intel GPU)
rem It has its own folders, sdcpp21 and patches\qwen21, apart from the 25xx one (build.bat, sdcpp, patches)
rem Usage: build21.bat [work folder]  (default: the folder above this script)
rem Keep this file ASCII only (see build.bat; test_bat_files_are_ascii_and_crlf)
set ARQ_RC=1
set ROOT=%~1
if "%ROOT%"=="" set ROOT=%~dp0..
rem Make the work folder a path without .. (the prefix strip_paths.cmake removes from __FILE__)
for %%i in ("%ROOT%") do set ROOT=%%~fi
set ROOT_FWD=%ROOT:\=/%
set STRIP_CMAKE=%~dp0strip_paths.cmake
set STRIP_CMAKE=%STRIP_CMAKE:\=/%
set SDCPP21_COMMIT=43c763e
call "%~dp0env.bat"
if not exist "%ROOT%\sdcpp21" (
  git clone https://github.com/leejet/stable-diffusion.cpp "%ROOT%\sdcpp21" || goto :end
)
cd /d "%ROOT%\sdcpp21"
git checkout -q %SDCPP21_COMMIT% || goto :end
git submodule update --init --depth 1 ggml thirdparty/libwebp || goto :end
rem Patches (applied unless they already are)
git apply --check "%ROOT%\patches\qwen21\0001-sdcpp-qwen21-sycl.patch" >nul 2>&1 && git apply "%ROOT%\patches\qwen21\0001-sdcpp-qwen21-sycl.patch"
cd ggml
git apply --check "%ROOT%\patches\qwen21\0002-ggml-sycl-qwen21.patch" >nul 2>&1 && git apply "%ROOT%\patches\qwen21\0002-ggml-sycl-qwen21.patch"
cd ..
cmake -S . -B build -G Ninja -DCMAKE_BUILD_TYPE=Release -DSD_SYCL=ON -DCMAKE_C_COMPILER=cl -DCMAKE_CXX_COMPILER=icx -DGGML_SYCL_TARGET=INTEL "-DCMAKE_PROJECT_INCLUDE=%STRIP_CMAKE%" "-DARQ_STRIP_ROOT=%ROOT_FWD%" || goto :end
cmake --build build --config Release -j 12 || goto :end
set ARQ_RC=0
echo BUILD21_OK
:end
chcp %ARQ_CP% >nul
exit /b %ARQ_RC%
