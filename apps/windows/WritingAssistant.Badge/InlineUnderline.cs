using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using WritingAssistant.Focus;
using static WritingAssistant.Badge.OverlayNative;

namespace WritingAssistant.Badge;

public sealed record UnderlineEvent(string Kind, FieldIdentity Field, long Revision, Rectangle[] Segments);
public readonly record struct UnderlineClick(FieldIdentity Field, long Revision, UnderlineSpan Span, Rectangle Anchor, bool IsDocument = false);

// Owned by the WinUI dispatcher. The overlay never takes focus or intercepts editor input.
public sealed partial class InlineUnderline : IDisposable
{
    private const string ClassName = "TypeOn.InlineUnderline";
    private const uint TransparentColor = 0x00ff00ff;
    private const uint SpellingInk = 0x00493ee6;
    private const uint GrammarInk = 0x00d87628;
    private const uint ClarityInk = 0x00cc4591;
    private const uint NoActivate = 0x0010;
    private const uint OverlayTimer = 1;
    private const uint CheckInterval = 40;
    private readonly Action<UnderlineEvent>? trace;
    private readonly nint instance = GetModuleHandle(null);
    private readonly WindowProcedure procedure;
    private readonly nint hwnd;
    private UnderlineGeometry? frame;
    private UnderlineGeometry? visible;
    private UnderlineRectangle[] segments = [];
    private readonly List<Rectangle> displayBounds = [];
    private readonly List<Rectangle> hoverDisplays = [];
    private int hoverHostTop;
    private readonly List<UnderlineRectangle> clipped = [];
    private readonly MonitorProcedure collectMonitor;
    private Rectangle extent;
    private long measuredAt;
    private bool reportPaint;
    private bool pendingClear;
    private Func<FieldIdentity, nint, bool>? keepFrame;
    private bool disposed;

    public InlineUnderline(Action<UnderlineEvent>? trace = null, Action<UnderlineClick>? hovered = null,
        Func<FieldIdentity, nint, bool>? beginNotepadHover = null)
    {
        this.trace = trace;
        onHover = hovered;
        this.beginNotepadHover = beginNotepadHover;
        procedure = ProcessMessage;
        collectMonitor = CollectMonitor;
        var windowClass = new WindowClass
        {
            Instance = instance, Name = ClassName, Procedure = Marshal.GetFunctionPointerForDelegate(procedure),
        };
        if (RegisterClass(ref windowClass) == 0)
            throw new Win32Exception();

        const uint extended = 0x00080000 | 0x00000020 | 0x08000000 | 0x00000080 | 0x00000008;
        hwnd = CreateWindowEx(extended, ClassName, "TypeOn Inline Underline", 0x80000000,
            0, 0, 1, 1, 0, 0, instance, 0);
        if (hwnd == 0 || !SetLayeredWindowAttributes(hwnd, TransparentColor, byte.MaxValue, ColorKeyAndAlpha))
        {
            int error = Marshal.GetLastWin32Error();
            if (hwnd != 0)
                DestroyWindow(hwnd);
            UnregisterClass(ClassName, instance);
            throw new Win32Exception(error);
        }
    }

    public void KeepFrameWhile(Func<FieldIdentity, nint, bool> keep) => keepFrame = keep;

    public void Update(UnderlineGeometry? geometry, bool mayKeepFrame = false)
    {
        if (disposed)
            return;
        if (geometry is null)
        {
            if (mayKeepFrame && CanKeepFrame())
            {
                if (!pendingClear && visible is { } retained)
                    trace?.Invoke(new("UnderlineRetained", retained.Field, retained.Revision, []));
                pendingClear = true;
                return;
            }
            frame = null;
            ResetScroll();
            Hide();
            KillTimer(hwnd, OverlayTimer);
            return;
        }

        pendingClear = false;
        if (frame is null)
            SetTimer(hwnd, OverlayTimer, CheckInterval, 0);
        else if (frame.Field != geometry.Field || frame.NativeWindow != geometry.NativeWindow)
        {
            ResetScroll();
            Hide();
        }
        bool viewportMoved = frame is { } previous && ViewportMoved(previous, geometry);
        frame = geometry;
        measuredAt = Stopwatch.GetTimestamp();
        ObserveScroll(geometry, viewportMoved);
        if (lastScroll is { } motion)
        {
            long sampledAt = geometry.MeasuredAt == 0 ? measuredAt : geometry.MeasuredAt;
            if (sampledAt <= motion || Stopwatch.GetElapsedTime(motion) < ScrollSettleDelay)
                return;
            lastScroll = null;
            StartFade(geometry);
        }
        Render(geometry);
    }

    public UnderlineClick? AtCaret(UnderlineGeometry geometry)
    {
        if (visible?.Field != geometry.Field || visible.Revision != geometry.Revision || visible.IsDocument != geometry.IsDocument ||
            geometry.CaretOffset is not int offset || UnderlineLayout.AtCaret(UnderlineLayout.Unambiguous(segments), offset) is not { } match)
            return null;
        return new(geometry.Field, geometry.Revision, match.Span, match.Bounds, geometry.IsDocument);
    }

