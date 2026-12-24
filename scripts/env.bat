@echo off
rem ArQ: set up the MSVC + oneAPI environment (vcvars64 + setvars)
rem Put per-machine values (ARQ_MODEL_DIR etc.) in scripts\local.bat (read if it exists; not in git)
if exist "%~dp0local.bat" call "%~dp0local.bat"
call "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat" >nul
if errorlevel 1 echo vcvars failed
call "C:\Program Files (x86)\Intel\oneAPI\setvars.bat" intel64 --force >nul
if errorlevel 1 echo setvars failed
set PATH=C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin;C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\Common7\IDE\CommonExtensions\Microsoft\CMake\Ninja;%PATH%
