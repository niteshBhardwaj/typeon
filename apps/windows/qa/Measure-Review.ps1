param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$AppPath,
    [string[]]$ExcludedApps,
    [switch]$WaitForFixtureFocus,
    [string]$PresentMon,
    [switch]$ElevatedPresentMon,
    [switch]$WithoutAppTrace
)

$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'Use-DesktopRuntime.ps1')
$windowsRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$runtime = 'bin/Release/net10.0-windows10.0.19041.0/win-x64'
$app = if ($AppPath) { (Resolve-Path -LiteralPath $AppPath).Path } else {
    (Resolve-Path (Join-Path $windowsRoot "WritingAssistant/$runtime/WritingAssistant.exe")).Path
}
$editor = (Resolve-Path (Join-Path $windowsRoot "WritingAssistant.TestEditor/$runtime/WritingAssistant.TestEditor.exe")).Path
$node = (Get-Command node -CommandType Application | Select-Object -First 1).Source
$loadScript = Join-Path $PSScriptRoot 'Exercise-CheckerLoad.mjs'
if ($PresentMon) { $PresentMon = (Resolve-Path -LiteralPath $PresentMon).Path }
$folder = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
$trace = Join-Path $folder 'focus.tsv'
$output = Join-Path $folder 'card-frames.json'
if (Get-Process WritingAssistant -ErrorAction SilentlyContinue) {
    throw 'Close other TypeOn instances before measuring review.'
}

$appArguments = @(
    '--qa-test-editor-only'
    '"--preferences-dir={0}/profiles"' -f $folder
    '"--exclusions-file={0}/exclusions.json"' -f $folder
)
if (!$WithoutAppTrace) { $appArguments += '"--focus-trace={0}"' -f $trace }
if ($ExcludedApps) { $appArguments += '"--exclude-app={0}"' -f ($ExcludedApps -join ',') }
$appProcess = Start-Process -FilePath $app -PassThru -ArgumentList $appArguments -WindowStyle Hidden
$load = $null
$present = $null
$review = $null
try {
    Start-Sleep -Seconds 2
    $loadOptions = @{
        FilePath = $node
        WindowStyle = 'Hidden'
        PassThru = $true
        ArgumentList = ('"{0}" 55' -f $loadScript)
        RedirectStandardOutput = Join-Path $folder 'load.json'
        RedirectStandardError = Join-Path $folder 'load-errors.txt'
    }
    if ($PresentMon) {
        $session = 'TypeOnQA-' + [guid]::NewGuid().ToString('N')
        $presentOptions = @{
            FilePath = $PresentMon
            WindowStyle = 'Hidden'
            PassThru = $true
            ArgumentList = ('--process_id {0} --timed 32 --terminate_after_timed --no_console_stats --qpc_time --session_name {1} --output_file "{2}"' -f
                $appProcess.Id,$session,(Join-Path $folder 'presents.csv'))
            RedirectStandardOutput = Join-Path $folder 'presentmon.txt'
            RedirectStandardError = Join-Path $folder 'present-errors.txt'
        }
        if ($ElevatedPresentMon) {
            $presentOptions.Remove('RedirectStandardOutput')
            $presentOptions.Remove('RedirectStandardError')
            $presentOptions.Verb = 'RunAs'
        }
        try { $present = Start-Process @presentOptions }
        catch { $_.Exception.Message | Set-Content (Join-Path $folder 'present-start-error.txt') }
    }
    $load = Start-Process @loadOptions
    # Windows PowerShell 5.1 can lose the exit code for a redirected
    # process unless the process handle is opened before it exits.
    $null = $load.Handle
    Start-Sleep -Seconds 1
    $editorArguments = '"--latency-fixture={0}" --card-owner={1}' -f $output,$appProcess.Id
    if ($WaitForFixtureFocus) { $editorArguments += ' --wait-for-foreground' }
    $review = Start-Process -FilePath $editor -PassThru -ArgumentList $editorArguments
    $null = $review.Handle
    $editorTimeout = if ($WaitForFixtureFocus) { 55000 } else { 45000 }
    if (!$review.WaitForExit($editorTimeout)) { throw 'The review probe did not finish before its deadline.' }
    if ($review.ExitCode -ne 0 -or !(Test-Path -LiteralPath $output)) {
        if (Test-Path -LiteralPath "$output.error") { Get-Content -LiteralPath "$output.error" }
        throw 'The review probe produced no results.'
    }
    if ($present -and !$present.WaitForExit(35000)) { Write-Warning 'PresentMon did not end its timed capture.' }
    if (!$load.WaitForExit(58000)) { throw 'The background checker workload timed out.' }
    $load.WaitForExit() # Drain redirected output before reading load.json.
    if ($load.ExitCode -ne 0) { throw "The background checker workload exited with code $($load.ExitCode)." }
    if (!$WithoutAppTrace) {
        $attempts = @(Select-String -LiteralPath $trace -SimpleMatch "`tReadAttempt`t")
        if (!$attempts.Count -or ($attempts | Where-Object { ($_.Line -split "`t")[3] -ne $review.Id })) {
            throw 'The trace did not confirm reads limited to the review fixture.'
        }
    }
}
finally {
    if ($review -and !$review.HasExited) { Stop-Process -Id $review.Id }
    if ($load -and !$load.HasExited) { Stop-Process -Id $load.Id }
    if ($present -and !$present.HasExited) { Stop-Process -Id $present.Id }
    if (!$appProcess.HasExited) { Stop-Process -Id $appProcess.Id }
}

