# Match the developer launcher's runtime search for QA processes started
# directly from PowerShell. Leave system settings and published apps alone.
$ErrorActionPreference = 'Stop'
if ($env:TYPEON_QA_SELF_CONTAINED -eq '1') { return }
foreach ($candidate in @($env:DOTNET_ROOT_X64, $env:DOTNET_ROOT,
        (Join-Path $HOME '.dotnet'), (Join-Path $env:ProgramFiles 'dotnet'))) {
    if (!$candidate -or !(Test-Path -LiteralPath (Join-Path $candidate 'dotnet.exe') -PathType Leaf)) { continue }
    $desktop = Join-Path $candidate 'shared/Microsoft.WindowsDesktop.App'
    if (!(Test-Path -LiteralPath $desktop -PathType Container)) { continue }
    if (Get-ChildItem -LiteralPath $desktop -Directory -Filter '10.*' | Select-Object -First 1) {
        $env:DOTNET_ROOT_X64 = $candidate
        $env:DOTNET_ROOT = $candidate
        # PowerShell installed as a .NET tool also launches dotnet by name.
        if (($env:Path -split ';')[0] -ne $candidate) { $env:Path = "$candidate;$env:Path" }
        break
    }
}
