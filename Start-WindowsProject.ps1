#requires -Version 5.1
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$repo = $PSScriptRoot
$plan = Join-Path $repo 'docs/desktop-build-plan'
$runner = Join-Path $plan 'run-workflow.ps1'
if (-not (Test-Path -LiteralPath $runner -PathType Leaf)) {
    throw 'Extract the entire starter ZIP into the repository, then run this script from there.'
}

& $runner Run -Id TASK-01
$stateFolder = Join-Path $plan '.workflow'
$state = Get-Content -Raw -LiteralPath (Join-Path $stateFolder 'progress.json') | ConvertFrom-Json
if ($state.Tasks.'TASK-02'.Status -eq 'Done') {
    & $runner Next
    return
}

& $runner Run -Id TASK-02
$report = [System.Collections.Generic.List[string]]::new()
$missing = [System.Collections.Generic.List[string]]::new()
$report.Add("Repository: $repo")
$report.Add("Checked UTC: $([DateTime]::UtcNow.ToString('o'))")
$report.Add("Windows build: $([Environment]::OSVersion.Version)")
$report.Add("Architecture: $($env:PROCESSOR_ARCHITECTURE)")

function Test-DevTool([string]$Name, [string]$Option, [string]$Expected) {
    $tool = Get-Command $Name -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($tool) {
        $result = @(& $tool.Source $Option)
        if ($LASTEXITCODE -eq 0 -and ($result -match $Expected)) {
            $report.Add("$Name ($($tool.Source)): $($result -join ' ')")
            return
        }
    }
    $missing.Add($Name)
    $report.Add("$Name unavailable or does not meet the Windows MSVC development check.")
}

Test-DevTool dotnet '--list-sdks' '^\d+\.\d+\.\d+'
Test-DevTool cargo '--version' '^cargo \d'
Test-DevTool rustc '-vV' '^host: .+-pc-windows-msvc$'

$nativeTools = $env:VCToolsInstallDir
$locator = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
if (-not $nativeTools -and (Test-Path -LiteralPath $locator)) {
    $nativeTools = & $locator -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath | Select-Object -First 1
}
if ($nativeTools -and (Test-Path -LiteralPath $nativeTools -PathType Container)) {
    $report.Add("Visual C++ tools: $nativeTools")
} else { $missing.Add('Visual C++ x64/x86 build tools') }

$registry = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots' -ErrorAction SilentlyContinue
$kitRoots = @($env:WindowsSdkDir, $registry.KitsRoot10, (Join-Path ${env:ProgramFiles(x86)} 'Windows Kits/10')) | Where-Object { $_ } | Select-Object -Unique
$headers = @(foreach ($kit in $kitRoots) {
    $includeDir = Join-Path $kit 'Include'
    if (Test-Path -LiteralPath $includeDir -PathType Container) {
        foreach ($version in (Get-ChildItem -LiteralPath $includeDir -Directory)) {
            if (Test-Path -LiteralPath (Join-Path $version.FullName 'um/Windows.h')) { $version.FullName }
        }
    }
})
if ($headers.Count) { $report.Add("Windows SDK: $($headers -join ', ')") } else { $missing.Add('Windows SDK') }

$editor = Get-Command notepad.exe -ErrorAction SilentlyContinue | Select-Object -First 1
if ($editor) { $report.Add("Demo editor candidate: $($editor.Source)") }
else { $missing.Add('demo editor (record an alternative manually if Notepad is unavailable)') }

$proof = Join-Path $stateFolder 'TASK-02-environment.txt'
if ($missing.Count) { $report.Add("Missing: $($missing -join ', ')") }
[IO.File]::WriteAllLines($proof, $report.ToArray())
if ($missing.Count) {
    & $runner Block -Id TASK-02 -Reason ("Prerequisites to resolve: " + ($missing -join ', '))
    Write-Output "Environment report: $proof"
    Write-Output 'Follow START-HERE.md, open a new PowerShell window after installation, then run this script again.'
    return
}
& $runner Finish -Id TASK-02 -Evidence $proof
& $runner Next
