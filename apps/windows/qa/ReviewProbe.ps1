# Shared by the editor tests. The caller supplies the editor ($fixture)
# and assistant processes, and sets the DPI context for physical screen coordinates.
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class InlineProbe {
    [StructLayout(LayoutKind.Sequential)] public struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct ThreadInfo {
        public uint Size, Flags;
        public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public int Left, Top, Right, Bottom;
    }
    [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint thread, ref ThreadInfo info);
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr window, ref Point p);
    public static Point NativeCaret(int editor) {
        var info = new ThreadInfo { Size=(uint)Marshal.SizeOf(typeof(ThreadInfo)) };
        if (!GetGUIThreadInfo(0, ref info) || !Owned(info.Caret, editor))
            throw new Exception("No native caret in the test editor");
        var p = new Point { X=info.Left, Y=(info.Top+info.Bottom)/2 };
        if (!ClientToScreen(info.Caret, ref p)) throw new Exception("Cannot map native caret");
        return p;
    }
    // WinUser.h POINTER_TYPE_INFO on x64. Only the common POINTER_INFO
    // fields below are supplied. All optional pen and touch data stays zero.
    [StructLayout(LayoutKind.Explicit, Size=152)]
    struct PointerFrame {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public uint PointerType;
        [FieldOffset(12)] public uint Id;
        [FieldOffset(20)] public uint Flags;
        [FieldOffset(40)] public Point Location;
    }
    [DllImport("user32.dll", SetLastError=true)] static extern IntPtr CreateSyntheticPointerDevice(uint type, uint count, uint mode);
    [DllImport("user32.dll", SetLastError=true)] static extern bool InjectSyntheticPointerInput(IntPtr device, ref PointerFrame frame, uint count);
    [DllImport("user32.dll")] static extern void DestroySyntheticPointerDevice(IntPtr device);
    public static void TapMarker(int editor, int assistant, IntPtr marker, Point center, bool pen) {
        if (IntPtr.Size != 8) throw new PlatformNotSupportedException("Use x64 PowerShell.");
        uint type = pen ? 3u : 2u; // PT_PEN or PT_TOUCH
        IntPtr device = CreateSyntheticPointerDevice(type, 1, 3);
        if (device == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
        try {
            if (!Owned(GetForegroundWindow(), editor) || !Owned(marker, assistant) ||
                GetAncestor(WindowFromPoint(center), 2) != marker)
                throw new InvalidOperationException("The editor or writing marker changed.");
            var frame = new PointerFrame { Type=type, PointerType=type, Id=1, Location=center,
                Flags=0x10000 | 2 | 4 }; // DOWN, INRANGE, INCONTACT
            if (!InjectSyntheticPointerInput(device, ref frame, 1)) throw new System.ComponentModel.Win32Exception();
            System.Threading.Thread.Sleep(35);
            frame.Flags = 0x40000; // UP at the original contact
            if (!InjectSyntheticPointerInput(device, ref frame, 1)) throw new System.ComponentModel.Win32Exception();
        } finally { DestroySyntheticPointerDevice(device); }
    }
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
    public static bool ForegroundMatches(IntPtr window, string name) {
        int id;
        if (window == IntPtr.Zero || GetWindowThreadProcessId(window, out id) == 0) return false;
        try {
            using (var process = System.Diagnostics.Process.GetProcessById(id))
                return String.Equals(process.ProcessName, name, StringComparison.OrdinalIgnoreCase);
        } catch (ArgumentException) { return false; }
    }
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(Point point, uint flags);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
    public static uint DestinationDpi(Point point) {
        IntPtr monitor = MonitorFromPoint(point, 0);
        uint x, y;
        if (monitor == IntPtr.Zero || GetDpiForMonitor(monitor, 0, out x, out y) != 0 || x == 0)
            throw new InvalidOperationException("Cannot determine the destination display DPI.");
        return x;
    }
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr hwnd, uint flag);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out int id);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] static extern uint GetPixel(IntPtr dc, int x, int y);
    // A transparent or unpainted island can still pass WindowFromPoint.
    // Only sample the marker itself. Never save a screenshot or raw colors.
    public static bool MarkerPainted(int pid, Point center, uint accent) {
        IntPtr root = GetAncestor(WindowFromPoint(center), 2);
        if (!Owned(root, pid)) return false;
        int offset = Math.Max(2, (int)Math.Round(GetDpiForWindow(root) * 4.0 / 96));
        IntPtr dc = GetDC(IntPtr.Zero);
        if (dc == IntPtr.Zero) return false;
        try {
            int matches = 0;
            foreach (int x in new int[] {-offset, 0, offset})
            foreach (int y in new int[] {-offset, 0, offset}) {
                Point p = new Point { X = center.X + x, Y = center.Y + y };
                if (GetAncestor(WindowFromPoint(p), 2) != root) continue;
                uint color = GetPixel(dc, p.X, p.Y);
                if (color == 0xffffffff) continue;
                bool close = true;
                for (int shift = 0; shift < 24; shift += 8)
                    close &= Math.Abs((int)((color >> shift) & 255) - (int)((accent >> shift) & 255)) <= 16;
                if (close) matches++;
            }
            return matches >= 5;
        } finally { ReleaseDC(IntPtr.Zero, dc); }
    }
    [DllImport("user32.dll")] static extern uint SendInput(uint n, Input[] inputs, int size);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern IntPtr SendMessageTimeout(
        IntPtr hwnd, int msg, IntPtr w, IntPtr l, int flags, uint timeout, out IntPtr result);
    static bool Owned(IntPtr window, int pid) {
        int owner;
        return window != IntPtr.Zero && GetWindowThreadProcessId(window, out owner) != 0 && owner == pid;
    }
    [StructLayout(LayoutKind.Sequential)] struct FrameRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out FrameRect rect);
    // Only sample the outer padding of the foreground disposable TypeOn
    // window. The synthetic page is blue to distinguish it from a white flash.
    public static string OpeningFrames(int pid, int dotY, bool expectAbove, bool expectDark) {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        int initialTop = 0, shift = 0, distance = 0;
        long first = 0, settled = 0;
        int blankFrames = 0, squareFrames = 0, checkedFrames = 0;
        int samples = 0, light = 0, dark = 0, flips = 0, side = 0, overlap = 0;
        IntPtr dc = GetDC(IntPtr.Zero);
        try {
            while (watch.ElapsedMilliseconds < 1150) {
                System.Threading.Thread.Sleep(4);
                IntPtr window = GetForegroundWindow();
                FrameRect r;
                if (!Owned(window, pid) || !GetWindowRect(window, out r) || r.Right-r.Left < 250) continue;
                var p = new Point { X=(r.Left+r.Right)/2, Y=r.Top+5 };
                if (GetAncestor(WindowFromPoint(p),2) != window) continue;
                uint rgb = GetPixel(dc, p.X, p.Y);
                if (rgb == 0xffffffff) continue;
                samples++;
                int red = (int)(rgb & 255), green = (int)((rgb >> 8) & 255), blue = (int)((rgb >> 16) & 255);
                if (red > 220 && green > 220 && blue > 220) light++;
                if (red < 90 && green < 90 && blue < 110) dark++;
                // Sample the real first light header, not just the settled
                // background color. Keep pixels in memory only.
                if (!expectDark && red >= 245 && green >= 245 && blue >= 245 &&
                    checkedFrames < 3 && r.Bottom - r.Top >= 64 && r.Right - r.Left < 2000) {
                    using (var header = new System.Drawing.Bitmap(r.Right-r.Left, 64))
                    using (var graphics = System.Drawing.Graphics.FromImage(header)) {
                        graphics.CopyFromScreen(r.Left,r.Top,0,0,header.Size);
                        bool ink = false;
                        for (int y=9; y<61 && !ink; y++)
                            for (int x=30; x<header.Width-30; x+=2) {
                                var pixel = header.GetPixel(x,y);
                                if (pixel.R<165 && pixel.G<165 && pixel.B<180) { ink=true; break; }
                            }
                        if (!ink) blankFrames++;
                        if (header.GetPixel(1,1).R>245 && header.GetPixel(header.Width-2,1).R>245) squareFrames++;
                        checkedFrames++;
                    }
                }
                if (samples == 1) initialTop = r.Top;
                shift = Math.Max(shift, Math.Abs(r.Top - initialTop));
                if (samples == 1) first = watch.ElapsedMilliseconds;
                bool matchesSurface = expectDark
                    ? Math.Abs(red-27) <= 3 && Math.Abs(green-33) <= 3 && Math.Abs(blue-43) <= 3
                    : red >= 252 && green >= 252 && blue >= 252;
                if (settled == 0 && matchesSurface)
                    settled = watch.ElapsedMilliseconds;
                int current = r.Bottom <= dotY ? -1 : r.Top >= dotY ? 1 : 0;
                distance = current < 0 ? dotY - r.Bottom : r.Top - dotY;
                if (Math.Abs(distance - 18 * GetDpiForWindow(window) / 96.0) > 2)
                    throw new Exception("Unexpected dot center to card distance: " + distance);
                if (current == 0) overlap++;
                if (side != 0 && side != current) flips++;
                side = current;
            }
        } finally { ReleaseDC(IntPtr.Zero, dc); }
        string summary = String.Format("samples={0} light={1} dark={2} overlaps={3} flips={4}",samples,light,dark,overlap,flips);
        if (!expectDark) summary += " headers=" + checkedFrames + " blank=" + blankFrames + " square=" + squareFrames;
        if (!expectDark && (checkedFrames == 0 || blankFrames > 0 || squareFrames > 0)) throw new Exception(summary);
        summary += " dotToCard=" + distance + " firstSampleMs=" + first + " settledMs=" + settled + " shift=" + shift;
        summary += side < 0 ? " above" : " below";
        if (settled == 0 || shift > 2 || (expectDark ? dark < 3 || light > 0 : light < 3 || dark > 0) || flips > 0 || overlap > 0 || (expectAbove && side != -1)) throw new Exception(summary);
        return summary;
    }
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
    public static void ActivateEditor(int editor, IntPtr window) {
        if (!Owned(window, editor)) throw new InvalidOperationException("The editor window changed.");
        if (GetForegroundWindow() != window) SetForegroundWindow(window);
    }
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    // SendInput uses physical buttons. Respect SM_SWAPBUTTON for primary clicks.
    static uint PrimaryDown() { return GetSystemMetrics(23) != 0 ? 8u : 2u; }
    public static void Move(int editor, int target, IntPtr control, int x, int y, bool click) {
        var p = new Point { X=x, Y=y };
        if (!Owned(GetForegroundWindow(), editor) || !Owned(control, target) || WindowFromPoint(p) != control ||
            !SetCursorPos(x,y)) throw new InvalidOperationException("The test target is covered or no longer active.");
        if (!click) return;
        if (!GetCursorPos(out p) || p.X != x || p.Y != y || WindowFromPoint(p) != control ||
            !Owned(control, target) || !Owned(GetForegroundWindow(), editor))
            throw new InvalidOperationException("The test target changed before the click.");
        var pair = new Input[2];
        pair[0].Mouse.Flags = PrimaryDown();
        pair[1].Mouse.Flags = pair[0].Mouse.Flags << 1;
        if (SendInput(2, pair, Marshal.SizeOf(typeof(Input))) != 2)
            throw new InvalidOperationException("The popup click was not delivered.");
    }
    // Exercise Direct Manipulation as well as the wheel path. This injects
    // touchscreen contact, not a hardware precision touchpad gesture.
    public static void PanPicker(int editor, int assistant, int x, int from, int to) {
        if (IntPtr.Size != 8) throw new PlatformNotSupportedException("Use x64 PowerShell.");
        IntPtr device = CreateSyntheticPointerDevice(2, 1, 3);
        if (device == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
        try {
            var frame = new PointerFrame { Type=2, PointerType=2, Id=1 };
            for (int i=0; i<=19; ++i) {
                frame.Location = new Point { X=x, Y=from+(to-from)*Math.Min(i,18)/18 };
                IntPtr front = GetForegroundWindow();
                if ((!Owned(front, editor) && !Owned(front, assistant)) || !Owned(WindowFromPoint(frame.Location), assistant))
                    throw new InvalidOperationException("The test picker is covered or no longer active.");
                frame.Flags = i == 19 ? 0x40000u : (i == 0 ? 0x10000u : 0x20000u) | 2u | 4u;
                if (!InjectSyntheticPointerInput(device, ref frame, 1)) throw new System.ComponentModel.Win32Exception();
                System.Threading.Thread.Sleep(i == 18 ? 140 : 15);
            }
        } finally { DestroySyntheticPointerDevice(device); }
    }
    public static void ScrollPicker(int editor, int assistant, int x, int y, int delta) {
        ScrollPicker(editor, assistant, x, y, delta, false);
    }
    public static void ScrollPicker(int editor, int assistant, int x, int y, int delta, bool horizontal) {
        var point = new Point { X=x, Y=y };
        var hit = WindowFromPoint(point);
        var foreground = GetForegroundWindow();
        if (!Owned(foreground, editor) && !Owned(foreground, assistant))
            throw new InvalidOperationException("Test editor or popup lost focus.");
        Move(Owned(foreground, editor) ? editor : assistant, assistant, hit, x, y, false);
        var wheel = new Input[1];
        wheel[0].Mouse.Flags = horizontal ? 0x1000u : 0x0800u;
        wheel[0].Mouse.Data = unchecked((uint)delta);
        if (SendInput(1, wheel, Marshal.SizeOf(typeof(Input))) != 1)
            throw new InvalidOperationException("Cannot scroll the picker.");
    }
    public static void ClickOutside(int editor, int target, IntPtr control, int x, int y) {
        HoldClick(editor, target, control, x, y, 85);
    }
    public static void HoldClick(int editor, int target, IntPtr control, int x, int y, int milliseconds) {
        if (milliseconds < 1 || milliseconds > 1500) throw new ArgumentOutOfRangeException("milliseconds");
        Move(editor, target, control, x, y, false);
        Point current;
        if (GetAsyncKeyState(1) < 0 || GetAsyncKeyState(2) < 0 || !Owned(GetForegroundWindow(), editor) ||
            !GetCursorPos(out current) || current.X != x || current.Y != y ||
            WindowFromPoint(current) != control || !Owned(control, target))
            throw new InvalidOperationException("Outside target changed.");
        var mouse = new Input[1];
        uint down = PrimaryDown();
        mouse[0].Mouse.Flags = down;
        if (SendInput(1, mouse, Marshal.SizeOf(typeof(Input))) != 1)
            throw new InvalidOperationException("Unable to press the editor.");
        try { System.Threading.Thread.Sleep(milliseconds); }
        finally {
            mouse[0].Mouse.Flags = down << 1;
            if (SendInput(1, mouse, Marshal.SizeOf(typeof(Input))) != 1)
                throw new InvalidOperationException("Unable to release the editor.");
        }
    }
    // A SetCursorPos warp alone does not reliably deliver a WinUI PointerEntered
    // to an inactive XAML island. Follow it with a real, button-free mouse move.
    public static void Hover(int editor, int target, IntPtr control, int x, int y) {
        Move(editor, target, control, x, y, false);
        Point p;
        if (!GetCursorPos(out p) || p.X != x || p.Y != y || WindowFromPoint(p) != control ||
            !Owned(control, target) || !Owned(GetForegroundWindow(), editor))
            throw new InvalidOperationException("The hover target changed.");
        var input = new Input[1];
        input[0].Mouse.Flags = 0x2001; // MOVE, MOVE_NOCOALESCE
        input[0].Mouse.Y = 1;
        if (SendInput(1, input, Marshal.SizeOf(typeof(Input))) != 1)
            throw new InvalidOperationException("The hover was not delivered.");
    }
    public static void DragLauncher(int editor, int target, IntPtr launcher, Point p) {
        DragLauncherTo(editor, target, launcher, p, new Point { X = p.X, Y = p.Y + 26 });
    }
    public static void DragLauncherTo(int editor, int target, IntPtr launcher, Point p, Point destination) {
        if (GetAsyncKeyState(1) < 0 || GetAsyncKeyState(2) < 0)
            throw new InvalidOperationException("Release the mouse before the launcher test.");
        IntPtr hit = WindowFromPoint(p);
        if (GetAncestor(hit, 2) != launcher || !Owned(launcher, target))
            throw new InvalidOperationException("Launcher obscured.");
        Move(editor, target, hit, p.X, p.Y, false);
        Point current;
        if (!GetCursorPos(out current) || current.X != p.X || current.Y != p.Y ||
            WindowFromPoint(p) != hit || !Owned(GetForegroundWindow(), editor))
            throw new InvalidOperationException("Launcher or focus moved.");
        var mouse = new Input[1];
        uint down = PrimaryDown();
        mouse[0].Mouse.Flags = down;
        if (SendInput(1, mouse, Marshal.SizeOf(typeof(Input))) != 1)
            throw new InvalidOperationException("Unable to press launcher.");
        try {
            System.Threading.Thread.Sleep(90);
            if (!Owned(GetForegroundWindow(), editor) || GetAncestor(WindowFromPoint(p), 2) != launcher ||
                !GetCursorPos(out current) || current.X != p.X || current.Y != p.Y ||
                !SetCursorPos(destination.X, destination.Y))
                throw new InvalidOperationException("Drag interrupted.");
            System.Threading.Thread.Sleep(100);
            if (!GetCursorPos(out current) || current.X != destination.X || current.Y != destination.Y ||
                !Owned(GetForegroundWindow(), editor))
                throw new InvalidOperationException("The pointer or editor changed during the drag.");
        } finally {
            mouse[0].Mouse.Flags = down << 1;
            if (SendInput(1, mouse, Marshal.SizeOf(typeof(Input))) != 1)
                throw new InvalidOperationException("Unable to release launcher.");
        }
    }
    public static void TypeSnippetTrigger(int editor, IntPtr field, int caret) {
        IntPtr result;
        if (!HasSelection(editor, field, caret, caret) ||
            SendMessageTimeout(field, 0x102, (IntPtr)92, (IntPtr)1, 2, 1000, out result) == IntPtr.Zero)
            throw new InvalidOperationException("Could not type the trigger into the fixture.");
    }
    [DllImport("user32.dll", CharSet=CharSet.Unicode)]
    static extern IntPtr FindWindow(string className, string title);
    public static void SimulateSessionChange(int assistant, bool locked) {
        // The tray subclass lives on the hidden main HWND, not the floating desk.
        var desk = FindWindow(null, "TypeOn Writing Assistant");
        IntPtr result;
        if (!Owned(desk, assistant) ||
            SendMessageTimeout(desk, 0x02B1, (IntPtr)(locked ? 7 : 8),
                (IntPtr)System.Diagnostics.Process.GetCurrentProcess().SessionId, 2, 2000, out result) == IntPtr.Zero)
            throw new InvalidOperationException("Could not deliver the simulated session message to the test desk.");
    }
    public static void Undo(int editor, IntPtr field) {
        IntPtr result;
        if (!Owned(field,editor) || !Owned(GetForegroundWindow(),editor) ||
            SendMessageTimeout(field, 0x304, IntPtr.Zero, IntPtr.Zero, 2, 1000, out result) == IntPtr.Zero ||
            result == IntPtr.Zero) throw new InvalidOperationException("Native Undo failed.");
    }
    public static bool HasSelection(int editor, IntPtr field, int start, int end) {
        // EM_GETSEL returns both offsets for this short fixture. Avoid the
        // managed TextPattern.GetSelection wrapper during a RichEdit focus change.
        IntPtr result;
        return start >= 0 && end >= start && end < 65535 && Owned(field, editor) &&
            Owned(GetForegroundWindow(), editor) &&
            SendMessageTimeout(field, 0xb0, IntPtr.Zero, IntPtr.Zero, 2, 1000, out result) != IntPtr.Zero &&
            result.ToInt64() == (start | (end << 16));
    }
    public static void Select(int editor, IntPtr field, int start, int end) {
        IntPtr result;
        if (!Owned(field,editor) || !Owned(GetForegroundWindow(),editor) ||
            SendMessageTimeout(field, 0xb1, (IntPtr)start, (IntPtr)end, 2, 1000, out result) == IntPtr.Zero)
            throw new InvalidOperationException("Could not select the fixture passage.");
    }
}
'@

