$ErrorActionPreference = 'Stop'
$windowsRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$where = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$installation = & $where -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$installation) { throw 'Visual C++ build tools are required for the desktop timing probe.' }
$vcvars = Join-Path $installation 'VC/Auxiliary/Build/vcvars64.bat'
$editor = (Resolve-Path (Join-Path $windowsRoot 'WritingAssistant.TestEditor/bin/Release/net10.0-windows10.0.19041.0/win-x64')).Path
& (Join-Path $PSScriptRoot 'Build-DesktopProbe.cmd') $vcvars $editor
if ($LASTEXITCODE -ne 0) { throw 'The desktop timing probe failed to build.' }
