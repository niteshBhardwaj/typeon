param([Parameter(Mandatory)][ValidateSet('msedge','chrome')][string]$Browser,
    [Parameter(Mandatory)][ValidatePattern('^TypeOn-fixture-[a-f0-9-]{36}$')][string]$Title,
    [Parameter(Mandatory)][ValidateSet('Flow','Other','Mail')][string]$Scenario)
$ErrorActionPreference = 'Stop'
& "$PSScriptRoot/Use-DesktopRuntime.ps1"
. "$PSScriptRoot/ReviewProbe.ps1"
. "$PSScriptRoot/WritingProbe.ps1"
Add-Type -AssemblyName System.Windows.Forms
if (Get-Process WritingAssistant -ErrorAction SilentlyContinue) { throw 'Close TypeOn before this isolated test.' }
$fixture = @(Get-Process $Browser | Where-Object { $_.MainWindowTitle.StartsWith($Title) })
if ($fixture.Count -ne 1) { throw 'Expected one disposable test browser.' }
$fixture = $fixture[0]
$exe = (Resolve-Path "$PSScriptRoot/../WritingAssistant/bin/Release/net10.0-windows10.0.19041.0/win-x64/WritingAssistant.exe").Path
$output = (New-Item -ItemType Directory -Path "$PSScriptRoot/../../../evidence/build/$Title-$Scenario-$PID").FullName
$profilePath = (New-Item -ItemType Directory -Path "$output/profile").FullName
'{"finished":true}' | Set-Content "$profilePath/first-use.json" -Encoding ascii
$trace = "$output/focus.tsv"
$dpi = [InlineProbe]::SetThreadDpiAwarenessContext([IntPtr](-4))
$assistant = $null
try {
    [InlineProbe]::ActivateEditor($fixture.Id, $fixture.MainWindowHandle)
    $options = @(('"--preferences-dir=' + $profilePath + '"'), ('"--focus-trace=' + $trace + '"'))
    $assistant = Start-Process $exe -ArgumentList $options -WindowStyle Hidden -PassThru
    $dot = Get-WritingControl 'ExternalWritingDot'
    $rect = $dot.Current.BoundingRectangle
    $center = New-Object InlineProbe+Point
    $center.X = $rect.X + $rect.Width / 2
    $center.Y = $rect.Y + $rect.Height / 2
    Wait-InlineResult 'painted marker' { Test-WritingDotPaint $center } | Out-Null
    if ([InlineProbe]::GetForegroundWindow() -ne $fixture.MainWindowHandle) { throw 'Fixture lost focus.' }
    Invoke-WritingControl 'ExternalWritingDot'
    Wait-InlineResult 'focused unobscured prompt' { Test-WritingPromptFront (Find-WritingControl 'WritingPrompt') } | Out-Null
    $expected = @{Flow='Describe the video you want';Mail='Draft a follow-up';Other='Help me start'}
    $first = Get-WritingControl 'WritingStarter0'
    if ($first.Current.Name -ne $expected[$Scenario]) { throw "Wrong context for $Scenario" }
    if ($Scenario -eq 'Flow') {
        if ((Get-WritingControl 'WritingStarter1').Current.Name -ne 'Give a reference or idea') { throw 'Wrong second suggestion.' }
        if ((Get-WritingControl 'WritingDisclosure').Current.Name -notlike '*offline example*') { throw 'Expected offline example only.' }
        Invoke-WritingControl 'WritingStarter0'
        Get-WritingControl 'WritingPreview' | Out-Null
    }
    Invoke-WritingControl 'WritingClose'
    Wait-InlineResult 'editor restored' { [InlineProbe]::GetForegroundWindow() -eq $fixture.MainWindowHandle } | Out-Null
    if (Select-String -LiteralPath $trace -Pattern 'DraftRequested|DraftApplied' -Quiet) { throw 'Unexpected request or edit.' }
    Write-Output "PASS $Browser $Scenario marker, foreground writer, automatic context and dismissal"
} finally {
    [void][InlineProbe]::SetThreadDpiAwarenessContext($dpi)
    if ($assistant -and !$assistant.HasExited) { $assistant.Kill(); $assistant.WaitForExit(5000) | Out-Null }
}