function Wait-InlineResult([string]$what, [scriptblock]$probe, [int]$timeoutSeconds = 8) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    do {
        if ($assistant.HasExited -or $fixture.HasExited) { throw "Window closed while waiting for $what." }
        $result = & $probe
        if ($result) { return $result }
        Start-Sleep -Milliseconds 80
    } while ($watch.Elapsed.TotalSeconds -lt $timeoutSeconds)
    throw "Timed out waiting for $what."
}

function Find-OwnedElement($process, [string]$name, [switch]$Edit, [switch]$TextBlock) {
    $owner = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $process.Id)
    $named = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, $name)
    $kind = if ($TextBlock) { [Windows.Automation.ControlType]::Text } elseif ($Edit -or $process.Id -eq $fixture.Id) { [Windows.Automation.ControlType]::Edit } else { [Windows.Automation.ControlType]::Button }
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
    $point = New-Object InlineProbe+Point
    $point.X = $b.X+$b.Width/2
    $point.Y = $b.Y+$b.Height/2
    $hit = [InlineProbe]::WindowFromPoint($point)
    $native = [IntPtr]$button.Current.NativeWindowHandle
    if ($native -eq [IntPtr]::Zero) {
        # WinUI children share one input site. Require the exact accessible
        # button at the click point, in addition to the process/foreground checks.
        $element = [Windows.Automation.AutomationElement]::FromPoint([System.Windows.Point]::new($point.X,$point.Y))
        $hitClass = $element.Current.ClassName
        # Some Windows builds stop hit testing at the island or flyout bridge.
        # Confirm the unique button containing this physical point in that site.
        if ($hitClass -in 'Microsoft.UI.Content.DesktopChildSiteBridge','Microsoft.UI.Content.PopupWindowSiteBridge' -and
            $element.Current.ProcessId -eq $assistant.Id) {
            $condition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,
                $button.Current.ControlType)
            $atPoint = @($element.FindAll([Windows.Automation.TreeScope]::Descendants, $condition) |
                Where-Object { !$_.Current.IsOffscreen -and $_.Current.BoundingRectangle.Contains($point.X,$point.Y) })
            if ($atPoint.Count -eq 1) { $element = $atPoint[0] }
        }
        while ($element -and $element.Current.ProcessId -eq $assistant.Id -and
                ![Windows.Automation.Automation]::Compare($element,$button)) {
            $element = [Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($element)
        }
        if (!$element -or ![Windows.Automation.Automation]::Compare($element,$button)) {
            $now = $button.Current.BoundingRectangle
            throw "The WinUI action is covered. Expected $($button.Current.AutomationId) at $b, current bounds $now. Hit $hitClass."
        }
    } elseif ($native -ne $hit -and [InlineProbe]::GetAncestor($hit,2) -ne $native) {
        throw 'The target window is covered.'
    }
    [InlineProbe]::Move($fixture.Id, $assistant.Id, $hit, $point.X, $point.Y, $true)
}

