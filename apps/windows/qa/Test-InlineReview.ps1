param([Parameter(Mandatory)][string]$OutputDirectory)

# Windows PowerShell 5.1. Drive only a disposable TypeOn instance and its native test editor.
$ErrorActionPreference = 'Stop'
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
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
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
        if ($assistant.HasExited -or $fixture.HasExited) { throw "Test window closed while waiting for $what." }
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
}

function Invoke-TestButton($button) {
    $b = $button.Current.BoundingRectangle
    [InlineProbe]::Move($fixture.Id, $assistant.Id, [IntPtr]$button.Current.NativeWindowHandle, $b.X+$b.Width/2, $b.Y+$b.Height/2, $true)
}

function Invoke-PanelButton([string]$name) {
    $button = Wait-InlineResult $name { Find-OwnedElement $assistant $name }
    $button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
}

$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$runtime = 'bin/Release/net10.0-windows10.0.19041.0/win-x64'
if (Get-Process WritingAssistant,WritingAssistant.TestEditor -ErrorAction SilentlyContinue) {
    throw 'Close other TypeOn instances and test editors before the inline check.'
}
$folder = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
$trace = Join-Path $folder 'focus.tsv'
$options = @('--qa-test-editor-only', ('"--preferences-dir=' + $folder + '\profile"'),
    ('"--exclusions-file=' + $folder + '\exclusions.json"'), ('"--focus-trace=' + $trace + '"'))