    private bool CollectMonitor(nint monitor, nint dc, ref NativeRect bounds, nint state)
    {
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        if (GetMonitorInfo(monitor, ref info))
            displayBounds.Add(info.Work.ToRectangle());
        return true;
    }

    private void Render(UnderlineGeometry geometry)
    {
        nint host = geometry.Field.Window.Handle;
        if (geometry.TextRects.Length == 0 || !CanShowFor(geometry) || !GetClientRect(host, out NativeRect client))
        {
            if (!CanKeepFrame()) Hide();
            return;
        }

        var origin = new Point(client.Left, client.Top);
        if (!ClientToScreen(host, ref origin))
        {
            Hide();
            return;
        }
        hostOrigin = origin;

        // Recheck monitor bounds and occlusion on every refresh, but only
        // materialize a new paint array when the displayed marks change.
        displayBounds.Clear();
        EnumDisplayMonitors(0, 0, collectMonitor, 0);
        var hostBounds = new Rectangle(origin.X, origin.Y, client.Right - client.Left, client.Bottom - client.Top);
        UnderlineRectangle[] next;
        try
        {
            UnderlineLayout.ClipInto(geometry.TextRects, geometry.FieldBounds, hostBounds, displayBounds, clipped);
            int count = 0;
            for (int i = 0; i < clipped.Count; i++)
            {
                var segment = clipped[i];
                if (IsOwnedByHost(segment.Bounds, host))
                    clipped[count++] = segment;
            }
            if (count == 0)
            {
                if (!CanKeepFrame()) Hide();
                return;
            }
            var marks = CollectionsMarshal.AsSpan(clipped)[..count];
            if (visible?.Field == geometry.Field && visible.IsDocument == geometry.IsDocument &&
                visible.FieldBounds == geometry.FieldBounds && marks.SequenceEqual(segments) &&
                hoverHostTop == hostBounds.Top && CollectionsMarshal.AsSpan(displayBounds).SequenceEqual(CollectionsMarshal.AsSpan(hoverDisplays)) &&
                visible.TextRects.AsSpan().SequenceEqual(geometry.TextRects))
            {
                visible = geometry;
                return;
            }
            next = marks.ToArray();
        }
        finally
        {
            // Underline spans contain editor strings. Keep only empty capacity.
            clipped.Clear();
        }

        extent = next.Select(segment => segment.Bounds).Aggregate(Rectangle.Union);
        segments = next;
        string kind = visible is null ? "UnderlineShown" : "UnderlineMoved";
        uint flags = NoActivate | 0x0040 | (visible is null ? 0u : 0x0004); // SHOWWINDOW; keep z-order on refresh
        visible = geometry;
        if (SetWindowPos(hwnd, -1, extent.X, extent.Y, extent.Width, extent.Height, flags))
        {
            reportPaint = trace is not null;
            InvalidateRect(hwnd, 0, false);
            hits = UnderlineLayout.HoverAreas(next, geometry, hostBounds, displayBounds);
            hoverHostTop = hostBounds.Top;
            hoverDisplays.Clear();
            hoverDisplays.AddRange(displayBounds);
            trace?.Invoke(new(kind, geometry.Field, geometry.Revision, next.Select(segment => segment.Bounds).ToArray()));
        }
        else
            Hide();
    }

    private static bool IsForeground(nint host) => GetForegroundWindow() == host && IsWindowVisible(host) && !IsIconic(host);

    private static bool CanShowFor(UnderlineGeometry geometry)
    {
        nint host = geometry.Field.Window.Handle;
        if (IsForeground(host))
            return true;
        // Keep the last verified marks behind the owned card during a focus handoff. Hit-testing
        // still requires the editor itself to be foreground, and unavailable ranges still expire.
        nint foreground = GetForegroundWindow();
        return geometry.IsDocument && IsWindowVisible(host) && !IsIconic(host) &&
            GetWindowThreadProcessId(foreground, out int processId) != 0 && processId == Environment.ProcessId &&
            GetAncestor(foreground, 3) == host;
    }

    private static bool IsOwnedByHost(Rectangle segment, nint host)
    {
        int y = segment.Top + segment.Height / 2;
        return HitsHost(segment.Left) && HitsHost(segment.Left + segment.Width / 2) && HitsHost(segment.Right - 1);

        bool HitsHost(int x)
        {
            nint hit = WindowFromPoint(new(x, y));
            if (hit == 0)
                return false;
            nint root = GetAncestor(hit, 2);
            if (root == host)
                return true;
            GetWindowThreadProcessId(root, out int processId);
            return processId == Environment.ProcessId && GetAncestor(root, 3) == host;
        }
    }

    private bool CanKeepFrame()
    {
        nint foreground = GetForegroundWindow();
        if (visible is not { IsDocument: true } previous || keepFrame?.Invoke(previous.Field, foreground) != true)
            return false;
        nint host = previous.Field.Window.Handle;
        return IsWindowVisible(host) && !IsIconic(host) && (foreground == host || foreground == 0 ||
            GetWindowThreadProcessId(foreground, out int processId) != 0 && processId == Environment.ProcessId);
    }