function Test-LauncherDisplays($launcher, [IntPtr]$window, $field) {
    $homeDisplay = [Windows.Forms.Screen]::FromHandle($window)
    $homeDpi = [InlineProbe]::GetDpiForWindow($window)
    $otherDisplays = @([Windows.Forms.Screen]::AllScreens | Where-Object DeviceName -ne $homeDisplay.DeviceName)
    $mixed = $false
    # Revisit the home display even on one monitor, so the live geometry
    # and focus checks always run without claiming a physical DPI change.
    foreach ($display in ($otherDisplays + @($homeDisplay))) {
        $work = $display.WorkingArea
        $grabBounds = $launcher.Current.BoundingRectangle
        $grab = New-Object InlineProbe+Point
        $grab.X = $grabBounds.Left + $grabBounds.Width / 2
        $grab.Y = $grabBounds.Top + $grabBounds.Height / 2
        $destination = New-Object InlineProbe+Point
        $destination.X = $work.Right - 20
        $destination.Y = $work.Top + $work.Height / 2
        $expectedDpi = [InlineProbe]::DestinationDpi($destination)
        $scale = $expectedDpi / 96.0
        $height = [Math]::Min([double]$work.Height, [Math]::Floor(132 * $scale + 0.5))
        $width = [Math]::Min([double]$work.Width, [Math]::Floor(52 * $scale + 0.5))
        $offset = ($grab.Y - $grabBounds.Top) * ($height - 1) / ($grabBounds.Height - 1)
        [InlineProbe]::DragLauncherTo($fixture.Id, $assistant.Id, $window, $grab, $destination)
        Wait-InlineResult "launcher placement on $($display.DeviceName)" {
            $bounds = $launcher.Current.BoundingRectangle
            [InlineProbe]::GetDpiForWindow($window) -eq $expectedDpi -and $field.Current.HasKeyboardFocus -and
                [Windows.Forms.Screen]::FromHandle($window).DeviceName -eq $display.DeviceName -and
                $bounds.Right -eq $work.Right -and $bounds.Width -eq $width -and $bounds.Height -eq $height -and
                $bounds.Top -ge $work.Top -and $bounds.Bottom -le $work.Bottom -and
                [Math]::Abs($bounds.Top + $offset - $destination.Y) -le 1
        } | Out-Null
        $actualDpi = [InlineProbe]::GetDpiForWindow($window)
        if ($actualDpi -ne $homeDpi) { $mixed = $true }
        Write-Output "Passed launcher bounds, grab point and focus on $($display.DeviceName) at $actualDpi DPI."
    }
    if ($mixed) {
        Write-Output 'Passed physical mixed-DPI launcher drag and return.'
    } else {
        Write-Output 'SKIP physical mixed-DPI transition. No second scale was observed.'
    }
}

