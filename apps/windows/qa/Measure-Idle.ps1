param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [ValidateRange(5,3600)][int]$Seconds = 300,
    [switch]$Paused,
    [switch]$ExcludeEditor
)

$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'Use-DesktopRuntime.ps1')
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$runtime = 'bin/Release/net10.0-windows10.0.19041.0/win-x64'
$app = (Resolve-Path (Join-Path $root "WritingAssistant/$runtime/WritingAssistant.exe")).Path
$editor = (Resolve-Path (Join-Path $root "WritingAssistant.TestEditor/$runtime/WritingAssistant.TestEditor.exe")).Path
if (Get-Process WritingAssistant,WritingAssistant.TestEditor -ErrorAction SilentlyContinue) {
    throw 'Close TypeOn and its test editor before measuring idle CPU.'
}
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class TypeOnIdleFocus {
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [StructLayout(LayoutKind.Sequential)] private struct LastInput { public uint Size, Time; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput info);
    private static uint initial;
    public static bool Uninterrupted(bool start) {
        var info = new LastInput { Size = 8 };
        if (!GetLastInputInfo(ref info)) return false;
        if (start) initial = info.Time;
        return info.Time == initial;
    }
}
'@
$folder = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
$trace = Join-Path $folder 'focus.tsv'
$options = @(
    '--qa-test-editor-only'
    '"--preferences-dir={0}/profiles"' -f $folder
    '"--exclusions-file={0}/exclusions.json"' -f $folder
    '"--focus-trace={0}"' -f $trace
)
if ($ExcludeEditor) {
    if ($Paused) { throw 'Test exclusions with automatic checking enabled.' }
    ConvertTo-Json -InputObject @([IO.Path]::GetFileName($editor)) |
        Set-Content -LiteralPath (Join-Path $folder 'exclusions.json') -Encoding ascii
}
if ($Paused) { $options += '--checking-off' }
$assistant = Start-Process -FilePath $app -WindowStyle Hidden -ArgumentList $options -PassThru
$fixture = $null
try {
    Start-Sleep -Seconds 2
    if ($assistant.HasExited) { throw 'TypeOn exited during startup.' }
    $fixture = Start-Process -FilePath $editor -ArgumentList '--review-fixture' -PassThru
    Start-Sleep -Seconds 5
    $window = $fixture.MainWindowHandle
    if (!$window.ToInt64() -or [TypeOnIdleFocus]::GetForegroundWindow() -ne $window) {
        throw 'The test editor must be in front.'
    }
    $expected = if ($Paused) { 'Disabled' } elseif ($ExcludeEditor) { "Excluded\t$($fixture.Id)" } else { 'UnderlinePainted' }
    if (!(Select-String -LiteralPath $trace -Pattern "\t$expected\t" -Quiet)) {
        throw "The trace did not confirm $expected before idle measurement."
    }
    $assistant.Refresh()
    $startMemory = $assistant.WorkingSet64
    $startCpu = $assistant.TotalProcessorTime
    $uninterrupted = [TypeOnIdleFocus]::Uninterrupted($true)
    $startTick = [Diagnostics.Stopwatch]::GetTimestamp()
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while ($timer.Elapsed.TotalSeconds -lt $Seconds) {
        Start-Sleep -Milliseconds 1000
        if ($assistant.HasExited -or $fixture.HasExited -or [TypeOnIdleFocus]::GetForegroundWindow() -ne $window) {
            throw 'The session ended or changed foreground windows during measurement.'
        }
    }
    $assistant.Refresh()
    $uninterrupted = $uninterrupted -and [TypeOnIdleFocus]::Uninterrupted($false)
    $cpuSeconds = ($assistant.TotalProcessorTime - $startCpu).TotalSeconds
    $elapsed = $timer.Elapsed.TotalSeconds
    $endMemory = $assistant.WorkingSet64
    $peakMemory = $assistant.PeakWorkingSet64
    $lines = Get-Content -LiteralPath $trace
    if ($lines -match '\tTraceDropped\t') { throw 'Trace events were lost.' }
    $reads = @($lines -match '\tReadAttempt\t')
    if ($reads | Where-Object { ($_ -split '\t')[3] -ne $fixture.Id }) {
        throw 'A read targeted a process outside the test editor.'
    }
    if ([bool]$reads.Count -ne (!$Paused -and !$ExcludeEditor)) {
        throw 'The read count did not match the requested checking mode.'
    }
    $measuredReads = @($reads | Where-Object { $_ -match '\tqpc=(\d+)$' -and [long]$Matches[1] -ge $startTick })
    $report = [pscustomobject]@{
        Paused = $Paused.IsPresent
        Excluded = $ExcludeEditor.IsPresent
        Seconds = [Math]::Round($elapsed, 3)
        CpuSeconds = [Math]::Round($cpuSeconds, 3)
        PercentOfOneCore = [Math]::Round(100 * $cpuSeconds / $elapsed, 3)
        StartWorkingSetMiB = [Math]::Round($startMemory / 1MB, 2)
        EndWorkingSetMiB = [Math]::Round($endMemory / 1MB, 2)
        PeakWorkingSetMiBIncludingStartup = [Math]::Round($peakMemory / 1MB, 2)
        TotalReads = $reads.Count
        Uninterrupted = $uninterrupted
        ReadsDuringMeasurement = $measuredReads.Count
        IdleReads = if ($uninterrupted) { $measuredReads.Count } else { $null }
    }
    $report | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $folder 'summary.json')
    $report
} finally {
    foreach ($process in $fixture,$assistant) {
        if ($process -and !$process.HasExited) {
            $process.Kill()
            $process.WaitForExit()
        }
    }
}
