param(
    [Parameter(Mandatory)][string]$Trace,
    [ValidateRange(1,[long]::MaxValue)][long]$Frequency = [Diagnostics.Stopwatch]::Frequency
)

# Local opt-in focus trace only. The selection window handles one request at
# a time. Never include field IDs, source text, or time spent deciding to accept.
$ErrorActionPreference = 'Stop'
$results = [Collections.Generic.List[object]]::new()
$pending = $null

function Get-SelectionMilliseconds([long]$ticks) {
    [Math]::Round(1000.0 * $ticks / $Frequency, 2)
}

function Complete-SelectionSample([string]$outcome, $end) {
    $first = $null
    $gap = $null
    $elapsed = $null
    if ($null -ne $pending.First) {
        $first = Get-SelectionMilliseconds ($pending.First - $pending.Start)
        if ($null -ne $end) { $pending.Gap = [Math]::Max($pending.Gap, ($end - $pending.Last)) }
        $gap = Get-SelectionMilliseconds $pending.Gap
    }
    if ($null -ne $end) { $elapsed = Get-SelectionMilliseconds ($end - $pending.Start) }
    $results.Add([pscustomobject]@{
        Action = $pending.Action
        Outcome = $outcome
        FirstTextMs = $first
        MaxStreamGapMs = $gap
        TotalMs = $elapsed
    })
}

foreach ($row in [IO.File]::ReadLines((Resolve-Path -LiteralPath $Trace).Path)) {
    $parts = $row.Split([char]9)
    if ($parts.Length -lt 3) { continue }
    if ($parts[2] -eq 'TraceDropped') { throw 'Incomplete trace.' }
    if ($parts[2] -notmatch '^Selection(Improve|Rephrase|Translate|Proofread|Shorten|Tone|Custom)(Requested|FirstText|StreamTextUpdated|PreviewReady|PreviewRejected|NoChange|PreviewFailed\w*)$') { continue }
    $action,$eventName = $Matches[1],$Matches[2]
    if ($parts.Length -lt 7 -or $parts[-1] -notmatch '^qpc=(\d+)$') { throw 'Missing selection timestamp.' }
    $tick = [long]$Matches[1]
    $key = $parts[1,3,4,5] -join '/'
    if ($eventName -eq 'Requested') {
        if ($pending) { Complete-SelectionSample 'Incomplete' $null }
        $pending = @{ Action=$action; Key=$key; Start=$tick; Last=$tick; First=$null; Gap=[long]0 }
        continue
    }
    if (!$pending -or $key -cne $pending.Key -or $action -ne $pending.Action) { continue }
    if ($tick -lt $pending.Last) { throw 'Out-of-order selection timestamp.' }
    if ($eventName -eq 'FirstText' -or $eventName -eq 'StreamTextUpdated') {
        if ($null -eq $pending.First) { $pending.First = $tick }
        else { $pending.Gap = [Math]::Max($pending.Gap, ($tick - $pending.Last)) }
        $pending.Last = $tick
    } else {
        if ($eventName.StartsWith('PreviewFailed')) { $eventName = 'PreviewFailed' }
        Complete-SelectionSample $eventName $tick
        $pending = $null
    }
}
if ($pending) { Complete-SelectionSample 'Incomplete' $null }
$results
