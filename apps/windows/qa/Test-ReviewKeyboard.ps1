param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$AppPath,
    [switch]$RequireSpokenConfirmation,
    [ValidateSet('Launcher','Shortcut')][string]$OpenWith = 'Launcher'
)

# Only a clean profile and the foreground synthetic editor participate in this test.
$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'Use-DesktopRuntime.ps1')
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$runtime = 'bin/Release/net10.0-windows10.0.19041.0/win-x64'
$app = if ($AppPath) { (Resolve-Path -LiteralPath $AppPath).Path } else {
    (Resolve-Path (Join-Path $root "WritingAssistant/$runtime/WritingAssistant.exe")).Path
}
$editor = (Resolve-Path (Join-Path $root "WritingAssistant.TestEditor/$runtime/WritingAssistant.TestEditor.exe")).Path
if (Get-Process WritingAssistant -ErrorAction SilentlyContinue) {
    throw 'Close other TypeOn instances before testing the review shortcut.'
}
$folder = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
$trace = Join-Path $folder 'focus.tsv'
$report = Join-Path $folder 'keyboard.json'
$options = @(
    '--qa-test-editor-only'
    '"--preferences-dir={0}/profiles"' -f $folder
    '"--exclusions-file={0}/exclusions.json"' -f $folder
    '"--focus-trace={0}"' -f $trace
)
$assistant = Start-Process -FilePath $app -WindowStyle Hidden -ArgumentList $options -PassThru
$fixture = $null
try {
    $startup = [Diagnostics.Stopwatch]::StartNew()
    while (!(Test-Path -LiteralPath $trace) -or !(Select-String -LiteralPath $trace -SimpleMatch 'FloatingLauncherShown' -Quiet)) {
        if ($assistant.HasExited -or $startup.Elapsed.TotalSeconds -gt 30) { throw 'The test launcher did not start.' }
        Start-Sleep -Milliseconds 100
    }
    $arguments = '"--latency-fixture={0}" --card-owner={1} --review-speech --wait-for-foreground' -f $report,$assistant.Id
    if ($OpenWith -eq 'Shortcut') { $arguments += ' --review-keyboard' }
    $fixture = Start-Process -FilePath $editor -ArgumentList $arguments -PassThru
    $null = $fixture.Handle
    if (!$fixture.WaitForExit(52000)) { throw 'Keyboard review timed out.' }
    if (Test-Path -LiteralPath "$report.error") { throw (Get-Content -LiteralPath "$report.error" -Raw) }
    if ($fixture.ExitCode -ne 0 -or !(Test-Path -LiteralPath $report)) { throw 'No keyboard review results.' }
    $events = Get-Content -LiteralPath $trace | ForEach-Object {
        $columns = $_ -split "`t"
        if ($columns[2] -eq 'ReadAttempt' -and $columns[3] -ne $fixture.Id) {
            throw 'A read targeted a process outside the fixture.'
        }
        $columns[2]
    }
    $initialFocus = if ($OpenWith -eq 'Launcher') { 'ReviewFocusDocumentOccurrences' } else { 'ReviewFocusOccurrences' }
    if ($RequireSpokenConfirmation) {
        if (@($events -eq 'ReviewSpokenConfirmation').Count -ne 1 -or
            [array]::IndexOf($events, 'ReviewSpokenConfirmation') -le [array]::IndexOf($events, 'ReviewApplied')) {
            throw 'Expected one screen reader confirmation after the edit.'
        }
        Write-Output 'The screen reader accepted one confirmation after the edit.'
    }
    foreach ($expected in 'ReadAttempt',$initialFocus,'ReviewSuggestionSelected','ReviewFocusAlternatives',
        'ReviewAlternativesOpened','ReviewAlternativesClosed','ReviewEscape',
        'ReviewFocusPrimary','ReviewAcceptRequested','ReviewKeyboardAccept','ReviewApplied','ReviewFocusRestored') {
        if ($expected -notin $events) { throw "Missing keyboard review event $expected." }
    }
    if ([array]::IndexOf($events, 'ReviewAlternativesOpened') -ge [array]::IndexOf($events, 'ReviewAlternativesClosed') -or
        [array]::IndexOf($events, 'ReviewAlternativesClosed') -ge [array]::IndexOf($events, 'ReviewEscape')) {
        throw 'Escape must close the alternatives list before dismissing the review.'
    }
    if (@($events -eq 'ReviewAcceptDispatched').Count -ne 1 -or @($events -eq 'ReviewApplied').Count -ne 1) {
        throw 'Expected exactly one correction in the native editor.'
    }
    $ticks = @(Get-Content -LiteralPath $trace | ForEach-Object {
        if ($_ -match '\tReviewAccept(Requested|Dispatched)\t.*qpc=(\d+)$') { [long]$Matches[2] }
    })
    if ($ticks.Count -ne 2 -or $ticks[1] -lt $ticks[0]) { throw 'Invalid acceptance timing trace.' }
    $delay = [Math]::Round(($ticks[1] - $ticks[0]) * 1000 / [Diagnostics.Stopwatch]::Frequency, 2)
    Write-Output "Space acceptance took $delay ms from request to dispatch."
    Write-Output "Passed $OpenWith keyboard navigation, alternatives, Escape, accept, editor focus, Undo and isolation of a second draft."
} finally {
    foreach ($process in $fixture,$assistant) {
        if ($process -and !$process.HasExited) {
            $process.Kill()
            $process.WaitForExit()
        }
    }
}