function Invoke-TestLauncher($launcher) {
    # The collapsed launcher exposes only its outside edge. UI Automation
    # reports the expanded bounds throughout the reveal animation.
    $b = $launcher.Current.BoundingRectangle
    $handle = [IntPtr]$launcher.Current.NativeWindowHandle
    $edge = New-Object InlineProbe+Point
    $edge.X = $b.Right-1
    $edge.Y = $b.Y+$b.Height/2
    $hit = [InlineProbe]::WindowFromPoint($edge)
    if ([InlineProbe]::GetAncestor($hit,2) -ne $handle) { throw 'Launcher edge is covered.' }
    [InlineProbe]::Hover($fixture.Id, $assistant.Id, $hit, $edge.X, $edge.Y)
    $reveal = @{ stable = 0; probes = 0 }
    Wait-InlineResult 'the launcher to reveal its center' {
        $rect = $launcher.Current.BoundingRectangle
        $center = New-Object InlineProbe+Point
        $center.X = $rect.X + $rect.Width/2
        $center.Y = $rect.Y + $rect.Height/2
        if ([InlineProbe]::GetAncestor([InlineProbe]::WindowFromPoint($center),2) -eq $handle) {
            $reveal.stable++
        } else {
            $reveal.stable = 0
            # A pointer move during initial layout can precede the island's
            # input handler. Recheck ownership before one more hover, never a click.
            if (++$reveal.probes -eq 6) {
                $retry = [InlineProbe]::WindowFromPoint($edge)
                if ([InlineProbe]::GetAncestor($retry,2) -ne $handle) { throw 'Launcher moved or was covered.' }
                [InlineProbe]::Hover($fixture.Id, $assistant.Id, $retry, $edge.X, $edge.Y)
            }
        }
        $reveal.stable -ge 2
    } | Out-Null
    Invoke-TestButton $launcher
}

