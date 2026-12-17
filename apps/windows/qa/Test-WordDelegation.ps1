# Use PowerShell 7 on .NET 10 with desktop Word closed. Only the temporary
# document created below may be changed or closed by this check.
$ErrorActionPreference = 'Stop'
$release = Join-Path $PSScriptRoot '../WritingAssistant/bin/Release/net10.0-windows10.0.19041.0/win-x64'
$assemblies = foreach ($name in 'Interop.UIAutomationClient', 'TypeOn.Preferences', 'WritingAssistant.Focus') {
    $path = (Resolve-Path -LiteralPath (Join-Path $release "$name.dll")).Path
    [void][Reflection.Assembly]::LoadFrom($path)
    $path
}
$references = (Get-ChildItem "$PSHOME/ref/*.dll").FullName + $assemblies
Add-Type -ReferencedAssemblies $references -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Threading;
using WritingAssistant.Focus;
using Interop.UIAutomationClient;

public static class WordDelegationCheck {
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
    public static void Verify(int wordProcess, IntPtr window) {
        if (GetForegroundWindow() != window) {
            var automation = (IUIAutomation)new CUIAutomation8();
            var root = automation.ElementFromHandle(window);
            if (root.CurrentProcessId != wordProcess)
                throw new InvalidOperationException("The scratch window changed owners.");
            root.SetFocus();
            SetForegroundWindow(window);
            if (!SpinWait.SpinUntil(() => GetForegroundWindow() == window, 2000))
                throw new InvalidOperationException("The new Word window did not receive focus.");
        }
        int reads = 0;
        string last = "no event";
        using var delegated = new ManualResetEventSlim();
        using var monitor = new FocusMonitor(
            observation => {
                last = observation.State.ToString();
                if (observation.Window?.ProcessId == wordProcess &&
                    observation.State == FocusState.Delegated && observation.Paragraph is null)
                    delegated.Set();
            },
            reading: (_, _) => Interlocked.Increment(ref reads),
            // The monitor asks the global switch first, then checks the host.
            canAccess: name => name is null || string.Equals(name, "WINWORD", StringComparison.OrdinalIgnoreCase));
        monitor.Configure(true, Array.Empty<string>());
        if (!delegated.Wait(6000)) throw new InvalidOperationException("Word was not delegated. Last event was " + last);
        monitor.Configure(false, Array.Empty<string>());
        if (Volatile.Read(ref reads) != 0) throw new InvalidOperationException("The desktop monitor attempted a field read.");
    }
}
'@

if (Get-Process WINWORD -ErrorAction SilentlyContinue) { throw 'Close desktop Word before running this test.' }
$word = $draft = $null
$owned = $false
$sample = 'We was ready. Use teh box in order to go.'
try {
    $word = New-Object -ComObject Word.Application
    if ($word.Documents.Count -ne 0) { throw 'Word has an existing document.' }
    $owned = $true
    $draft = $word.Documents.Add()
    $draft.Content.Text = $sample
    $word.Visible = $true
    $draft.Activate()
    $window = $draft.ActiveWindow.Hwnd
    $process = Get-Process WINWORD | Where-Object { $_.MainWindowHandle -eq $window }
    if (@($process).Count -ne 1) { throw 'Could not identify the scratch document window.' }
    $draft.Range(3, 6).Select()
    [WordDelegationCheck]::Verify($process.Id, $window)
    $draft.Range(8, 8).Select()
    [WordDelegationCheck]::Verify($process.Id, $window)
    Write-Output "Passed Word $($word.Version) build $($word.Build) delegation for selection and caret with zero desktop field reads."
    # wdAllowOnlyReading, applied only to the new unsaved fixture.
    if ($draft.Path -or $draft.Content.Text -cne ($sample + [char]13)) { throw 'Unexpected Word fixture.' }
    $draft.Protect(3, $true, '')
    if ($draft.ProtectionType -ne 3) { throw 'Word did not apply read-only protection.' }
    $draft.Range(3, 6).Select()
    [WordDelegationCheck]::Verify($process.Id, $window)
    if ($draft.Content.Text -cne ($sample + [char]13)) { throw 'Protected text changed.' }
    Write-Output 'Passed protected Word selection with zero desktop field reads and unchanged text.'
} finally {
    if ($null -ne $draft -and $draft.Content.Text -ceq ($sample + [char]13) -and !$draft.Path) {
        $draft.Close(0)
    }
    if ($owned -and $word.Documents.Count -eq 0) { $word.Quit(0) }
}
