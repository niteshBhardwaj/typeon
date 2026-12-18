#Requires -Version 5.1
param(
    [Parameter(Mandatory)][ValidateSet('NVDA','JAWS','Displays','Idle')][string]$Check,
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
    if ($Check -eq 'Idle') {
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
