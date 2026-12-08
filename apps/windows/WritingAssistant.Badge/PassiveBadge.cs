using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using WritingAssistant.Focus;
using static WritingAssistant.Badge.OverlayNative;

namespace WritingAssistant.Badge;

public sealed record BadgeEvent(string Kind, FocusedTarget Target, Rectangle Bounds, BadgeCorner Corner);

// Owned by the WinUI dispatcher thread. It has no keyboard controls or activating window calls.
public sealed partial class PassiveBadge : IDisposable
{
    private const string WindowClassName = "TypeOn.PassiveBadge";
    private const uint WsPopup = 0x80000000;
    private const uint WsExTopmost = 0x00000008;
    private const uint WsExToolWindow = 0x00000080;
    private const uint WsExNoActivate = 0x08000000;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private const uint SwpHideWindow = 0x0080;
    private const uint SwpNoMoveSizeOrZOrder = 0x0007;
    private const uint RootWindow = 2;
    private const int Highlight = 13;
    private const int HighlightText = 14;

    private readonly BadgeAnchors anchors;
    private readonly Action<BadgeEvent>? trace;
    private readonly Action<FocusedTarget>? openReview;
    private readonly WindowProcedure procedure;
    private readonly nint instance = GetModuleHandle(null);
    private readonly nint hwnd;
    private FocusedTarget? target;
    private Presentation? presented;
    private (FieldIdentity Field, int Count, bool HasTone, bool DocumentTotal)? analysis;
    private double edgePosition = 0.5;
    private Point? pressOrigin;
    private Point dragOffset;
    private bool dragging;
    private bool disposed;

    public bool AtEdge { get; private set; }
    public Rectangle? EdgeBounds => presented is { AtEdge: true } tab ? tab.Bounds : null;

    public PassiveBadge(string anchorPath, Action<BadgeEvent>? trace = null, Action<FocusedTarget>? openReview = null)
    {
        anchors = new(anchorPath);
        this.trace = trace;
        this.openReview = openReview;
        procedure = ProcessMessage;
        var windowClass = new WindowClass
        {
            Instance = instance,
            Name = WindowClassName,
            Procedure = Marshal.GetFunctionPointerForDelegate(procedure),
            Cursor = LoadCursor(0, 32512), // IDC_ARROW
        };

        if (RegisterClass(ref windowClass) == 0)
            throw new Win32Exception();

        hwnd = CreateWindowEx(WsExTopmost | WsExNoActivate | WsExToolWindow, WindowClassName, "TypeOn Badge",
            WsPopup, 0, 0, 1, 1, 0, 0, instance, 0);
        if (hwnd == 0)
        {
            int error = Marshal.GetLastWin32Error();
            UnregisterClass(WindowClassName, instance);
            throw new Win32Exception(error);
        }
    }

    public void Update(FocusedTarget? focused)
    {
        if (disposed)
            return;

        if (target?.Field != focused?.Field)
            pressOrigin = null;
        bool timerNeeded = target is null && focused is not null;
        target = focused;
        if (target is null)
        {
            KillTimer(hwnd, 1);
            Hide();
            return;
        }

        if (timerNeeded)
            SetTimer(hwnd, 1, 35, 0);
        Refresh();
    }

    public BadgeCorner GetCorner(string executable) => anchors.Get(executable);

    public void SetAtEdge(bool enabled)
    {
        if (AtEdge == enabled)
            return;

        AtEdge = enabled;
        pressOrigin = null;
        Hide();
        Refresh();
    }

    public void SetAnalysis(FieldIdentity? field, int count = 0, bool hasTone = false, bool documentTotal = false)
    {
        bool wasVisible = ShowsTone;
        bool resize = documentTotal || analysis is { DocumentTotal: true };
        analysis = field is { } identity ? (identity, count, hasTone, documentTotal) : null;
        if (resize) Refresh();
        InvalidateRect(hwnd, 0, false);
        if (wasVisible != ShowsTone && presented is { } visible)
            trace?.Invoke(new(ShowsTone ? "ToneIndicatorShown" : "ToneIndicatorHidden", visible.Target, visible.Bounds, visible.Corner));
    }

