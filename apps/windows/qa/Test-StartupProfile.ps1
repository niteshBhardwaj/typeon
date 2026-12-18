param([Parameter(Mandatory)][string]$AppPath)

# Hold a synthetic exclusions read open during a second launch. The instance
# must stay responsive, retain the activation, and reject unreadable rules.
$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'Use-DesktopRuntime.ps1')
. (Join-Path $PSScriptRoot 'DraftProbe.ps1')
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class StartupDispatcherProbe {
    [DllImport("user32.dll", CharSet=CharSet.Unicode)]
    static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
    [DllImport("user32.dll")]
    static extern int GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)]
    static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, IntPtr wp, IntPtr lp,
        uint flags, uint timeout, out IntPtr result);

    public static int OriginalThread(System.Diagnostics.Process app) {
        // ThreadPool workers may exit after enumeration. Snapshot each time
        // once, and verify the chosen thread against the real desk after launch.
        DateTime first = DateTime.MaxValue;
        int thread = 0;
        app.Refresh();
        foreach (System.Diagnostics.ProcessThread candidate in app.Threads) {
            DateTime started;
            try { started = candidate.StartTime; }
            catch (InvalidOperationException) { continue; }
            catch (System.ComponentModel.Win32Exception error) {
                if (error.NativeErrorCode != 87) throw;
                continue;
            }
            if (started < first) {
                first = started;
                thread = candidate.Id;
            }
        }
        if (thread == 0) throw new InvalidOperationException("No live startup thread.");
        return thread;
    }

    public static bool OwnsDesk(IntPtr desk, int pid, int thread) {
        int owner;
        return GetWindowThreadProcessId(desk, out owner) == thread && owner == pid;
    }

    public static bool Responds(int pid, int thread) {
        // WinUI creates message-only windows before constructing the desk.
        // Send WM_NULL only to this fixture's original STA thread.
        IntPtr hwnd = IntPtr.Zero;
        int owner;
        IntPtr result;
        while ((hwnd = FindWindowEx(new IntPtr(-3), hwnd, null, null)) != IntPtr.Zero) {
            if (GetWindowThreadProcessId(hwnd, out owner) == thread && owner == pid)
                return SendMessageTimeout(hwnd, 0, IntPtr.Zero, IntPtr.Zero, 2, 500, out result) != IntPtr.Zero;
        }
        return false;
    }
}
'@
$exe = (Resolve-Path -LiteralPath $AppPath).Path
foreach ($invalid in $false,$true) {
    $name = 'TypeOn-startup-' + [guid]::NewGuid().ToString('N')
    $folder = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) $name)
    $profile = New-Item -ItemType Directory -Path (Join-Path $folder.FullName 'profile')
    $index = Join-Path $profile.FullName 'profiles.json'
    if ($invalid) { [IO.File]::WriteAllText($index, '{}') }
    # Existing profile without a welcome marker. Corrupt preferences should
    # leave automatic draft review off and keep the editor usable.
    foreach ($file in 'draft-review','selection-tabs','qa-keyboard-shortcuts','writing-models','qa-inline-jump','appearance','floating-launcher') {
        Set-Content -LiteralPath (Join-Path $profile.FullName "$file.json") -Value '{' -Encoding ascii
    }
    $options = @('--qa-review-window','--qa-test-editor-only',
        ('"--preferences-dir=' + $profile.FullName + '"'), ('"--exclusions-file=\\.\pipe\' + $name + '"'))
    $pipe = [IO.Pipes.NamedPipeServerStream]::new($name, [IO.Pipes.PipeDirection]::Out, 1,
        [IO.Pipes.PipeTransmissionMode]::Byte, [IO.Pipes.PipeOptions]::Asynchronous)
    $app = $repeat = $null
    try {
        $connection = $pipe.WaitForConnectionAsync()
        $app = Start-Process -FilePath $exe -ArgumentList $options -WindowStyle Hidden -PassThru
        if (!$connection.Wait(10000)) { throw 'Startup did not request exclusions.' }
        $thread = [StartupDispatcherProbe]::OriginalThread($app)
        $watch = [Diagnostics.Stopwatch]::StartNew()
        while (![StartupDispatcherProbe]::Responds($app.Id, $thread)) {
            if ($watch.Elapsed.TotalSeconds -gt 5) { throw 'The main dispatcher did not respond during the delayed read.' }
            Start-Sleep -Milliseconds 100
        }
        $repeat = Start-Process -FilePath $exe -ArgumentList $options -WindowStyle Hidden -PassThru
        if (!$repeat.WaitForExit(10000) -or $repeat.ExitCode -ne 0) { throw 'Repeat launch failed during the delayed read.' }
        $json = if ($invalid) { '[' } else { '[]' }
        $bytes = [Text.Encoding]::UTF8.GetBytes($json)
        $pipe.Write($bytes, 0, $bytes.Length)
        $pipe.Dispose()
        $desk = Wait-DraftDesk $app
        if (![StartupDispatcherProbe]::OwnsDesk([IntPtr]$desk.Current.NativeWindowHandle, $app.Id, $thread)) {
            throw 'The thread that answered the startup probe does not own the writing desk.'
        }
        $expected = if ($invalid) { 'Review app exclusions' } else { 'Checking the test editor only' }
        Find-ReviewControl CheckingStatus $expected | Out-Null
        $live = Find-ReviewControl LiveChecking
        if ($live.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -ne
            [Windows.Automation.ToggleState]::Off) { throw 'Corrupt settings enabled live checking.' }
        if ($invalid) {
            Invoke-ReviewControl OpenPreferences
            $status = Find-ReviewControl WritingStatus
            if ($status.Current.Name -notlike '*load your saved preferences*') {
                throw 'The damaged profile warning was missing.'
            }
        }
        Request-SettingsQuit
        if (!$app.WaitForExit(10000) -or $app.ExitCode -ne 0) { throw 'Startup fixture failed to quit.' }
        if ($invalid -and [IO.File]::ReadAllText($index) -cne '{}') { throw 'The damaged profile was overwritten.' }
        Write-Output "Passed delayed read, repeat launch, corrupt settings and clean quit with status '$expected'."
    } finally {
        $pipe.Dispose()
        foreach ($process in $repeat,$app) {
            if ($process -and !$process.HasExited) { $process.Kill(); $process.WaitForExit() }
        }
    }
}
