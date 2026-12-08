using System.Drawing;
using System.Runtime.InteropServices;

namespace WritingAssistant.Badge;

internal static class OverlayNative
{
    internal delegate nint WindowProcedure(nint window, uint message, nuint wparam, nint lparam);
    internal delegate bool MonitorProcedure(nint monitor, nint dc, ref NativeRect bounds, nint state);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct WindowClass
    {
        public uint Style;
        public nint Procedure;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background;
        public string? Menu;
        public string Name;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeRect
    {
        public int Left, Top, Right, Bottom;

        public NativeRect(Rectangle rectangle) => (Left, Top, Right, Bottom) =
            (rectangle.Left, rectangle.Top, rectangle.Right, rectangle.Bottom);

        public readonly Rectangle ToRectangle() => Rectangle.FromLTRB(Left, Top, Right, Bottom);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MonitorInfo
    {
        public uint Size;
        public NativeRect Monitor, Work;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PaintStruct
    {
        public nint Dc;
        public int Erase;
        public NativeRect Paint;
        public int Restore, IncrementalUpdate;
        private int reserved0, reserved1, reserved2, reserved3, reserved4, reserved5, reserved6, reserved7;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    internal static extern nint GetModuleHandle(string? name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern ushort RegisterClass(ref WindowClass windowClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern bool UnregisterClass(string name, nint instance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern nint CreateWindowEx(uint extendedStyle, string className, string title, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint creation);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern nint LoadCursor(nint instance, nint resource);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern nint DefWindowProc(nint window, uint message, nuint wparam, nint lparam);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool DestroyWindow(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern nuint SetTimer(nint window, nuint id, uint milliseconds, nint callback);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool KillTimer(nint window, nuint id);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern nint GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool IsIconic(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool GetClientRect(nint window, out NativeRect rectangle);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool ClientToScreen(nint window, ref Point point);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern nint MonitorFromRect(ref NativeRect rectangle, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern uint GetDpiForWindow(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern nint WindowFromPoint(Point point);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern nint GetAncestor(nint window, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern uint GetWindowThreadProcessId(nint window, out int processId);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool GetPhysicalCursorPos(out Point point);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern nint BeginPaint(nint window, out PaintStruct paint);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool EndPaint(nint window, ref PaintStruct paint);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern int FillRect(nint dc, ref NativeRect rectangle, nint brush);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern nint GetSysColorBrush(int index);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern uint GetSysColor(int index);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern int DrawText(nint dc, string text, int length, ref NativeRect rect, uint format);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    internal static extern int SetBkMode(nint dc, int mode);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    internal static extern uint SetTextColor(nint dc, uint color);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    internal static extern nint CreateFont(int height, int width, int escapement, int orientation, int weight,
        uint italic, uint underline, uint strikeout, uint charset, uint output, uint clip, uint quality, uint pitch, string name);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern int SetWindowRgn(nint window, nint region, bool redraw);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    internal static extern nint CreateRoundRectRgn(int left, int top, int right, int bottom, int width, int height);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    internal static extern bool DeleteObject(nint handle);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    internal static extern int SaveDC(nint dc);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    internal static extern bool RestoreDC(nint dc, int saved);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    internal static extern int IntersectClipRect(nint dc, int left, int top, int right, int bottom);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    internal static extern bool SetLayeredWindowAttributes(nint window, uint colorKey, byte alpha, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorProcedure callback, nint state);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool InvalidateRect(nint window, nint rectangle, bool erase);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    internal static extern nint CreateSolidBrush(uint color);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    internal static extern nint CreatePen(int style, int width, uint color);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    internal static extern nint SelectObject(nint dc, nint handle);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    internal static extern bool MoveToEx(nint dc, int x, int y, nint previous);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    internal static extern bool LineTo(nint dc, int x, int y);
}
