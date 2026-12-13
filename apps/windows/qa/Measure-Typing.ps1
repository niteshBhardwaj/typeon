param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$AppPath,
    [string[]]$ExcludedApps,
    [switch]$WaitForFixtureFocus
)

$ErrorActionPreference = 'Stop'
$windowsRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$runtime = 'bin/Release/net10.0-windows10.0.19041.0/win-x64'
$app = if ($AppPath) { (Resolve-Path -LiteralPath $AppPath).Path } else {
    (Resolve-Path (Join-Path $windowsRoot "WritingAssistant/$runtime/WritingAssistant.exe")).Path
}
$editor = (Resolve-Path (Join-Path $windowsRoot "WritingAssistant.TestEditor/$runtime/WritingAssistant.TestEditor.exe")).Path
$run = New-Item -ItemType Directory -Path $OutputDirectory
$samples = [Collections.Generic.List[object]]::new()

function Percentile95($Values) {
    $ordered = @($Values | Sort-Object)
    # Windows PowerShell serializes an empty pipeline as {} instead of JSON null.
    if (!$ordered.Count) { return $null }
    [Math]::Round($ordered[[int][Math]::Ceiling(0.95 * $ordered.Count) - 1], 3)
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
    $paint = @(Get-Content -LiteralPath $trace | ForEach-Object {
        if ($_ -match '\tUnderlinePainted\t' -and $_ -match '\tqpc=(\d+)$') { [long]$Matches[1] }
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
        $paintTick = $paint | Where-Object { $_ -ge $row.key -and ($_ - $row.key) * $ms -lt 350 } | Select-Object -First 1
        $samples.Add([pscustomobject]@{
            Mode = $mode
            Probe = $glyphs.probe
            Run = $index
            Sample = $row.number
            GlyphMs = $(if ($null -ne $row.glyphVisible) { ($row.glyphVisible - $row.key) * $ms })
            UncertaintyMs = $(if ($null -ne $row.glyphVisible) { ($row.glyphVisible - $row.lastUnmatchedCapture) * $ms })
            HostDispatchMs = $(if ($row.keyReceived -ge $row.key) { ($row.keyReceived - $row.key) * $ms })
            HostEditMs = $(if ($row.editReturned -ge $row.key) { ($row.editReturned - $row.key) * $ms })
            CoalescedFrames = $row.coalescedFrames
            FirstMarkPaintMs = $(if ($null -ne $paintTick) { ($paintTick - $row.key) * $ms })
        })
    }
    [pscustomobject]@{Run = $index; Checking = $mode; Reads = $reads; Display = "$($glyphs.width)x$($glyphs.height)"; DPI = $glyphs.dpi}
}

$summary = foreach ($mode in 'off', 'on') {
    $rows = @($samples | Where-Object Mode -eq $mode)
    $glyphs = @($rows | Where-Object { $null -ne $_.GlyphMs })
    $marks = @($rows | Where-Object { $null -ne $_.FirstMarkPaintMs })
    [pscustomobject]@{
        Mode = $mode
        Probe = ($rows.Probe | Select-Object -Unique) -join ', '
        Samples = $rows.Count
        Glyphs = $glyphs.Count
        GlyphP95Ms = Percentile95 $glyphs.GlyphMs
        GlyphIntervalP95Ms = Percentile95 $glyphs.UncertaintyMs
        HostDispatchP95Ms = Percentile95 $rows.HostDispatchMs
        HostEditP95Ms = Percentile95 $rows.HostEditMs
        CoalescedFrames = ($rows | Measure-Object -Property CoalescedFrames -Sum).Sum
        PaintedMarks = $marks.Count
        MarkPaintP95Ms = Percentile95 $marks.FirstMarkPaintMs
        MarkWithin250Ms = @($marks | Where-Object FirstMarkPaintMs -le 250).Count
    }
}
$samples | Export-Csv -LiteralPath (Join-Path $run.FullName 'typing.csv') -NoTypeInformation
$summary | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $run.FullName 'summary.json')
$summary | Format-Table