    private bool ShowsTone => analysis is { HasTone: true } current && current.Field == target?.Field;

    private string? VisibleCount => analysis is { } current && current.Field == target?.Field
        ? !current.DocumentTotal && current.Count > 9 ? "9+" : current.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)
        : null;

    public bool SetCorner(string executable, BadgeCorner corner)
    {
        bool saved = anchors.Save(executable, corner);
        Refresh();
        return saved;
    }

    private void Refresh(bool releasedOnBadge = false)
    {
        if (target is not { } active || GetLayout(active) is not { } layout)
        {
            Hide();
            return;
        }

        BadgeCorner corner = anchors.Get(active.Executable);
        Rectangle? position = AtEdge ? BadgePlacement.PlaceAtEdge(layout.WorkArea, layout.Size, edgePosition) :
            BadgePlacement.Place(layout.Field, layout.WorkArea, layout.Size, layout.Gap, corner);
        if (position is not { } bounds || !IsVisibleCorner(active, layout.Field, bounds))
        {
            Hide();
            return;
        }

        if (pressOrigin is { } origin && GetPhysicalCursorPos(out Point cursor))
        {
            int threshold = Math.Max(4, layout.Gap);
            dragging |= Math.Abs(cursor.X - origin.X) >= threshold || Math.Abs(cursor.Y - origin.Y) >= threshold;
            if (!dragging && releasedOnBadge)
            {
                pressOrigin = null;
                if (bounds.Contains(cursor))
                    openReview?.Invoke(active);
            }
            else if (dragging)
            {
                int x = AtEdge ? bounds.X : cursor.X - dragOffset.X;
                var moved = BadgePlacement.Clamp(new(x, cursor.Y - dragOffset.Y, bounds.Width, bounds.Height),
                    layout.WorkArea);
                if (!releasedOnBadge && (GetAsyncKeyState(1) & 0x8000) != 0)
                {
                    Show(active, moved, corner);
                    return;
                }

                pressOrigin = null;
                if (AtEdge)
                {
                    edgePosition = BadgePlacement.EdgePosition(layout.WorkArea, bounds.Height, moved.Top);
                    bounds = moved;
                    trace?.Invoke(new("EdgeTabPositionChanged", active, bounds, corner));
                }
                else
                {
                    BadgeCorner chosen = BadgePlacement.ClosestCorner(layout.Field, layout.WorkArea, moved, layout.Gap, corner);
                    if (chosen != corner)
                    {
                        bool saved = anchors.Save(active.Executable, chosen);
                        trace?.Invoke(new(saved ? "AnchorSaved" : "AnchorSaveFailed", active, moved, chosen));
                        corner = anchors.Get(active.Executable);
                        bounds = BadgePlacement.Place(layout.Field, layout.WorkArea, layout.Size, layout.Gap, corner) ?? bounds;
                    }
                }
            }
        }

        Show(active, bounds, corner);
    }

    private Layout? GetLayout(FocusedTarget active)
    {
        nint host = active.Field.Window.Handle;
        if (GetForegroundWindow() != host || !IsWindowVisible(host) || IsIconic(host) ||
            !GetClientRect(host, out NativeRect client))
            return null;

        var origin = new Point(client.Left, client.Top);
        if (!ClientToScreen(host, ref origin))
            return null;

        var hostBounds = new Rectangle(origin.X, origin.Y, client.Right - client.Left, client.Bottom - client.Top);
        Rectangle field = Rectangle.Intersect(active.Bounds, hostBounds);
        if (field.Width <= 0 || field.Height <= 0)
            return null;

        var monitorBounds = new NativeRect(field);
        nint monitor = MonitorFromRect(ref monitorBounds, 0);
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        if (monitor == 0 || !GetMonitorInfo(monitor, ref info))
            return null;

        Rectangle work = info.Work.ToRectangle();
        field = Rectangle.Intersect(field, work);
        uint dpi = GetDpiForWindow(host);
        int Scale(int dip) => Math.Max(1, (int)((dip * (dpi == 0 ? 96 : dpi) + 48) / 96));
        int digits = analysis is { DocumentTotal: true } ? VisibleCount?.Length ?? 1 : 1;
        Size size = AtEdge ? new(Scale(Math.Max(27, 12 + digits * 8)), Scale(54)) :
            new(Scale(35 + (digits - 1) * 8), Scale(23));
        return new(field, work, size, Scale(5));
    }

    private bool IsVisibleCorner(FocusedTarget active, Rectangle field, Rectangle badge)
    {
        nint host = active.Field.Window.Handle;
        int x = Math.Clamp(badge.Left + badge.Width / 2, field.Left, field.Right - 1);
        int y = Math.Clamp(badge.Top + badge.Height / 2, field.Top, field.Bottom - 1);
        nint hit = WindowFromPoint(new(x, y));
        return hit == hwnd || (hit != 0 && GetAncestor(hit, RootWindow) == host);
    }

    private void Show(FocusedTarget active, Rectangle bounds, BadgeCorner corner)
    {
        if (presented is { } old && old.Target.Field == active.Field && old.Bounds == bounds && old.Corner == corner)
            return;

        if (GetForegroundWindow() != active.Field.Window.Handle)
        {
            Hide();
            return;
        }

        if (presented?.Bounds.Size != bounds.Size)
        {
            int radius = Math.Min(bounds.Width, bounds.Height) / (AtEdge ? 2 : 1);
            nint region = CreateRoundRectRgn(0, 0, bounds.Width + 1, bounds.Height + 1, radius, radius);
            if (region != 0 && SetWindowRgn(hwnd, region, true) == 0)
                DeleteObject(region);
        }

        if (!SetWindowPos(hwnd, -1, bounds.X, bounds.Y, bounds.Width, bounds.Height, SwpNoActivate | SwpShowWindow))
        {
            Hide();
            return;
        }

        string kind = (AtEdge ? "EdgeTab" : "Badge") + (presented is null ? "Shown" : "Moved");
        presented = new(active, bounds, corner, AtEdge);
        InvalidateRect(hwnd, 0, false);
        trace?.Invoke(new(kind, active, bounds, corner));
    }

    private void Hide()
    {
        pressOrigin = null;
        if (presented is not { } old)
            return;

        SetWindowPos(hwnd, 0, 0, 0, 0, 0, SwpNoActivate | SwpHideWindow | SwpNoMoveSizeOrZOrder);
        presented = null;
        trace?.Invoke(new(old.AtEdge ? "EdgeTabHidden" : "BadgeHidden", old.Target, old.Bounds, old.Corner));
    }

    private nint ProcessMessage(nint window, uint message, nuint wparam, nint lparam)
    {
        switch (message)
        {
            case 0x0021: // WM_MOUSEACTIVATE
                return 3; // MA_NOACTIVATE, while preserving the pointer message.
            case 0x0014: // WM_ERASEBKGND
                return 1;
            case 0x000f: // WM_PAINT
                Paint(window);
                return 0;
            case 0x0015: // WM_SYSCOLORCHANGE
            case 0x001a: // WM_SETTINGCHANGE
            case 0x031a: // WM_THEMECHANGED
                if (presented is not null)
                    InvalidateRect(window, 0, false);
                break;
            case 0x0201: // WM_LBUTTONDOWN
                if (presented is { } visible && GetPhysicalCursorPos(out Point cursor))
                {
                    pressOrigin = cursor;
                    dragging = false;
                    dragOffset = new(cursor.X - visible.Bounds.X, cursor.Y - visible.Bounds.Y);
                }
                return 0;
            case 0x0202: // WM_LBUTTONUP
                Refresh(releasedOnBadge: true);
                return 0;
            case 0x0205: // WM_RBUTTONUP
                if (presented is { } menuTarget)
                    openReview?.Invoke(menuTarget.Target);
                return 0;
            case 0x0113: // WM_TIMER
                Refresh();
                return 0;
        }
        return DefWindowProc(window, message, wparam, lparam);
    }

    private void Paint(nint window)
    {
        nint dc = BeginPaint(window, out PaintStruct paint);
        try
        {
            if (dc == 0 || !GetClientRect(window, out NativeRect area))
                return;

            FillRect(dc, ref area, GetSysColorBrush(Highlight));
            nint ink = GetSysColorBrush(HighlightText);
            int iconWidth = Math.Min(area.Right, area.Bottom * 35 / 23);
            int unit = Math.Max(1, (AtEdge ? Math.Min(area.Bottom / 2, area.Right) : area.Bottom) / 12);
            int x = AtEdge ? area.Right / 2 : iconWidth * 3 / 10;
            int y = (AtEdge ? area.Bottom / 4 : area.Bottom / 2) - 3 * unit;
            if (ShowsTone)
            {
                // Three bars form an indicator independent of color or the suggestion count.
                Fill(x - 3 * unit, y + 2 * unit, 2 * unit, 4 * unit);
                Fill(x, y, 2 * unit, 8 * unit);
                Fill(x + 3 * unit, y + 2 * unit, 2 * unit, 4 * unit);
            }
            else
            {
                Fill(x - 3 * unit, y, 7 * unit, 2 * unit);
                Fill(x, y + unit, 2 * unit, 6 * unit);
            }

            if (VisibleCount is { } count)
            {
                var label = new NativeRect(AtEdge ? new Rectangle(0, area.Bottom / 2, area.Right, area.Bottom / 2 - unit) :
                    new Rectangle(iconWidth / 2, 0, area.Right - iconWidth / 2 - unit, area.Bottom));
                nint font = CreateFont(-Math.Min(iconWidth / 3, area.Bottom / 2), 0, 0, 0, 600,
                    0, 0, 0, 1, 0, 0, 0, 0, "Segoe UI");
                nint old = font == 0 ? 0 : SelectObject(dc, font);
                SetTextColor(dc, GetSysColor(HighlightText));
                SetBkMode(dc, 1); // TRANSPARENT
                DrawText(dc, count, count.Length, ref label, 0x25); // CENTER | VCENTER | SINGLELINE
                if (old != 0)
                    SelectObject(dc, old);
                if (font != 0)
                    DeleteObject(font);
            }
            else
            {
                int gripX = AtEdge ? x : area.Right * 3 / 4;
                int gripY = AtEdge ? area.Bottom * 3 / 5 : y;
                for (int row = 0; row < 3; row++)
                {
                    Fill(gripX - unit, gripY + row * 3 * unit, unit, unit);
                    Fill(gripX + unit, gripY + row * 3 * unit, unit, unit);
                }
            }

            void Fill(int left, int top, int width, int height)
            {
                var part = new NativeRect(new Rectangle(left, top, width, height));
                FillRect(dc, ref part, ink);
            }
        }
        finally { EndPaint(window, ref paint); }
    }

    public void Dispose()
    {
        if (disposed)
            return;

        Update(null);
        disposed = true;
        DestroyWindow(hwnd);
        UnregisterClass(WindowClassName, instance);
        GC.KeepAlive(procedure);
    }

    private sealed record Presentation(FocusedTarget Target, Rectangle Bounds, BadgeCorner Corner, bool AtEdge);
    private readonly record struct Layout(Rectangle Field, Rectangle WorkArea, Size Size, int Gap);
}
