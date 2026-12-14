param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$AppPath,
    [string[]]$ExcludedApps,
    [switch]$WaitForFixtureFocus,
    [switch]$SweepInputPhase,
    [switch]$TypingBursts
)

$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'Use-DesktopRuntime.ps1')
$windowsRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$runtime = 'bin/Release/net10.0-windows10.0.19041.0/win-x64'
$app = if ($AppPath) { (Resolve-Path -LiteralPath $AppPath).Path } else {
    (Resolve-Path (Join-Path $windowsRoot "WritingAssistant/$runtime/WritingAssistant.exe")).Path
}
$editor = (Resolve-Path (Join-Path $windowsRoot "WritingAssistant.TestEditor/$runtime/WritingAssistant.TestEditor.exe")).Path
$run = New-Item -ItemType Directory -Path $OutputDirectory
$samples = [Collections.Generic.List[object]]::new()
$burstLength = if ($TypingBursts) { 6 } else { 1 }

function Percentile95($Values, [int]$Count = 0) {
    $ordered = @($Values | Where-Object { $null -ne $_ } | Sort-Object)
    # Missing frames cannot be counted as fast samples.
    $rank = [int][Math]::Ceiling(0.95 * [Math]::Max($Count, $ordered.Count))
    # Windows PowerShell serializes an empty pipeline as {} instead of JSON null.
    if (!$rank -or $rank -gt $ordered.Count) { return $null }
    [Math]::Round($ordered[$rank - 1], 3)
}

if (Get-Process WritingAssistant -ErrorAction SilentlyContinue) {
    throw 'Close other TypeOn instances before measuring checking on and off.'
}

$index = 0
foreach ($mode in 'off', 'on', 'on', 'off') {
    $index++
    $folder = (New-Item -Path (Join-Path $run.FullName "$index-$mode") -ItemType Directory).FullName
    $trace = Join-Path $folder 'focus.tsv'
    $arguments = @(
        '--qa-test-editor-only'
        '"--preferences-dir={0}/profiles"' -f $folder
        '"--exclusions-file={0}/exclusions.json"' -f $folder
        '"--focus-trace={0}"' -f $trace
    )
    if ($mode -eq 'off') { $arguments += '--checking-off' }
    if ($ExcludedApps) { $arguments += '"--exclude-app={0}"' -f ($ExcludedApps -join ',') }
    $appProcess = Start-Process -FilePath $app -ArgumentList $arguments -PassThru -WindowStyle Hidden
    $editorProcess = $null
    try {
        Start-Sleep -Seconds 2
        $output = Join-Path $folder 'glyphs.json'
        $editorArguments = '"--latency-fixture={0}"' -f $output
        if ($WaitForFixtureFocus) { $editorArguments += ' --wait-for-foreground' }
        if ($SweepInputPhase) { $editorArguments += ' --sweep-input-phase' }
        if ($TypingBursts) { $editorArguments += ' --typing-bursts' }
        $editorProcess = Start-Process -FilePath $editor -ArgumentList $editorArguments -PassThru
        $null = $editorProcess.Handle
        $editorTimeout = if ($WaitForFixtureFocus) { 45000 } else { 30000 }
        if (!$editorProcess.WaitForExit($editorTimeout)) { throw 'The typing probe did not finish before its deadline.' }
        if ($editorProcess.ExitCode -ne 0 -or !(Test-Path -LiteralPath $output)) {
            if (Test-Path -LiteralPath "$output.error") { Get-Content -LiteralPath "$output.error" }
            throw "The typing probe did not produce a report in run $index."
        }
    }
    finally {
        if ($editorProcess -and !$editorProcess.HasExited) { Stop-Process -Id $editorProcess.Id }
        if (!$appProcess.HasExited) {
            Stop-Process -InputObject $appProcess
            if (!$appProcess.WaitForExit(5000)) { throw 'The typing fixture left its TypeOn instance running.' }
        }
    }

    $glyphs = Get-Content -LiteralPath $output -Raw | ConvertFrom-Json
    if ($glyphs.frequency -le 0 -or @($glyphs.samples).Count -ne 36) {
        throw "The editor did not report a complete 36-key run in run $index."
    }
    if (($TypingBursts -or $glyphs.burstLength) -and $glyphs.burstLength -ne $burstLength) {
        throw "Unexpected burst length in run $index. Rebuild the test editor."
    }
    $previous = 0
    $number = 0
    foreach ($row in $glyphs.samples) {
        $number++
        if ($row.number -ne $number -or $row.key -le $previous -or $row.keyReceived -lt $row.key -or
            $row.editReturned -lt $row.keyReceived -or ($null -ne $row.glyphVisible -and $row.glyphVisible -lt $row.key)) {
            throw "Invalid input or display timestamp in run $index, sample $number."
        }
        if ($SweepInputPhase -and (!$row.phase -or $row.phase.refreshTicks -le 0 -or $row.phase.target -le 0 -or
            $row.phase.vBlank -le 0 -or $row.phase.slot -ne (($number - 1) * 5 % 12))) {
            throw "Missing or invalid refresh phase in run $index, sample $number."
        }
        $previous = $row.editReturned
    }
    $readTimes = @{}
    $paint = @(foreach ($line in Get-Content -LiteralPath $trace) {
        if ($line -match '\tTraceDropped\t') { throw 'Timing events were lost.' }
        if ($line -notmatch '\tqpc=(\d+)$') { continue }
        $tick = [long]$Matches[1]
        $fields = $line -split '\t'
        $revision = $fields[1]
        if ($fields[2] -eq 'ReadAttempt') { $readTimes[$revision] = $tick }
        if ($fields[2] -eq 'UnderlinePainted' -and $readTimes.ContainsKey($revision)) {
            [pscustomobject]@{ Read = $readTimes[$revision]; Painted = $tick }
        }
    })
    $attempts = @(Select-String -LiteralPath $trace -SimpleMatch "`tReadAttempt`t")
    if ($attempts | Where-Object { ($_.Line -split "`t")[3] -ne $editorProcess.Id }) {
        throw 'A read attempt targeted a process outside the typing fixture.'
    }
    $reads = $attempts.Count
    if (($mode -eq 'off' -and $reads) -or ($mode -eq 'on' -and !$reads)) {
        throw "Trace does not confirm the intended checking state in run $index."
    }
    $ms = 1000 / $glyphs.frequency
    foreach ($row in $glyphs.samples) {
        # Only a pause is expected to produce a mark. Never score the last
        # key's paint against earlier keystrokes in the same burst.
        $pause = $row.number % $burstLength -eq 0
        $mark = if ($pause) {
            $paint | Where-Object { $_.Read -ge $row.keyReceived -and $_.Painted -ge $_.Read -and
                ($_.Painted - $row.key) * $ms -lt 350 } | Select-Object -First 1
        }
        $samples.Add([pscustomobject]@{
            Mode = $mode
            Probe = $glyphs.probe
            Run = $index
            Sample = $row.number
            Pause = $pause
            NextKeyMs = $(if (!$pause) { ($glyphs.samples[$row.number].key - $row.key) * $ms })
            PhaseSlot = $row.phase.slot
            PhaseErrorMs = $(if ($row.phase) { [Math]::Abs($row.key - $row.phase.target) * $ms } else { $null })
            ActualPhase = $(if ($row.phase) {
                $period = $row.phase.refreshTicks
                ((($row.key - $row.phase.vBlank) % $period + $period) % $period) / $period
            } else { $null })
            GlyphMs = $(if ($null -ne $row.glyphVisible) { ($row.glyphVisible - $row.key) * $ms })
            UncertaintyMs = $(if ($null -ne $row.glyphVisible) { ($row.glyphVisible - $row.lastUnmatchedCapture) * $ms })
            HostDispatchMs = $(if ($row.keyReceived -ge $row.key) { ($row.keyReceived - $row.key) * $ms })
            HostEditMs = $(if ($row.editReturned -ge $row.key) { ($row.editReturned - $row.key) * $ms })
            CoalescedFrames = $row.coalescedFrames
            FirstMarkPaintMs = $(if ($mark) { ($mark.Painted - $row.key) * $ms } else { $null })
        })
    }
    [pscustomobject]@{Run = $index; Checking = $mode; Reads = $reads; Display = "$($glyphs.width)x$($glyphs.height)"; DPI = $glyphs.dpi}
}

