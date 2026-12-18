param(
    [Parameter(Mandatory)][string]$Trace,
    [Parameter(Mandatory)][ValidateSet('Launcher','Shortcut')][string]$OpenWith,
    [long]$Frequency = [Diagnostics.Stopwatch]::Frequency,
    [ValidateSet('Any','NVDA','JAWS')][string]$ExpectedReader = 'Any'
)

# Check the final focus transition, not the earlier Escape/reopen sequence.
$ErrorActionPreference = 'Stop'
$applied = $restored = $listFocus = $spoken = $dismissed = $null
$reader = 'Unspecified reader'
foreach ($row in Get-Content -LiteralPath $Trace) {
    $fields = $row -split "`t"
    $eventName = $fields[2]
    if ($eventName -match '^ReviewSpokenConfirmation\.(NVDA|JAWS)$') {
        $reader = $Matches[1].ToUpperInvariant()
        $eventName = 'ReviewSpokenConfirmation'
    }
    if ($eventName -notin 'ReviewApplied','ReviewFocusRestored','ReviewFocusDocumentOccurrences',
        'ReviewSpokenConfirmation','ReviewEscape') { continue }
    if ($fields[-1] -notmatch '^qpc=(\d+)$') { throw 'Missing review timestamp.' }
    $tick = [long]$Matches[1]
    switch ($eventName) {
        ReviewApplied {
            if ($null -ne $applied) { throw 'Expected a single edit.' }
            $applied = $tick
        }
        ReviewFocusRestored {
            if ($null -ne $applied -and $null -eq $restored) { $restored = $tick }
        }
        ReviewFocusDocumentOccurrences {
            if ($null -ne $applied -and $null -eq $dismissed) { $listFocus = $tick }
        }
        ReviewSpokenConfirmation {
            if ($null -ne $spoken) { throw 'Duplicate screen reader confirmation.' }
            $spoken = $tick
        }
        ReviewEscape {
            if ($null -ne $applied -and $null -eq $dismissed) { $dismissed = $tick }
        }
    }
}
if ($ExpectedReader -ne 'Any' -and $null -ne $spoken -and $reader -ne $ExpectedReader) {
    throw "Expected $ExpectedReader confirmation. Trace reported $reader."
}
if ($null -eq $applied -or $null -eq $restored -or $null -eq $spoken -or
    $restored -lt $applied -or $spoken -le $restored) {
    throw 'Expected one screen reader confirmation after the edit and focus restoration.'
}
$focus = $restored
if ($OpenWith -eq 'Launcher') {
    if ($null -eq $listFocus -or $listFocus -lt $restored -or $spoken -le $listFocus -or
        $null -eq $dismissed -or $spoken -ge $dismissed) {
        throw 'Expected confirmation after the launcher regained focus and before dismissal.'
    }
    $focus = $listFocus
}
if ($Frequency -le 0) { throw 'Expected a positive performance counter frequency.' }
$delay = [Math]::Round(($spoken - $focus) * 1000 / $Frequency, 2)
Write-Output "$reader accepted one $OpenWith confirmation $delay ms after final focus."
