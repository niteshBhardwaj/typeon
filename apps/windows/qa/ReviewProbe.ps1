# Shared by the editor tests. The caller supplies the editor ($fixture)
# and assistant processes, and sets the DPI context for physical screen coordinates.
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class InlineProbe {
    [StructLayout(LayoutKind.Sequential)] public struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct Input { public uint Type; public MouseInput Mouse; }
    [StructLayout(LayoutKind.Sequential)] struct MouseInput {
        public int X, Y;
        public uint Data, Flags, Time;
        public UIntPtr Extra;
    }
    [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out Point p);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out int id);
    [DllImport("user32.dll")] static extern uint SendInput(uint n, Input[] inputs, int size);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern IntPtr SendMessageTimeout(
        IntPtr hwnd, int msg, IntPtr w, IntPtr l, int flags, uint timeout, out IntPtr result);
    static bool Owned(IntPtr window, int pid) {
        int owner;
        return window != IntPtr.Zero && GetWindowThreadProcessId(window, out owner) != 0 && owner == pid;
    }
    public static void Move(int editor, int target, IntPtr control, int x, int y, bool click) {
        var p = new Point { X=x, Y=y };
        if (!Owned(GetForegroundWindow(), editor) || !Owned(control, target) || WindowFromPoint(p) != control ||
            !SetCursorPos(x,y)) throw new InvalidOperationException("The test target is covered or no longer active.");
        if (!click) return;
        if (!GetCursorPos(out p) || p.X != x || p.Y != y || WindowFromPoint(p) != control ||
            !Owned(control, target) || !Owned(GetForegroundWindow(), editor))
            throw new InvalidOperationException("The test target changed before the click.");
        var pair = new Input[2];
        pair[0].Mouse.Flags = 2;
        pair[1].Mouse.Flags = 4;
        if (SendInput(2, pair, Marshal.SizeOf(typeof(Input))) != 2)
            throw new InvalidOperationException("The popup click was not delivered.");
    }
    public static void Undo(int editor, IntPtr field) {
        IntPtr result;
        if (!Owned(field,editor) || !Owned(GetForegroundWindow(),editor) ||
            SendMessageTimeout(field, 0x304, IntPtr.Zero, IntPtr.Zero, 2, 1000, out result) == IntPtr.Zero ||
            result == IntPtr.Zero) throw new InvalidOperationException("Native Undo failed.");
    }
    public static void Select(int editor, IntPtr field, int start, int end) {
        IntPtr result;
        if (!Owned(field,editor) || !Owned(GetForegroundWindow(),editor) ||
            SendMessageTimeout(field, 0xb1, (IntPtr)start, (IntPtr)end, 2, 1000, out result) == IntPtr.Zero)
            throw new InvalidOperationException("Could not select the fixture passage.");
    }
}
'@

function Wait-InlineResult([string]$what, [scriptblock]$probe) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    do {
        if ($assistant.HasExited -or $fixture.HasExited) { throw "Window closed while waiting for $what." }
        $result = & $probe
        if ($result) { return $result }
        Start-Sleep -Milliseconds 80
    } while ($watch.Elapsed.TotalSeconds -lt 8)
    throw "Timed out waiting for $what."
}

function Find-OwnedElement($process, [string]$name, [switch]$Edit) {
    $owner = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $process.Id)
    $named = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, $name)
    $kind = if ($Edit -or $process.Id -eq $fixture.Id) { [Windows.Automation.ControlType]::Edit } else { [Windows.Automation.ControlType]::Button }
    $type = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, $kind)
    $match = [Windows.Automation.AndCondition]::new($named, $type)
    $windows = [Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children, $owner)
    foreach ($window in $windows) {
        $element = $window.FindFirst([Windows.Automation.TreeScope]::Descendants, $match)
        if ($element -and $element.Current.IsEnabled -and !$element.Current.IsOffscreen) { return $element }
    }
    # Notepad owns the non-activating inline popup. UI Automation nests it
    # under the editor instead of listing it as a child of the desktop.
    if ($process.Id -eq $assistant.Id -and $fixture.ProcessName -eq 'Notepad') {
        $editor = [Windows.Automation.AutomationElement]::FromHandle($fixture.MainWindowHandle)
        $owned = [Windows.Automation.AndCondition]::new($owner, $match)
        $element = $editor.FindFirst([Windows.Automation.TreeScope]::Descendants, $owned)
        if ($element -and $element.Current.IsEnabled -and !$element.Current.IsOffscreen) { return $element }
    }
}

function Invoke-TestButton($button) {
    $b = $button.Current.BoundingRectangle
    [InlineProbe]::Move($fixture.Id, $assistant.Id, [IntPtr]$button.Current.NativeWindowHandle, $b.X+$b.Width/2, $b.Y+$b.Height/2, $true)
}

function Invoke-TestLauncher($launcher) {
    # The collapsed launcher exposes only its outside edge. UI Automation
    # reports the expanded bounds throughout the reveal animation.
    $b = $launcher.Current.BoundingRectangle
    $handle = [IntPtr]$launcher.Current.NativeWindowHandle
    [InlineProbe]::Move($fixture.Id, $assistant.Id, $handle, $b.Right-1, $b.Y+$b.Height/2, $false)
    Wait-InlineResult 'the launcher to reveal its center' {
        $rect = $launcher.Current.BoundingRectangle
        $center = New-Object InlineProbe+Point
        $center.X = $rect.X + $rect.Width/2
        $center.Y = $rect.Y + $rect.Height/2
        [InlineProbe]::WindowFromPoint($center) -eq $handle
    } | Out-Null
    Invoke-TestButton $launcher
}

function Invoke-LocalSelectionAction([ValidateSet('Improve','Proofread','Shorten')][string]$action) {
    $help = switch ($action) {
        'Improve' { 'Preview corrections and clarity suggestions on this device.' }
        'Proofread' { 'Check spelling, grammar and punctuation on this device.' }
        'Shorten' { 'Preview shorter wording on this device.' }
    }
    $more = Wait-InlineResult 'selection menu' { Find-OwnedElement $assistant 'More' }
    if (!(Find-OwnedElement $assistant $action)) { Invoke-TestButton $more }
    $button = Wait-InlineResult $action { Find-OwnedElement $assistant $action }
    if ($button.Current.HelpText -cne $help) { throw "The $action tab did not confirm offline mode." }
    Invoke-TestButton $button
}

function Invoke-PanelButton([string]$name) {
    $button = Wait-InlineResult $name { Find-OwnedElement $assistant $name }
    $button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
}
