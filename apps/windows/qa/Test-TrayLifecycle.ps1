param([Parameter(Mandatory)][string]$AppPath, [switch]$CheckOutage, [switch]$CheckIcons,
    [ValidateRange(1,500)][int]$Cycles = 1, [string]$ResourceLog,
    [ValidateRange(0,3600)][int]$IdleSeconds = 0)

# Address only the disposable profile. Never broadcast or send global input.
$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'Use-DesktopRuntime.ps1')
Add-Type -ReferencedAssemblies Accessibility,System.Drawing -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
using Accessibility;
public static class TypeOnTrayProbe {
    [StructLayout(LayoutKind.Sequential)]
    struct Identifier { public uint size; public IntPtr window; public uint id; public Guid guid; }
    [DllImport("shell32.dll")] static extern int Shell_NotifyIconGetRect(ref Identifier icon, out System.Drawing.Rectangle rect);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd, uint msg, IntPtr wp, IntPtr lp);
    public static void CheckIcons(IntPtr owner) {
        var icon = new Identifier { size = (uint)Marshal.SizeOf(typeof(Identifier)), window = owner, id = 1 };
        System.Drawing.Rectangle rect;
        int hr = Shell_NotifyIconGetRect(ref icon, out rect);
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
        Console.WriteLine("Explorer located the tray icon at {0},{1} (status {2}).", rect.X, rect.Y, hr);
        for (int kind = 0; kind < 2; kind++) {
            var handle = SendMessage(owner, 0x7f, (IntPtr)kind, IntPtr.Zero);
            if (handle == IntPtr.Zero) throw new InvalidOperationException("Missing window icon.");
            using (var image = System.Drawing.Icon.FromHandle(handle).ToBitmap()) {
                int teal = 0;
                for (int y = 0; y < image.Height; y++)
                    for (int x = 0; x < image.Width; x++) {
                        var p = image.GetPixel(x,y);
                        if (p.A > 180 && p.G > p.R + 60 && p.B > p.R + 40) teal++;
                    }
                if (teal < image.Width * image.Height / 4) throw new InvalidOperationException("Missing TypeOn teal icon.");
            }
        }
    }
    delegate bool EnumProc(IntPtr hwnd, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc proc, IntPtr data);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int length);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder text, int length);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wp, IntPtr lp);
    [DllImport("oleacc.dll")] static extern int AccessibleObjectFromWindow(IntPtr hwnd, uint id, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IAccessible obj);

    public static IntPtr Find(int pid, string name, bool visible) {
        IntPtr result = IntPtr.Zero;
        EnumWindows(delegate(IntPtr hwnd, IntPtr data) {
            int owner;
            GetWindowThreadProcessId(hwnd, out owner);
            if (owner != pid || (visible && !IsWindowVisible(hwnd))) return true;
            var text = new StringBuilder(128);
            if (name == "#32768") GetClassName(hwnd, text, text.Capacity);
            else GetWindowText(hwnd, text, text.Capacity);
            if (text.ToString() != name) return true;
            result = hwnd;
            return false;
        }, IntPtr.Zero);
        return result;
    }

    public static void Post(int pid, IntPtr hwnd, uint msg, int wp, int lp) {
        int owner;
        GetWindowThreadProcessId(hwnd, out owner);
        if (owner != pid || !PostMessage(hwnd, msg, (IntPtr)wp, (IntPtr)lp))
            throw new InvalidOperationException("Could not address the test process.");
    }

    public static void InvokeQuit(int pid, IntPtr popup) {
        int owner;
        GetWindowThreadProcessId(popup, out owner);
        if (owner != pid) throw new InvalidOperationException("The test menu is no longer open.");
        Guid iid = typeof(IAccessible).GUID;
        IAccessible menu;
        Marshal.ThrowExceptionForHR(AccessibleObjectFromWindow(popup, 0xfffffffc, ref iid, out menu));
        int last = menu.accChildCount;
        if (last < 2 || menu.get_accName(1) != "Open TypeOn" || menu.get_accName(last) != "Quit")
            throw new InvalidOperationException("Expected a TypeOn menu ending with Quit.");
        menu.accDoDefaultAction(last);
    }
}
'@