    private void Hide()
    {
        if (visible is not { } previous)
        {
            FinishFade();
            return;
        }
        visible = null;
        pendingClear = false;
        segments = [];
        hits = [];
        hoverTarget = null;
        SetWindowPos(hwnd, 0, 0, 0, 0, 0, NoActivate | 0x0080 | 0x0007);
        FinishFade();
        trace?.Invoke(new("UnderlineHidden", previous.Field, previous.Revision, []));
    }

    private nint ProcessMessage(nint window, uint message, nuint wparam, nint lparam)
    {
        switch (message)
        {
            case 0x0084: return -1; // WM_NCHITTEST / HTTRANSPARENT
            case 0x0021: return 3; // WM_MOUSEACTIVATE / MA_NOACTIVATE
            case 0x0014: return 1; // WM_ERASEBKGND
            case 0x000f: // WM_PAINT
                Paint(window);
                return 0;
            case 0x0015: // WM_SYSCOLORCHANGE
            case 0x001a: // WM_SETTINGCHANGE
            case 0x031a: // WM_THEMECHANGED
                if (visible is not null)
                    InvalidateRect(window, 0, false);
                break;
            case 0x0113: // WM_TIMER
                CheckOverlay();
                return 0;
        }
        return DefWindowProc(window, message, wparam, lparam);
    }

    private void CheckOverlay()
    {
        if (frame is not { } latest)
            return;
        if ((pendingClear || !CanShowFor(latest)) && !CanKeepFrame())
        {
            Update(null);
            return;
        }

        ObserveScroll(latest);
        if (Stopwatch.GetElapsedTime(measuredAt).TotalMilliseconds > 500 && !CanKeepFrame())
        {
            // Measurements can lag during a scroll. Remove the stale paint but retain the scroll position.
            if (visible is { } expired)
                trace?.Invoke(new("UnderlineExpired", expired.Field, expired.Revision, []));
            Hide();
            return;
        }

        AdvanceFade();
        if (fadeStarted is null)
            CheckHover();
    }

    private void Paint(nint window)
    {
        nint dc = BeginPaint(window, out PaintStruct paint);
        nint background = CreateSolidBrush(TransparentColor);
        try
        {
            if (dc == 0 || background == 0 || !GetClientRect(window, out NativeRect bounds))
                return;
            FillRect(dc, ref bounds, background);
            bool highContrast = IsHighContrast();
            foreach (var segment in segments)
            {
                uint ink = highContrast ? GetSysColor(8) : segment.Span.IsWritingSuggestion ? ClarityInk :
                    segment.Span.Category == "grammar" ? GrammarInk : SpellingInk;
                DrawMark(dc, segment.Bounds, ink == TransparentColor ? SpellingInk : ink,
                    Math.Min(segment.Bounds.Height, Math.Max(4, (segment.Bounds.Height * 3 + 3) / 4)),
                    segment.Span.Category == "grammar");
            }
        }
        finally
        {
            if (background != 0)
                DeleteObject(background);
            EndPaint(window, ref paint);
        }
        if (reportPaint && visible is { } geometry)
        {
            reportPaint = false;
            trace?.Invoke(new("UnderlinePainted", geometry.Field, geometry.Revision, segments.Select(segment => segment.Bounds).ToArray()));
        }
    }

    private void DrawMark(nint dc, Rectangle segment, uint color, int width, bool straight)
    {
        nint pen = CreatePen(0, width, color);
        if (pen == 0)
            return;
        int left = segment.X - extent.X;
        int top = segment.Y - extent.Y;
        int saved = SaveDC(dc);
        try
        {
            if (saved == 0)
                return;
            // A thicker pen must stay inside the measured and clipped strip.
            IntersectClipRect(dc, left, top, left + segment.Width, top + segment.Height);
            SelectObject(dc, pen);
            int y = top + (straight ? segment.Height / 2 : width / 2);
            int step = Math.Max(3, segment.Height + 1);
            int amplitude = Math.Max(1, segment.Height - width);
            MoveToEx(dc, left, y, 0);
            if (!straight)
                for (int x = step; x < segment.Width; x += step)
                    LineTo(dc, left + x, y + (x / step % 2) * amplitude);
            LineTo(dc, left + segment.Width, y);
        }
        finally
        {
            if (saved != 0)
                RestoreDC(dc, saved);
            DeleteObject(pen);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HighContrast
    {
        public uint Size;
        public uint Flags;
        public nint Scheme;
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint size, ref HighContrast value, uint flags);

    [DllImport("user32.dll")]
    private static extern uint GetSysColor(int index);

    public void Dispose()
    {
        if (disposed)
            return;
        Update(null);
        disposed = true;
        DestroyWindow(hwnd);
        UnregisterClass(ClassName, instance);
        GC.KeepAlive(procedure);
    }
}
