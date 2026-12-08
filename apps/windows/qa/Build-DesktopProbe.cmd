@echo off
call "%~1" >nul
if errorlevel 1 exit /b %errorlevel%
pushd "%~2"
cl /nologo /W4 /std:c++17 /EHsc /O2 /LD "%~dp0DesktopProbe.cpp" /link d3d11.lib dxgi.lib dwmapi.lib /out:typeon_desktop_probe.dll
set "typeOnProbeResult=%errorlevel%"
popd
exit /b %typeOnProbeResult%
