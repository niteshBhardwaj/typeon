# Synthetic timestamps. Never read a desktop field or the clipboard.
$ErrorActionPreference = 'Stop'
$path = [IO.Path]::GetTempFileName()
$measure = Join-Path $PSScriptRoot 'Measure-SelectionLatency.ps1'
function New-TraceEvent([long]$tick, [string]$eventName, [string]$field = 'synthetic-id') {
    "time`t1`tSelection$eventName`t2`t3`t$field`tqpc=$tick"
}
try {
    @(
        New-TraceEvent 1 KeyboardOpened
        New-TraceEvent 11 CardVisible
        New-TraceEvent 18 LocalFixesReady other
        New-TraceEvent 23 LocalFixesReady
        New-TraceEvent 400 ImproveSelected
        New-TraceEvent 410 ImproveRequested
        New-TraceEvent 413 ImproveFirstText
        New-TraceEvent 420 ImproveStreamTextUpdated
        New-TraceEvent 430 ImprovePreviewReady
        New-TraceEvent 800 LocalFixesReady
        New-TraceEvent 900 AcceptRequested
        New-TraceEvent 905 ImproveApplied other
        New-TraceEvent 910 ImproveUnavailable
        New-TraceEvent 950 AcceptRequested
        New-TraceEvent 970 ImproveUnconfirmed
        New-TraceEvent 980 CardHidden
        New-TraceEvent 1000 ArrowClicked
        New-TraceEvent 1002 CardVisible
        New-TraceEvent 1003 MoreOpened
        New-TraceEvent 1200 LocalFixesReady
        New-TraceEvent 1201 AcceptRequested
        New-TraceEvent 1202 CardHidden
        New-TraceEvent 1210 LocalFixesApplied
    ) | Set-Content -LiteralPath $path -Encoding ascii
    $legacy = @(& $measure -Trace $path -Frequency 1000)
    if ($legacy.Count -ne 1 -or $legacy[0].PSObject.Properties['Stage'] -or
        $legacy[0].FirstTextMs -ne 3 -or $legacy[0].MaxStreamGapMs -ne 10 -or $legacy[0].TotalMs -ne 20) {
        throw 'Preview-only output changed.'
    }
    $rows = @(& $measure -Trace $path -Frequency 1000 -IncludeEditor)
    if (($rows.Stage -join ',') -ne 'Opening,Automatic,Preview,Replacement,Replacement,Opening' -or
        ($rows.TotalMs -join ',') -ne '10,12,20,10,20,2' -or
        ($rows.Outcome -join ',') -ne 'Visible,Ready,PreviewReady,Unavailable,Unconfirmed,Visible' -or
        ($rows | ConvertTo-Json) -match 'synthetic-id') {
        throw 'Incorrect stage pairing or identity disclosure.'
    }
    foreach ($case in 'dropped','reversed','missing') {
        $bad = switch ($case) {
            dropped { "time`t1`tTraceDropped" }
            reversed { New-TraceEvent 2 LocalFixesApplied }
            missing { "time`t1`tSelectionLocalFixesApplied" }
        }
        @((New-TraceEvent 3 AcceptRequested), $bad) | Set-Content -LiteralPath $path -Encoding ascii
        $rejected = $false
        try { & $measure -Trace $path -IncludeEditor | Out-Null } catch { $rejected = $true }
        if (!$rejected) { throw "Invalid $case timing accepted." }
    }
    Write-Output 'PASS selection timing, stage isolation, retry pairing, privacy and invalid traces'
} finally {
    Remove-Item -LiteralPath $path
}
