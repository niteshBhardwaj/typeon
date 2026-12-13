@echo off
setlocal
if "%~1"=="--local" goto localtools
call "%~1" >nul
if errorlevel 1 exit /b %errorlevel%
goto compile
:localtools
set "tools=%LOCALAPPDATA%\TypeOn\BuildTools"
set "PATH=%tools%\vc\bin\Hostx64\x64;%PATH%"
set "INCLUDE=%tools%\vc\include;%~3\ucrt;%~3\shared;%~3\um;%~3\winrt"
set "LIB=%tools%\vc\lib\x64;%tools%\sdk\c\um\x64;%tools%\sdk\c\ucrt\x64"
:compile
pushd "%~2"
if errorlevel 1 exit /b 1
cl /nologo /W4 /std:c++17 /EHsc /O2 /LD "%~dp0DesktopProbe.cpp" /link d3d11.lib dxgi.lib dwmapi.lib /out:typeon_desktop_probe.dll
set "typeOnProbeResult=%errorlevel%"
popd
exit /b %typeOnProbeResult%
