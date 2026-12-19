param([Parameter(Mandatory)][string]$Trace)

# Read only TypeOn's opt-in local diagnostic trace. Match the same field and
# revision. A rendered frame is a WinUI event, not a physical display timestamp.
$ErrorActionPreference = 'Stop'
$pairs = [ordered]@{
    CaptureToDot = @('Captured','WritingDotShown')
    NotificationToHide = @('WritingDotInvalidated','WritingDotHidden')
    PrepareWriter = @('DraftPreparing','DraftPrepared')
    ClickToFrame = @('WritingDotClicked','DraftFrameRendered')
    OpenToFrame = @('DraftOpening','DraftFrameRendered')
}
$pending = @{}
$samples = @{}
foreach ($metric in $pairs.Keys) {
    $samples[$metric] = [Collections.Generic.List[double]]::new()
}
foreach ($row in [IO.File]::ReadLines((Resolve-Path -LiteralPath $Trace).Path)) {
    $parts = $row.Split([char]9)
    if ($parts[2] -eq 'TraceDropped') { throw 'Incomplete trace.' }
    if ($parts.Length -lt 7 -or $parts[-1] -notmatch '^qpc=(\d+)$') { continue }
    $tick = [long]$Matches[1]
    foreach ($metric in $pairs.Keys) {
        $start,$end = $pairs[$metric]
        if ($parts[2] -notin $start,$end) { continue }
        $key = "$metric/" + ($parts[1,3,4,5] -join '/')
        if ($parts[2] -eq $start) {
            $pending[$key] = $tick
        } elseif ($pending.ContainsKey($key)) {
            $elapsed = $tick - $pending[$key]
            $pending.Remove($key)
            if ($elapsed -lt 0) { throw "Negative duration for $metric." }
            $samples[$metric].Add($elapsed * 1000.0 / [Diagnostics.Stopwatch]::Frequency)
        }
    }
}
foreach ($metric in $pairs.Keys) {
    $values = $samples[$metric]
    if (!$values.Count) { continue }
    $warm = @($values | Select-Object -Skip 1 | Sort-Object)
    $p95 = $maximum = $null
    if ($warm.Count) {
        $rank = [int][Math]::Ceiling(0.95 * $warm.Count)
        $p95 = [Math]::Round($warm[$rank - 1], 2)
        $maximum = [Math]::Round($warm[-1], 2)
    }
    [pscustomobject]@{
        Metric = $metric
        Count = $values.Count
        FirstMs = [Math]::Round($values[0], 2)
        WarmP95Ms = $p95
        WarmMaxMs = $maximum
    }
}
