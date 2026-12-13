$ErrorActionPreference = 'Stop'
$windowsRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$where = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$installation = if (Test-Path -LiteralPath $where) {
    & $where -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
}
$editor = (Resolve-Path (Join-Path $windowsRoot 'WritingAssistant.TestEditor/bin/Release/net10.0-windows10.0.19041.0/win-x64')).Path
$build = Join-Path $PSScriptRoot 'Build-DesktopProbe.cmd'
if ($installation) {
    & $build (Join-Path $installation 'VC/Auxiliary/Build/vcvars64.bat') $editor
} else {
    $tools = Join-Path $env:LOCALAPPDATA 'TypeOn/BuildTools'
    $include = Get-ChildItem -LiteralPath (Join-Path $tools 'sdk/c/Include') -Directory -ErrorAction SilentlyContinue |
        Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'um/d3d11.h') } |
        Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
    if (!$include -or !(Test-Path -LiteralPath (Join-Path $tools 'vc/include/memory')) -or
        !(Test-Path -LiteralPath (Join-Path $tools 'vc/bin/Hostx64/x64/cl.exe'))) {
        throw 'Install Visual C++ x64 build tools and Windows SDK headers for the desktop timing probe.'
    }
    & $build --local $editor $include.FullName
}
if ($LASTEXITCODE -ne 0) { throw 'The desktop timing probe failed to build.' }
