param(
    [Parameter(Mandatory)][string]$Trace,
    [ValidateRange(1,[long]::MaxValue)][long]$Frequency = [Diagnostics.Stopwatch]::Frequency,
    [switch]$IncludeEditor
)

# Local opt-in focus trace only. The selection window handles one request at
# a time. Never include field IDs, source text, or time spent deciding to accept.
$ErrorActionPreference = 'Stop'
$results = [Collections.Generic.List[object]]::new()
$pending = $null
$opening = $local = $accept = $null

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
    $sample = [pscustomobject]@{
        Action = $pending.Action
        Outcome = $outcome
        FirstTextMs = $first
        MaxStreamGapMs = $gap
        TotalMs = $elapsed
    }
    if ($IncludeEditor) { $sample | Add-Member NoteProperty Stage Preview }
    $results.Add($sample)
}

function Add-EditorSample($start, [string]$stage, [string]$action, [string]$outcome, [long]$end) {
    if ($end -lt $start.Tick) { throw 'Out-of-order selection timestamp.' }
    $results.Add([pscustomobject]@{
        Action = $action
        Outcome = $outcome
        FirstTextMs = $null
        MaxStreamGapMs = $null
        TotalMs = Get-SelectionMilliseconds ($end - $start.Tick)
        Stage = $stage
    })
}

$reader = [IO.File]::OpenText((Resolve-Path -LiteralPath $Trace).Path)
try {
    while ($null -ne ($row = $reader.ReadLine())) {
        $parts = $row.Split([char]9)
        if ($parts.Length -lt 3) { continue }
        if ($parts[2] -eq 'TraceDropped') { throw 'Incomplete trace.' }
        if ($IncludeEditor -and $parts[2] -match '^Selection(ArrowClicked|ArrowHovered|KeyboardOpened|CardVisible|CardHidden|LocalFixesReady|MoreOpened|AcceptRequested|\w+Selected|\w+(Applied|Unconfirmed|Unavailable|Stale|AlreadyUsed))$') {
            $eventName = $Matches[1]
            if ($parts.Length -lt 7 -or $parts[-1] -notmatch '^qpc=(\d+)$') { throw 'Missing selection timestamp.' }
            $tick = [long]$Matches[1]
            $key = $parts[1,3,4,5] -join '/'
            switch -Regex ($eventName) {
                '^(ArrowClicked|ArrowHovered|KeyboardOpened)$' {
                    $opening = @{ Tick=$tick; Key=$key; Action=$eventName }
                    $local = $accept = $null
                }
                '^CardVisible$' {
                    if ($opening -and $opening.Key -ceq $key) {
                        Add-EditorSample $opening Opening $opening.Action Visible $tick
                    }
                    $opening = $null
                    $local = @{ Tick=$tick; Key=$key }
                }
                '^LocalFixesReady$' {
                    if ($local -and $local.Key -ceq $key) {
                        Add-EditorSample $local Automatic LocalFixes Ready $tick
                        $local = $null
                    }
                }
                '(Selected|MoreOpened)$' {
                    # Returning to cached fixes later includes user decision time.
                    if ($local -and $local.Key -ceq $key) { $local = $null }
                }
                '^AcceptRequested$' {
                    $local = $null
                    $accept = @{ Tick=$tick; Key=$key }
                }
                '^(LocalFixes|Improve|Rephrase|Translate|Proofread|Shorten|Tone|Custom)(Applied|Unconfirmed|Unavailable|Stale|AlreadyUsed)$' {
                    if ($accept -and $accept.Key -ceq $key) {
                        Add-EditorSample $accept Replacement $Matches[1] $Matches[2] $tick
                        $accept = $null
                    }
                }
                '^CardHidden$' {
                    if ($opening -and $opening.Key -ceq $key) { $opening = $null }
                    if ($local -and $local.Key -ceq $key) { $local = $null }
                    if ($accept -and $accept.Key -ceq $key) { $accept = $null }
                }
            }
            continue
        }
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
} finally {
    $reader.Dispose()
}
if ($pending) { Complete-SelectionSample 'Incomplete' $null }
$results
