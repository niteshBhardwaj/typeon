#Requires -Version 5.1
param(
    [Parameter(Mandatory)][ValidateSet('NVDA','JAWS','Displays','Idle','Touch','Pen')][string]$Check,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [ValidateRange(5,3600)][int]$Seconds = 300
)

# Interactive, opt-in checks. Never run automatically on Sandbox startup.
$ErrorActionPreference = 'Stop'
if (![Environment]::Is64BitProcess -or $PSVersionTable.PSEdition -ne 'Desktop') {
    throw 'Use 64-bit Windows PowerShell 5.1.'
}
$app = (Resolve-Path -LiteralPath "$PSScriptRoot/App/WritingAssistant.exe").Path
$editor = (Resolve-Path -LiteralPath "$PSScriptRoot/Editor/WritingAssistant.TestEditor.exe").Path
if (Get-Process WritingAssistant,WritingAssistant.TestEditor -ErrorAction SilentlyContinue) {
    throw 'Close the app and any previous editor fixture before testing.'
}
if ($Check -in 'NVDA','JAWS') {
    $reader = if ($Check -eq 'JAWS') { 'jfw' } else { 'nvda' }
    $session = [Diagnostics.Process]::GetCurrentProcess().SessionId
    if (!(Get-Process $reader -ErrorAction SilentlyContinue | Where-Object SessionId -eq $session)) {
        throw "Start $Check in this session before testing."
    }
}
if (Test-Path -LiteralPath $OutputDirectory) { throw 'Choose a fresh output directory.' }
$folder = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
$shell = Join-Path $PSHOME 'powershell.exe'
$previous = $env:TYPEON_QA_SELF_CONTAINED
try {
    $env:TYPEON_QA_SELF_CONTAINED = '1'
    if ($Check -in 'Touch','Pen') {
        Add-Type 'using System.Runtime.InteropServices; public static class TypeOnDigitizer { [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index); }'
        $bits = [TypeOnDigitizer]::GetSystemMetrics(94)
        $mask = if ($Check -eq 'Touch') { 3 } else { 12 }
        if (!($bits -band 128) -or !($bits -band $mask)) {
            throw "Windows reports no ready $Check digitizer. Manual test not run."
        }
        & $shell -NoProfile -NonInteractive -File "$PSScriptRoot/Test-WriteWithTypeOn.ps1" -AppPath $app -EditorPath $editor -VideoFlow -Tap $Check -ManualTap -OutputDirectory "$folder/$Check" |
            Tee-Object -FilePath "$folder/$Check.log"
        if ($LASTEXITCODE) { throw "$Check marker check failed." }
        if ((Read-Host "If you used a physical $Check contact, type $Check to confirm") -ne $Check) {
            throw "Physical $Check input was not confirmed."
        }
        "Operator confirmed physical $Check contact at $([DateTimeOffset]::Now.ToString('o'))" |
            Tee-Object -FilePath "$folder/$Check.log" -Append
    } elseif ($Check -eq 'Idle') {
        foreach ($mode in 'Enabled','Paused','Excluded') {
            $options = @()
            if ($mode -eq 'Paused') { $options += '-Paused' }
            if ($mode -eq 'Excluded') { $options += '-ExcludeEditor' }
            & $shell -NoProfile -NonInteractive -File "$PSScriptRoot/Measure-Idle.ps1" -AppPath $app -EditorPath $editor -Seconds $Seconds -OutputDirectory "$folder/$mode" @options |
                Tee-Object -FilePath "$folder/$mode.log"
            if ($LASTEXITCODE) { throw "$mode idle check failed." }
            $result = Get-Content -Raw -LiteralPath "$folder/$mode/summary.json" | ConvertFrom-Json
            if (!$result.Uninterrupted) { throw "Input interrupted the $mode idle check. Repeat in a quiet session." }
            if ($result.IdleReads -ne 0) { throw "Unexpected editor reads during $mode idle measurement." }
        }
    } elseif ($Check -eq 'Displays') {
        & $shell -NoProfile -NonInteractive -File "$PSScriptRoot/Test-InlineReview.ps1" -AppPath $app -EditorPath $editor -CheckDisplayDrag -OutputDirectory "$folder/Displays" |
            Tee-Object -FilePath "$folder/Displays.log"
        if ($LASTEXITCODE) { throw 'Display check failed.' }
    } else {
        foreach ($mode in 'Shortcut','Launcher') {
            & $shell -NoProfile -NonInteractive -File "$PSScriptRoot/Test-ReviewKeyboard.ps1" -AppPath $app -EditorPath $editor -ExpectedReader $Check -OpenWith $mode -OutputDirectory "$folder/$mode" |
                Tee-Object -FilePath "$folder/$mode.log"
            if ($LASTEXITCODE) { throw "$Check $mode check failed." }
        }
    }
} finally {
    $env:TYPEON_QA_SELF_CONTAINED = $previous
}