$folder = Join-Path ([IO.Path]::GetTempPath()) ("TypeOn-tray-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $folder | Out-Null
$trace = Join-Path $folder 'events.tsv'
$options = @('--qa-draft-only', '--qa-review-window', ('"--preferences-dir=' + $folder + '\profile"'),
    ('"--exclusions-file=' + $folder + '\exclusions.json"'), ('"--focus-trace=' + $trace + '"'))
$exe = (Resolve-Path -LiteralPath $AppPath).Path
$repeat = $app = $null

function Wait-TrayCondition([string]$description, [scriptblock]$condition, [int]$timeout = 12) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    do {
        if ($app.HasExited) { throw "TypeOn exited with $($app.ExitCode) while waiting for $description." }
        if (& $condition) { return }
        Start-Sleep -Milliseconds 100
    } while ($watch.Elapsed.TotalSeconds -lt $timeout)
    throw "Timed out waiting for $description."
}

function Get-EventCount([string]$eventName) {
    if (!(Test-Path -LiteralPath $trace)) { return 0 }
    return @(Select-String -LiteralPath $trace -Pattern ("\t" + $eventName + "\t")).Count
}

try {
    if ($CheckOutage) {
        $attemptPath = Join-Path (Split-Path -Parent $exe) 'tray-attempts.txt'
        $previous = if (Test-Path -LiteralPath $attemptPath) { @(Get-Content -LiteralPath $attemptPath).Count } else { 0 }
    }
    # Hold the primary's handles before it publishes its PID or registers a wait.
    # A repeat launch must leave a pending signal even in this startup gap.
    $hash = [Security.Cryptography.SHA256]::Create()
    try {
        $normalized = [IO.Path]::GetFullPath("$folder\profile").ToUpperInvariant()
        $identity = [BitConverter]::ToString($hash.ComputeHash([Text.Encoding]::UTF8.GetBytes($normalized))).Replace('-', '')
    } finally { $hash.Dispose() }
    $signal = $lock = $null
    try {
        $signal = [Threading.EventWaitHandle]::new($false, [Threading.EventResetMode]::AutoReset, "Local\TypeOn.Reopen.$identity")
        $lock = [Threading.Mutex]::new($false, "Local\TypeOn.Desktop.$identity")
        $earlyOptions = $options.Clone()
        $earlyOptions[2] = '"--preferences-dir=' + $folder + '\.\PROFILE/"'
        $repeat = Start-Process -FilePath $exe -ArgumentList $earlyOptions -WindowStyle Hidden -PassThru
        if (!$repeat.WaitForExit(10000) -or $repeat.ExitCode -ne 0 -or !$signal.WaitOne(0)) {
            throw 'The repeat launch did not leave a signal during startup.'
        }
        $repeat.Dispose()
        $repeat = $null
        Write-Output 'Passed early reopen with an equivalent profile path and no foreground mapping.'
    } finally {
        if ($lock) { $lock.Dispose() }
        if ($signal) { $signal.Dispose() }
    }
    $startup = [Diagnostics.Stopwatch]::StartNew()
    $app = Start-Process -FilePath $exe -ArgumentList $options -WindowStyle Hidden -PassThru
    if ($CheckOutage) {
        Wait-TrayCondition 'launcher during registration failure' {
            (Get-EventCount TrayUnavailable) -ge 1 -and
                [TypeOnTrayProbe]::Find($app.Id, 'TypeOn Floating Launcher', $true) -ne [IntPtr]::Zero
        }
        Wait-TrayCondition 'automatic tray recovery' { (Get-EventCount TrayRegistered) -ge 1 } 155
        $ticks = @(Get-Content -LiteralPath $attemptPath | Select-Object -Skip $previous)
        if ($ticks.Count -ne 8) { throw "Expected eight tray attempts, found $($ticks.Count)." }
        $expected = 1,2,4,8,16,32,60
        $delays = for ($i = 0; $i -lt $expected.Count; $i++) {
            $seconds = ([long]$ticks[$i+1] - [long]$ticks[$i]) / 1000
            if ($seconds -lt $expected[$i] - 0.1 -or $seconds -gt $expected[$i] + 5) {
                throw "Unexpected tray retry delay of $seconds seconds after attempt $($i+1)."
            }
            $seconds
        }
        Write-Output "Passed automatic tray recovery with retry intervals in seconds of $($delays -join ', ')."
    }
    Wait-TrayCondition 'initial tray registration and floating icon' {
        (Get-EventCount TrayRegistered) -ge 1 -and
            [TypeOnTrayProbe]::Find($app.Id, 'TypeOn Floating Launcher', $true) -ne [IntPtr]::Zero
    }
    $startup.Stop()
    Write-Output "Observed registered tray and visible launcher after $($startup.ElapsedMilliseconds) ms."
    $appDirectory = Split-Path -Parent $exe
    $config = Get-Content -LiteralPath (Join-Path $appDirectory 'WritingAssistant.runtimeconfig.json') -Raw | ConvertFrom-Json
    if ($config.runtimeOptions.includedFrameworks) {
        # An SDK on a developer PC can conceal an accidental runtime dependency.
        # Check the resolved modules of this disposable process after startup.
        $app.Refresh()
        $loaded = @($app.Modules | ForEach-Object { $_.FileName })
        foreach ($module in 'coreclr.dll','hostpolicy.dll','Microsoft.UI.Xaml.dll') {
            if ((Join-Path $appDirectory $module) -notin $loaded) {
                throw "The self-contained app did not load its own $module."
            }
        }
        Write-Output 'Verified app-local .NET runtime, host policy and WinUI modules.'
    }
    $main = [TypeOnTrayProbe]::Find($app.Id, 'TypeOn Writing Assistant', $false)
    if ($main -eq [IntPtr]::Zero) { throw 'The tray owner window is missing.' }
    if ($CheckIcons) { [TypeOnTrayProbe]::CheckIcons($main) }
    $created = [TypeOnTrayProbe]::RegisterWindowMessage('TaskbarCreated')
    if (!$created) { throw 'Could not register the taskbar message.' }
    foreach ($attempt in 1,2) {
        $before = Get-EventCount TrayRegistered
        [TypeOnTrayProbe]::Post($app.Id, $main, $created, 0, 0)
        Wait-TrayCondition "registration after taskbar message $attempt" { (Get-EventCount TrayRegistered) -gt $before }
        if ($CheckIcons) { [TypeOnTrayProbe]::CheckIcons($main) }
    }
    $samples = for ($cycle = 1; $cycle -le $Cycles; $cycle++) {
        $hidden = Get-EventCount DesktopHidden
        $opened = Get-EventCount DesktopReopened
        # The initial tray owner and the subsequently opened writing desk
        # are separate windows. Close the visible desk on later iterations.
        $desk = [TypeOnTrayProbe]::Find($app.Id, 'TypeOn Floating Popup', $true)
        if ($cycle -gt 1 -and $desk -eq [IntPtr]::Zero) { throw "Missing desk before cycle $cycle." }
        $closing = if ($desk -eq [IntPtr]::Zero) { $main } else { $desk }
        [TypeOnTrayProbe]::Post($app.Id, $closing, 0x10, 0, 0) # WM_CLOSE
        Wait-TrayCondition "close to tray $cycle" {
            ($closing -ne $main -or (Get-EventCount DesktopHidden) -gt $hidden) -and
                [TypeOnTrayProbe]::Find($app.Id, 'TypeOn Floating Popup', $true) -eq [IntPtr]::Zero
        }
        $timer = [Diagnostics.Stopwatch]::StartNew()
        $repeat = Start-Process -FilePath $exe -ArgumentList $options -WindowStyle Hidden -PassThru
        if (!$repeat.WaitForExit(10000) -or $repeat.ExitCode -ne 0) { throw "Repeat launch $cycle failed." }
        $repeat.Dispose()
        $repeat = $null
        Wait-TrayCondition "the original profile reopening $cycle" {
            (Get-EventCount DesktopReopened) -gt $opened -and
                [TypeOnTrayProbe]::Find($app.Id, 'TypeOn Floating Popup', $true) -ne [IntPtr]::Zero
        }
        $timer.Stop()
        Start-Sleep -Milliseconds 1000 # Let the entrance animation and focus settle.
        $app.Refresh()
        [pscustomobject]@{
            Cycle = $cycle
            StartupMs = $startup.ElapsedMilliseconds
            ReopenMs = $timer.ElapsedMilliseconds
            Handles = $app.HandleCount
            Threads = $app.Threads.Count
            PrivateBytes = $app.PrivateMemorySize64
            WorkingSet = $app.WorkingSet64
        }
    }
    if ($ResourceLog) { $samples | Export-Csv -LiteralPath $ResourceLog -NoTypeInformation -NoClobber }
    Write-Output 'Passed initial registration, repeated taskbar messages, close to tray and same-profile reopening.'

    if ($IdleSeconds) {
        $desk = [TypeOnTrayProbe]::Find($app.Id, 'TypeOn Floating Popup', $true)
        [TypeOnTrayProbe]::Post($app.Id, $desk, 0x10, 0, 0)
        Wait-TrayCondition 'desk hidden for idle measurement' {
            [TypeOnTrayProbe]::Find($app.Id, 'TypeOn Floating Popup', $true) -eq [IntPtr]::Zero
        }
        Start-Sleep -Seconds 2
        $app.Refresh()
        $cpu = $app.TotalProcessorTime
        $privateStart = $app.PrivateMemorySize64
        $idle = [Diagnostics.Stopwatch]::StartNew()
        for ($remaining = $IdleSeconds; $remaining -gt 0; $remaining -= 30) {
            Start-Sleep -Seconds ([Math]::Min($remaining, 30))
            $app.Refresh()
            if ($app.HasExited -or [TypeOnTrayProbe]::Find($app.Id, 'TypeOn Floating Popup', $true) -ne [IntPtr]::Zero) {
                throw 'The app did not stay in the tray.'
            }
            $cpuMs = ($app.TotalProcessorTime - $cpu).TotalMilliseconds
            Write-Output "Tray idle elapsedMs=$($idle.ElapsedMilliseconds) cpuMs=$cpuMs privateStart=$privateStart privateEnd=$($app.PrivateMemorySize64) handles=$($app.HandleCount) threads=$($app.Threads.Count)"
        }
    }

    # Simulate the v4 context-menu callback on the test window, then use only its verified native menu.
    [TypeOnTrayProbe]::Post($app.Id, $main, 0x8001, 0x00640064, 0x0001007b)
    Wait-TrayCondition 'the tray menu with Quit' {
        [TypeOnTrayProbe]::Find($app.Id, '#32768', $true) -ne [IntPtr]::Zero
    }
    $popup = [TypeOnTrayProbe]::Find($app.Id, '#32768', $true)
    [TypeOnTrayProbe]::InvokeQuit($app.Id, $popup)
    if (!$app.WaitForExit(10000) -or $app.ExitCode -ne 0) {
        throw "Tray Quit failed. Exited=$($app.HasExited), code=$($app.ExitCode)"
    }
    if ((Get-EventCount DesktopClosed) -ne 1 -or !(Select-String -LiteralPath $trace -Pattern '\tDesktopClosing\t.*\tQuit\t' -Quiet)) {
        throw 'The clean quit events were missing.'
    }
    Write-Output 'Passed native tray menu Quit and clean shutdown.'
} finally {
    foreach ($process in $repeat,$app) {
        if ($process -and !$process.HasExited) { $process.Kill(); $process.WaitForExit() }
    }
    $resolved = (Resolve-Path -LiteralPath $folder).Path
    if ($resolved -eq [IO.Path]::GetFullPath($folder) -and
        [IO.Path]::GetFileName($resolved) -match '^TypeOn-tray-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