$report = Get-Content -LiteralPath $output -Raw | ConvertFrom-Json
$rows = @($report.samples)
if (!$WithoutAppTrace) {
    & (Join-Path $PSScriptRoot 'Get-ReviewTiming.ps1') -OutputDirectory $folder |
        Export-Csv -NoTypeInformation -LiteralPath (Join-Path $folder 'review-timing.csv')
}
$seen = @($rows | Where-Object { $null -ne $_.cardVisible })
$values = @($seen | ForEach-Object { ($_.cardVisible - $_.click) * 1000 / $report.frequency } | Sort-Object)
$readable = @($rows | Where-Object { $null -ne $_.firstReadable } |
    ForEach-Object { ($_.firstReadable - $_.click) * 1000 / $report.frequency } | Sort-Object)
$rank95 = [int][Math]::Ceiling(0.95 * $rows.Count) - 1
$workload = Get-Content -LiteralPath (Join-Path $folder 'load.json') -Raw | ConvertFrom-Json
$loadCoveredReview = $null
$pacing = $null
if ($report.timestampQpc -and $workload.results[0].ended) {
    $firstClick = ([DateTimeOffset]$report.timestamp).AddSeconds(($rows[0].click - $report.timestampQpc) / $report.frequency)
    $lastClick = ([DateTimeOffset]$report.timestamp).AddSeconds(($rows[-1].click - $report.timestampQpc) / $report.frequency)
    $loadCoveredReview = @($workload.results | Where-Object {
        [DateTimeOffset]$_.started -gt $firstClick -or [DateTimeOffset]$_.ended -lt $lastClick
    }).Count -eq 0
    if ($report.pacing -and @($report.pacing.presented).Count -gt 1) {
        $sweep = $report.pacing
        $frames = @($sweep.presented)
        $gaps = @(for ($index = 1; $index -lt $frames.Count; $index++) {
            $frames[$index].presented - $frames[$index - 1].presented
        })
        $orderedGaps = @($gaps | Sort-Object)
        $submittedGaps = @($(for ($index = 1; $index -lt $sweep.submitted.Count; $index++) {
            $sweep.submitted[$index] - $sweep.submitted[$index - 1]
        }) | Sort-Object)
        $missed = ($gaps | ForEach-Object { [Math]::Max(0, [Math]::Round($_ / $sweep.refreshTicks) - 1) } | Measure-Object -Sum).Sum
        $sweepStart = ([DateTimeOffset]$report.timestamp).AddSeconds(($sweep.submitted[0] - $report.timestampQpc) / $report.frequency)
        $sweepEnd = ([DateTimeOffset]$report.timestamp).AddSeconds(($frames[-1].presented - $report.timestampQpc) / $report.frequency)
        $pacing = [pscustomobject]@{
            RefreshMs = [Math]::Round(1000 * $sweep.refreshTicks / $report.frequency, 3)
            SubmittedPositions = @($sweep.submitted).Count
            PresentedPositions = $frames.Count
            UnobservedPositions = @($sweep.submitted).Count - $frames.Count
            SubmitP95IntervalMs = [Math]::Round(1000 * $submittedGaps[[int][Math]::Ceiling(0.95 * $submittedGaps.Count) - 1] / $report.frequency, 3)
            P95IntervalMs = [Math]::Round(1000 * $orderedGaps[[int][Math]::Ceiling(0.95 * $gaps.Count) - 1] / $report.frequency, 3)
            MissedIntervals = $missed
            MissedPercent = [Math]::Round(100 * $missed / ($gaps.Count + $missed), 3)
            CoalescedFrames = ($frames | Measure-Object -Property Coalesced -Sum).Sum
            LoadCoveredSweep = @($workload.results | Where-Object {
                [DateTimeOffset]$_.started -gt $sweepStart -or [DateTimeOffset]$_.ended -lt $sweepEnd
            }).Count -eq 0
        }
    }
}
$report = [pscustomobject]@{
    Samples = $rows.Count
    Probe = $report.probe
    CoalescedFrames = ($rows | Measure-Object -Property CoalescedFrames -Sum).Sum
    VisibleFrames = $seen.Count
    P95Ms = $(if ($rank95 -ge 0 -and $seen.Count -gt $rank95) { [Math]::Round($values[$rank95], 3) } else { $null })
    Within100Ms = @($values | Where-Object { $_ -le 100 }).Count
    ReadableFrames = $readable.Count
    ReadableP95Ms = $(if ($rank95 -ge 0 -and $readable.Count -gt $rank95) { [Math]::Round($readable[$rank95], 3) } else { $null })
    ReadableWithin100Ms = @($readable | Where-Object { $_ -le 100 }).Count
    RestoredFocus = @($rows | Where-Object FocusRestored).Count
    AppTraceRestorations = $(if (!$WithoutAppTrace) { @(Select-String -LiteralPath $trace -Pattern '\tReviewFocusRestored\t').Count } else { $null })
    AppTrace = !$WithoutAppTrace
    ConcurrentChecks = ($workload.results | Measure-Object -Property paragraphs -Sum).Sum
    LoadWorkers = $workload.workers
    LoadCoveredReview = $loadCoveredReview
    Pacing = $pacing
}
$report | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $folder 'summary.json')
$report