function Find-SelectionControl([string]$id) {
    $owner = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $assistant.Id)
    $named = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    foreach ($window in [Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children, $owner)) {
        $match = $window.FindFirst([Windows.Automation.TreeScope]::Descendants, $named)
        if ($match -and $match.Current.IsEnabled -and !$match.Current.IsOffscreen) { return $match }
    }
}

function Test-TranslationWheel($picker) {
    $expand = $picker.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
    $box = $picker.Current.BoundingRectangle
    $pos = New-Object InlineProbe+Point
    $pos.X = [int]($box.Right-20)
    $pos.Y = [int]($box.Bottom-15)
    [InlineProbe]::Move($fixture.Id,$assistant.Id,[InlineProbe]::WindowFromPoint($pos),$pos.X,$pos.Y,$true)
    Start-Sleep -Milliseconds 500
    $itemType = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::ListItem)
    function VisibleLanguages {
        $picker.FindAll([Windows.Automation.TreeScope]::Descendants, $itemType) |
            Where-Object { !$_.Current.IsOffscreen -and !$_.Current.BoundingRectangle.IsEmpty }
    }
    $items = @(VisibleLanguages)
    if ($items.Count -lt 2) { throw 'Too few visible languages to scroll.' }
    $first = $items[0].Current.Name
    $moved = $false
    $point = $items[$items.Count-2].Current.BoundingRectangle
    $x = [int]($point.Left+$point.Width/2)
    $y = [int]($point.Top+$point.Height/2)
    foreach ($step in -120,-120,-120,120,120,120) {
        [InlineProbe]::ScrollPicker($fixture.Id,$assistant.Id,$x,$y,$step)
        Start-Sleep -Milliseconds 350
        if (!(Find-SelectionControl 'SelectionLanguage')) { throw 'Writing tools closed on wheel.' }
        if ($expand.Current.ExpandCollapseState -ne 'Expanded') { throw 'Language dropdown closed on wheel.' }
        $visible = @(VisibleLanguages)
        if (!$visible.Count) { throw 'Language list went blank.' }
        if ($visible[0].Current.Name -ne $first) { $moved = $true }
    }
    if (!$moved) { throw 'Wheel never scrolled the language list.' }
    # Fine-grained vertical input with sideways drift and a decaying tail.
    # This exercises wheel routing, not a physical precision touchpad.
    foreach ($direction in -1,1) {
        foreach ($tick in 1..36) {
            if ($tick % 6 -eq 0) {
                [InlineProbe]::ScrollPicker($fixture.Id,$assistant.Id,$x,$y,($direction*5),$true)
            }
            [InlineProbe]::ScrollPicker($fixture.Id,$assistant.Id,$x,$y,($direction*(37-$tick)))
            Start-Sleep -Milliseconds 12
        }
        Start-Sleep -Milliseconds 400
        if ($expand.Current.ExpandCollapseState -ne 'Expanded' -or
            (Select-String -LiteralPath $trace -SimpleMatch 'SelectionLanguageListClosed' -Quiet)) {
            throw 'Language list dismissed during fine-grained scrolling.'
        }
    }
    if (!(Select-String -LiteralPath $trace -SimpleMatch 'SelectionLanguageListOpened' -Quiet)) {
        throw 'The language list scroll viewer was not isolated.'
    }
    if ($env:TYPEON_TEST_PICKER_PAN -eq '1') {
        $rows = @(VisibleLanguages)
        $before = $rows[0].Current.Name
        $top = $rows[1].Current.BoundingRectangle
        [InlineProbe]::PanPicker($fixture.Id,$assistant.Id,$x,$y,[int]($top.Top+$top.Height/2))
        Start-Sleep -Milliseconds 600
        $rows = @(VisibleLanguages)
        if ($expand.Current.ExpandCollapseState -ne 'Expanded' -or !$rows.Count -or $before -eq $rows[0].Current.Name -or
            (Select-String -LiteralPath $trace -SimpleMatch 'SelectionLanguageListClosed' -Quiet)) {
            throw 'Touch pan did not move the list while keeping it open.'
        }
        Write-Output 'Passed synthetic touch pan inside language list.'
    }
    $expand.Collapse()
    Start-Sleep -Milliseconds 500
    if ($expand.Current.ExpandCollapseState -ne 'Collapsed' -or !(Find-SelectionControl 'SelectionLanguage')) {
        throw 'Collapsing the language list closed the popup.'
    }
    if (Select-String -LiteralPath $trace -SimpleMatch 'SelectionLanguageSelected' -Quiet) { throw 'Browsing the list triggered translation.' }
    [InlineProbe]::ScrollPicker($fixture.Id,$assistant.Id,$pos.X,$pos.Y,-120)
    Start-Sleep -Milliseconds 500
    if (!(Find-SelectionControl 'SelectionLanguage')) { throw 'Writing tools closed on wheel over closed selector.' }
    if (Select-String -LiteralPath $trace -SimpleMatch 'SelectionLanguageSelected' -Quiet) { throw 'Wheel input triggered translation.' }
    $expand.Expand()
    Start-Sleep -Milliseconds 400
    foreach ($attempt in 1..20) {
        $rows = @(VisibleLanguages)
        if (@($rows | ForEach-Object { $_.Current.Name }) -contains 'Korean') { break }
        if (!$rows.Count) { throw 'Missing language choices.' }
        # A reopened picker can retain the offset from the inertial pan.
        $delta = if ($rows[0].Current.Name -gt 'Korean') { 120 } else { -120 }
        $target = $rows[[int][math]::Floor($rows.Count/2)].Current.BoundingRectangle
        [InlineProbe]::ScrollPicker($fixture.Id,$assistant.Id,[int]($target.Left+30),[int]($target.Top+$target.Height/2),$delta)
        Start-Sleep -Milliseconds 220
    }
    $choice = Wait-InlineResult 'Korean after reopening' {
        $picker.FindFirst([Windows.Automation.TreeScope]::Descendants,
            [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, 'Korean'))
    }
    if ($env:TYPEON_TEST_PICKER_CLICK -eq '1') {
        $bounds = $choice.Current.BoundingRectangle
        if ($choice.Current.IsOffscreen -or $bounds.IsEmpty) { throw 'Korean is not visible for selection.' }
        $point = New-Object InlineProbe+Point
        $point.X = [int]($bounds.Left+$bounds.Width/2)
        $point.Y = [int]($bounds.Top+$bounds.Height/2)
        $front = [Windows.Automation.AutomationElement]::FromHandle([InlineProbe]::GetForegroundWindow()).Current.ProcessId
        if ($front -notin $assistant.Id,$fixture.Id) { throw 'Test picker lost focus.' }
        [InlineProbe]::Move($front,$assistant.Id,[InlineProbe]::WindowFromPoint($point),$point.X,$point.Y,$true)
        Wait-InlineResult 'language list dismissed on click' { $expand.Current.ExpandCollapseState -eq 'Collapsed' } | Out-Null
        Write-Output 'Passed clicking Korean after scrolling.'
    } else {
        $choice.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        $expand.Collapse()
    }
    Wait-InlineResult 'completed simulated Korean preview' {
        if ((Select-String -LiteralPath $trace -SimpleMatch 'SelectionTranslatePreviewReady' -Quiet) -and
            (Find-OwnedElement $assistant 'Model used Local translation fixture' -TextBlock)) {
            Find-OwnedElement $assistant 'Suggested text' -Edit
        }
    } | Out-Null
    $expected = [regex]::Unescape('\uAE08\uC694\uC77C \uC804\uAE4C\uC9C0 12\uAC1C\uB97C \uBC30\uC1A1\uD574 \uC8FC\uC138\uC694.')
    $expand.Expand()
    Start-Sleep -Milliseconds 450
    $rows = @(VisibleLanguages)
    if ($rows.Count -lt 2) { throw 'Language picker did not reopen over the preview.' }
    $target = $rows[1].Current.BoundingRectangle
    foreach ($delta in 120,-120) {
        [InlineProbe]::ScrollPicker($fixture.Id,$assistant.Id,[int]($target.Left+25),[int]($target.Top+$target.Height/2),$delta)
        Start-Sleep -Milliseconds 300
        if ($expand.Current.ExpandCollapseState -ne 'Expanded') { throw 'Picker closed while browsing after translation.' }
    }
    $expand.Collapse()
    Start-Sleep -Milliseconds 350
    $answer = Find-OwnedElement $assistant 'Suggested text' -Edit
    if (!$answer -or $answer.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -cne $expected) {
        throw 'Scrolling lost or changed the translation.'
    }
    if (@(Select-String -LiteralPath $trace -SimpleMatch 'SelectionTranslateRequested').Count -ne 1) { throw 'Duplicate translation.' }
}

