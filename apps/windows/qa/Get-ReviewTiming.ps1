param([Parameter(Mandatory)][string]$OutputDirectory)

# Use the same QPC clock as the editor and app. Report milestones relative to
# the click since focus can arrive either before or after the first frame.
$ErrorActionPreference = 'Stop'
$capture = Get-Content -LiteralPath (Join-Path $OutputDirectory 'card-frames.json') -Raw | ConvertFrom-Json
if ($capture.frequency -le 0) { throw 'Missing performance counter frequency.' }
$events = @(foreach ($line in Get-Content -LiteralPath (Join-Path $OutputDirectory 'focus.tsv')) {
    if ($line -match '\tTraceDropped\t') { throw 'The review trace is incomplete.' }
    if ($line -match '\t(FloatingPopupOpening|ReviewOpenedFromFloatingLauncher|ReviewShown|ReviewFocusDocumentOccurrences|ReviewClosed)\t.*\tqpc=(\d+)$') {
        [pscustomobject]@{ Name = $Matches[1]; Tick = [long]$Matches[2] }
    }
})
function Get-ClickOffset($tick) {
    if ($null -ne $tick) { [Math]::Round(($tick - $click) * 1000 / $capture.frequency, 3) }
}
for ($i = 0; $i -lt $capture.samples.Count; $i++) {
    $row = $capture.samples[$i]
    $click = $row.click
    $end = if ($i + 1 -lt $capture.samples.Count) { $capture.samples[$i + 1].click } else { [long]::MaxValue }
    $times = @{}
    foreach ($event in $events) {
        if ($event.Tick -lt $click -or $event.Tick -ge $end) { continue }
        # Exclude warm-up, subsequent trials and the final movement sweep.
        if ($event.Name -eq 'ReviewClosed') { break }
        if (!$times.ContainsKey($event.Name)) { $times[$event.Name] = $event.Tick }
    }
    [pscustomobject]@{
        Sample = $row.number
        OpeningMs = Get-ClickOffset $times.FloatingPopupOpening
        PreparedMs = Get-ClickOffset $times.ReviewOpenedFromFloatingLauncher
        ShownMs = Get-ClickOffset $times.ReviewShown
        ListFocusMs = Get-ClickOffset $times.ReviewFocusDocumentOccurrences
        ReadableMs = Get-ClickOffset $row.firstReadable
        CoalescedFrames = $row.coalescedFrames
    }
}