$summary = foreach ($mode in 'off', 'on') {
    $rows = @($samples | Where-Object Mode -eq $mode)
    $glyphs = @($rows | Where-Object { $null -ne $_.GlyphMs })
    $marks = @($rows | Where-Object { $null -ne $_.FirstMarkPaintMs })
    $pauses = @($rows | Where-Object Pause -eq $true).Count
    [pscustomobject]@{
        Mode = $mode
        Probe = ($rows.Probe | Select-Object -Unique) -join ', '
        Samples = $rows.Count
        Glyphs = $glyphs.Count
        BurstLength = $burstLength
        NextKeyP95Ms = Percentile95 $rows.NextKeyMs ($rows.Count - $pauses)
        PhaseSweep = $SweepInputPhase.IsPresent
        PhaseErrorP95Ms = Percentile95 $rows.PhaseErrorMs $rows.Count
        GlyphP95Ms = Percentile95 $glyphs.GlyphMs $rows.Count
        GlyphIntervalP95Ms = Percentile95 $glyphs.UncertaintyMs $rows.Count
        HostDispatchP95Ms = Percentile95 $rows.HostDispatchMs
        HostEditP95Ms = Percentile95 $rows.HostEditMs
        CoalescedFrames = ($rows | Measure-Object -Property CoalescedFrames -Sum).Sum
        Pauses = $pauses
        PaintedMarks = $marks.Count
        MarkPaintP95Ms = Percentile95 $marks.FirstMarkPaintMs $pauses
        MarkWithin250Ms = @($marks | Where-Object FirstMarkPaintMs -le 250).Count
    }
}
$samples | Export-Csv -LiteralPath (Join-Path $run.FullName 'typing.csv') -NoTypeInformation
$summary | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $run.FullName 'summary.json')
$summary | Format-Table