function Wait-SelectionMenuButton([string]$label) {
    # The flyout publishes automation children before the slide-in finishes.
    # Wait for stable bounds before the normal ownership and hit-test checks.
    Wait-InlineResult "settled $label menu item" {
        $item = Find-OwnedElement $assistant $label
        if ($item) {
            $bounds = $item.Current.BoundingRectangle
            Start-Sleep -Milliseconds 120
            if (!$bounds.IsEmpty -and $item.Current.BoundingRectangle -eq $bounds) { $item }
        }
    }
}

function Invoke-SelectionOption([string]$name) {
    $more = Wait-InlineResult 'selection toolbar' { Find-OwnedElement $assistant 'More' }
    $button = Find-OwnedElement $assistant $name
    if (!$button) {
        Invoke-TestButton $more
        # The reopened flyout resets its scroll offset after presenting.
        Start-Sleep -Milliseconds 450
        $button = Wait-SelectionMenuButton $name
    }
    Invoke-TestButton $button
}

function Invoke-LocalSelectionAction([ValidateSet('Improve','Proofread','Shorten')][string]$action) {
    $help = switch ($action) {
        'Improve' { 'Preview corrections and clarity suggestions on this device.' }
        'Proofread' { 'Check spelling, grammar and punctuation on this device.' }
        'Shorten' { 'Preview shorter wording on this device.' }
    }
    $more = Wait-InlineResult 'selection menu' { Find-OwnedElement $assistant 'More' }
    $button = Find-OwnedElement $assistant $action
    if (!$button) {
        Invoke-TestButton $more
        $button = Wait-SelectionMenuButton $action
    }
    if ($button.Current.HelpText -cne $help) { throw "The $action tab did not confirm offline mode." }
    Invoke-TestButton $button
}

function Invoke-PanelButton([string]$name) {
    $button = Wait-InlineResult $name { Find-OwnedElement $assistant $name }
    $button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
}
