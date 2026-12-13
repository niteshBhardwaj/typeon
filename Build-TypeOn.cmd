@echo off
setlocal

set "typeon_bash=%ProgramFiles%\Git\bin\bash.exe"
if not exist "%typeon_bash%" set "typeon_bash=%LOCALAPPDATA%\Programs\Git\bin\bash.exe"
if not exist "%typeon_bash%" (
    echo Git Bash was not found. Install Git for Windows or run build-typeon.sh in Git Bash.
    if "%~1"=="" if not defined CI pause
    exit /b 1
)

pushd "%~dp0" || exit /b 1
"%typeon_bash%" ./build-typeon.sh %*
set "typeon_exit=%errorlevel%"
popd
if not "%typeon_exit%"=="0" if "%~1"=="" if not defined CI pause
exit /b %typeon_exit%