$assistant = $fixture = $null
$dpi = [InlineProbe]::SetThreadDpiAwarenessContext([IntPtr](-4))
$cursor = New-Object InlineProbe+Point
$restore = [InlineProbe]::GetCursorPos([ref]$cursor)
try {
    $assistant = Start-Process -FilePath "$root/WritingAssistant/$runtime/WritingAssistant.exe" -WindowStyle Hidden -ArgumentList $options -PassThru
    Start-Sleep -Seconds 2
    $fixture = Start-Process -FilePath "$root/WritingAssistant.TestEditor/$runtime/WritingAssistant.TestEditor.exe" -ArgumentList '--review-fixture' -PassThru
    $field = Wait-InlineResult 'Draft A' { Find-OwnedElement $fixture 'Draft A' }
    $other = Find-OwnedElement $fixture 'Draft B'
    $value = $field.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
    $neighbor = $other.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
    $before = $neighbor.Current.Value
    $text = [char]::ConvertFromUtf32(0x1f600) + ' I am try to fix teh app in order to go.'
    $field.SetFocus()
    $value.SetValue($text)
    $cases = [ordered]@{ 'try' = 'trying'; 'teh' = 'the'; 'in order to' = 'to' }
    $offsets = ($cases.Keys | ForEach-Object {
        $start = $text.IndexOf($_, [StringComparison]::Ordinal)
        '{0},{1}' -f $start,($start + $_.Length)
    }) -join ';'
    $minimumRevision = -1
    $index = 0
    foreach ($original in $cases.Keys) {
        $replacement = $cases[$original]
        $paint = Wait-InlineResult 'three underlines on the current draft' {
            $lines = Get-Content -LiteralPath $trace
            $analysis = $lines -match "\tAnalysisPublished\t.*\t$offsets\t" | Select-Object -Last 1
            if ($analysis) {
                $revision = [long]($analysis -split "\t")[1]
                if ($revision -gt $minimumRevision) {
                    $lines -match "\t$revision\tUnderlinePainted\t$($fixture.Id)\t" | Select-Object -Last 1
                }
            }
        }
        $parts = $paint -split "\t"
        $minimumRevision = [long]$parts[1]
        $segments = $parts[6] -split ';'
        if ($segments.Count -ne 3) { throw 'Expected three distinct underline rectangles.' }
        $x,$y,$w,$h = [int[]]($segments[$index] -split ',')
        [InlineProbe]::Move($fixture.Id, $fixture.Id, [IntPtr]$field.Current.NativeWindowHandle, $x+$w/2, $y+$h/2, $false)
        $choice = Wait-InlineResult "replacement for $original" { Find-OwnedElement $assistant "Replace with $replacement" }
        $button = if ($index -eq 1) { $choice } else { Find-OwnedElement $assistant 'Accept replacement' }
        if (!$button) { throw 'The inline popup has no editable replacement.' }
        Invoke-TestButton $button
        $expected = $text.Replace($original, $replacement)
        Wait-InlineResult 'exact correction' { $value.Current.Value -ceq $expected } | Out-Null
        [InlineProbe]::Undo($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle)
        if ($value.Current.Value -cne $text -or $neighbor.Current.Value -cne $before) { throw 'Undo or draft isolation failed.' }
        Write-Output "Passed hover, popup, replacement and one Undo for '$original'."
        $index++
    }
    $start = $text.IndexOf('I am', [StringComparison]::Ordinal)
    $improved = 'I am trying to fix the app to go.'
    [InlineProbe]::Select($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle, $start, $text.Length)
    Invoke-TestButton (Wait-InlineResult 'selection arrow' { Find-OwnedElement $assistant 'Open writing tools for selection' })
    Invoke-TestButton (Wait-InlineResult 'Improve' { Find-OwnedElement $assistant 'Improve' })
    Wait-InlineResult 'exact local preview' {
        $preview = Find-OwnedElement $assistant 'Suggested text' -Edit
        if ($preview) { $preview.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -ceq $improved }
    } | Out-Null
    Invoke-TestButton (Wait-InlineResult 'Accept selection' { Find-OwnedElement $assistant 'Accept' })
    Wait-InlineResult 'updated selection only' { $value.Current.Value -ceq ($text.Substring(0, $start) + $improved) } | Out-Null
    [InlineProbe]::Undo($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle)
    if ($value.Current.Value -cne $text -or $neighbor.Current.Value -cne $before) { throw 'Selection Undo or draft isolation failed.' }
    Write-Output 'Passed selection arrow, Improve, exact preview, replacement, preserved prefix and one Undo.'

    # With a caret and no selection the launcher should preview the full paragraph.
    [InlineProbe]::Select($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle, $start, $start)
    $owner = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $assistant.Id)
    $launcher = Wait-InlineResult 'the launcher with three suggestions' {
        [Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children, $owner) |
            Where-Object { $_.Current.Name -like 'TypeOn Floating Launcher*3 suggestions*' } | Select-Object -First 1
    }
    Invoke-TestButton $launcher
    Invoke-PanelButton 'Improve writing'
    Invoke-PanelButton 'Preview local fixes'
    $full = $text.Substring(0, $start) + $improved
    Wait-InlineResult 'full paragraph preview' {
        $preview = Find-OwnedElement $assistant 'Suggested rewrite' -Edit
        if ($preview) { $preview.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -ceq $full }
    } | Out-Null
    Invoke-PanelButton 'Accept'
    Wait-InlineResult 'updated paragraph' { $value.Current.Value -ceq $full } | Out-Null
    [InlineProbe]::Undo($fixture.Id, [IntPtr]$field.Current.NativeWindowHandle)
    if ($value.Current.Value -cne $text -or $neighbor.Current.Value -cne $before) { throw 'Paragraph Undo or draft isolation failed.' }
    Write-Output 'Passed launcher, Improve writing, full paragraph preview, replacement and one Undo.'
    Wait-InlineResult 'paragraph application in the trace' {
        Select-String -LiteralPath $trace -Pattern '\tImproveWritingApplied\t' -Quiet
    } | Out-Null
    $lines = Get-Content -LiteralPath $trace
    $events = @{ ReviewAcceptDispatched = 3; ReviewApplied = 3; SelectionImproveApplied = 1; ImproveWritingApplied = 1 }
    foreach ($eventName in $events.Keys) {
        if (@($lines -match ("\t" + $eventName + "\t")).Count -ne $events[$eventName]) {
            throw "Unexpected event count for $eventName."
        }
    }
    foreach ($line in $lines -match '\tReadAttempt\t') {
        if (($line -split "\t")[3] -ne $fixture.Id) { throw 'A read targeted a process outside the fixture.' }
    }
} finally {
    if ($restore) { [void][InlineProbe]::SetCursorPos($cursor.X, $cursor.Y) }
    if ($dpi -ne [IntPtr]::Zero) { [void][InlineProbe]::SetThreadDpiAwarenessContext($dpi) }
    foreach ($process in $fixture,$assistant) {
        if ($process -and !$process.HasExited) { $process.Kill(); $process.WaitForExit() }
    }
}
