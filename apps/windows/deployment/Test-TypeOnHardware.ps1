#Requires -Version 5.1
param(
    [Parameter(Mandatory)][ValidateSet('NVDA','JAWS','Displays')][string]$Check,
    [Parameter(Mandatory)][string]$OutputDirectory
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
if ($Check -ne 'Displays') {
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
    if ($Check -eq 'Displays') {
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
