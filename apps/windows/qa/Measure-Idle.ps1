param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [ValidateRange(5,3600)][int]$Seconds = 300,
    [switch]$Paused,
    [switch]$ExcludeEditor,
    [switch]$ManagedMemory,
    [switch]$CollectAtEnd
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
$launch = @{}
if ($CollectAtEnd) { $ManagedMemory = $true }
if ($ManagedMemory) {
    # A separate retention run deliberately triggers collections in the disposable
    # app. Never use its CPU or timing results as the normal idle measurement.
    if ([Environment]::Version.Major -ne 10 -or $Seconds -lt 40) {
        throw 'Use PowerShell on .NET 10 and at least 40 seconds for the managed memory probe.'
    }
    $probe = Join-Path $folder 'IdleSample.dll'
    Add-Type -OutputAssembly $probe -TypeDefinition @'
using System;
using System.IO;
using System.Threading;

internal static class StartupHook
{
    private static Timer timer;
    public static void Initialize()
    {
        if (Array.IndexOf(Environment.GetCommandLineArgs(), "--qa-test-editor-only") < 0) return;
        var path = Path.Combine(Path.GetDirectoryName(typeof(StartupHook).Assembly.Location), "managed.csv");
        File.WriteAllText(path, "TickMs,AllocatedBytes,LiveBytes,HeapBytes,FragmentedBytes,FullCollections,PrivateBefore,PrivateAfter,CommittedHeapBytes,Threads\n");
        int interval = int.Parse(Environment.GetEnvironmentVariable("TYPEON_QA_GC_INTERVAL_MS"));
        timer = new Timer(_ =>
        {
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            long before = process.PrivateMemorySize64;
            long live = GC.GetTotalMemory(true);
            process.Refresh();
            long after = process.PrivateMemorySize64;
            var info = GC.GetGCMemoryInfo();
            File.AppendAllText(path, $"{Environment.TickCount64},{GC.GetTotalAllocatedBytes(true)},{live},{info.HeapSizeBytes},{info.FragmentedBytes},{GC.CollectionCount(2)},{before},{after},{info.TotalCommittedBytes},{process.Threads.Count}\n");
        }, null, 10000, interval);
    }
}
'@
    # Start ten seconds after launch. Leave room for the last collection
    # before the fixture ends even if the measured loop starts early.
    $interval = if ($CollectAtEnd) { ($Seconds - 15) * 1000 } else { 30000 }
    $launch.Environment = @{ DOTNET_STARTUP_HOOKS = $probe; TYPEON_QA_GC_INTERVAL_MS = [string]$interval }
}
$assistant = Start-Process -FilePath $app -WindowStyle Hidden -ArgumentList $options -PassThru @launch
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
    function Get-IdleSample([double]$elapsed) {
        $assistant.Refresh()
        [pscustomobject]@{
            Seconds = [Math]::Round($elapsed, 3)
            CpuSeconds = [Math]::Round(($assistant.TotalProcessorTime - $startCpu).TotalSeconds, 3)
            WorkingSetMiB = [Math]::Round($assistant.WorkingSet64 / 1MB, 2)
            PrivateMiB = [Math]::Round($assistant.PrivateMemorySize64 / 1MB, 2)
            Handles = $assistant.HandleCount
        }
    }
    $assistant.Refresh()
    $startMemory = $assistant.WorkingSet64
    $startCpu = $assistant.TotalProcessorTime
    $uninterrupted = [TypeOnIdleFocus]::Uninterrupted($true)
    $startTick = [Diagnostics.Stopwatch]::GetTimestamp()
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $samples = [Collections.Generic.List[object]]::new()
    $samples.Add((Get-IdleSample 0))
    $nextSample = 15
    while ($timer.Elapsed.TotalSeconds -lt $Seconds) {
        Start-Sleep -Milliseconds 1000
        if ($assistant.HasExited -or $fixture.HasExited -or [TypeOnIdleFocus]::GetForegroundWindow() -ne $window) {
            throw 'The session ended or changed foreground windows during measurement.'
        }
        if ($timer.Elapsed.TotalSeconds -ge $nextSample -and $timer.Elapsed.TotalSeconds -lt $Seconds) {
            $samples.Add((Get-IdleSample $timer.Elapsed.TotalSeconds))
            $nextSample += 15
        }
    }
    $samples.Add((Get-IdleSample $timer.Elapsed.TotalSeconds))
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
    if ($ManagedMemory) {
        $measurements = @(Import-Csv -LiteralPath (Join-Path $folder 'managed.csv'))
        if ($measurements.Count -lt 2) { throw 'Missing managed memory samples.' }
        $report | Add-Member -NotePropertyName ForcedCollections -NotePropertyValue $true
        $report | Add-Member -NotePropertyName CollectionIntervalMs -NotePropertyValue $interval
        $measurements | Format-Table
    }
    $samples | Export-Csv -NoTypeInformation -LiteralPath (Join-Path $folder 'resources.csv')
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
