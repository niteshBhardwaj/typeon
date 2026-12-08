using System.Drawing;
using System.Runtime.InteropServices;
using WritingAssistant.Focus;
using static WritingAssistant.Badge.OverlayNative;

namespace WritingAssistant.Badge;

public sealed partial class InlineUnderline
{
    private readonly MouseProcedure mouseProcedure;
    private readonly Action<UnderlineClick>? onClick;
    private readonly Func<FieldIdentity, nint, bool>? beginNotepadClick;
    private nint mouseHook;
    private UnderlineRectangle[] hits = [];
    private volatile PointerPress? pressed;
    private volatile bool dragged;
    private Point hostOrigin;

    private sealed record PointerPress(FieldIdentity Field, UnderlineSpan Span, Point Position, bool PassThrough);

    public bool IsPointerClickPending(FieldIdentity field, bool document) =>
        !dragged && pressed is { } down && down.Field == field && down.PassThrough == document;

    private void UpdateHits(UnderlineRectangle[] next)
    {
        if (onClick is null)
            return;

        hits = UnderlineLayout.Clickable(next);
        if (hits.Length == 0)
            HideHits();
        else if (mouseHook == 0)
            mouseHook = SetWindowsHookEx(14, mouseProcedure, instance, 0); // WH_MOUSE_LL
    }

    private void HideHits()
    {
        pressed = null;
        hits = [];
        if (mouseHook != 0)
        {
            UnhookWindowsHookEx(mouseHook);
            mouseHook = 0;
        }
    }

    // Let Notepad activate its editor and handle selection for every document mark. Other
    // hosts keep the existing intercepted click behavior.
    private nint ProcessMouse(int code, nuint message, nint info)
    {
        if (code == 0 && visible is { } geometry)
        {
            if (message == 0x0201) // WM_LBUTTONDOWN
            {
                pressed = null;
                Point point = Marshal.PtrToStructure<Point>(info); // MSLLHOOKSTRUCT starts with a screen point.
                if (UnderlineLayout.Hit(hits, point) is { } segment && IsClickOverHost(geometry, point))
                {
                    bool passThrough = geometry.IsDocument;
                    nint host = geometry.Field.Window.Handle;
                    // An owned card can still have focus. Register the switch before Notepad handles
                    // mouse-down and sends focus or selection notifications for the wrapped text.
                    bool canBegin = passThrough && beginNotepadClick is { } begin
                        ? IsWindowVisible(host) && !IsIconic(host) && begin(geometry.Field, GetForegroundWindow())
                        : IsForeground(host);
                    if (!canBegin)
                        return CallNextHookEx(0, code, message, info);

                    dragged = false;
                    pressed = new(geometry.Field, segment.Span, point, passThrough);
                    if (!passThrough)
                        return 1;
                    trace?.Invoke(new("NotepadPointerPressed", geometry.Field, geometry.Revision, []));
                }
            }
            else if (pressed is { } down && message is 0x0200 or 0x0202) // WM_MOUSEMOVE / WM_LBUTTONUP
            {
                Point point = Marshal.PtrToStructure<Point>(info);
                dragged |= Math.Abs(point.X - down.Position.X) >= 4 || Math.Abs(point.Y - down.Position.Y) >= 4;
                if (message == 0x0202)
                {
                    if (!dragged && down.Field == geometry.Field && UnderlineLayout.Hit(hits, point) is { } segment &&
                        segment.Span == down.Span && (IsForeground(geometry.Field.Window.Handle) || down.PassThrough && CanKeepFrame()) &&
                        IsClickOverHost(geometry, point, continuingNotepadClick: down.PassThrough))
                    {
                        var anchor = down.PassThrough && segment.Span.IsWritingSuggestion
                            ? new Rectangle(point.X, segment.Bounds.Top, 1, segment.Bounds.Height) : segment.Bounds;
                        onClick?.Invoke(new(geometry.Field, geometry.Revision, segment.Span, anchor, geometry.IsDocument));
                    }
                    pressed = null;
                    if (!down.PassThrough)
                        return 1;
                }
            }
        }
        return CallNextHookEx(0, code, message, info);
    }

    private bool IsClickOverHost(UnderlineGeometry geometry, Point point, bool continuingNotepadClick = false)
    {
        nint host = geometry.Field.Window.Handle;
        if ((pendingClear && !(continuingNotepadClick && CanKeepFrame())) ||
            GetAsyncKeyState(0x10) < 0 || GetAsyncKeyState(0x11) < 0 || GetAsyncKeyState(0x12) < 0)
            return false;
        var origin = Point.Empty;
        return ClientToScreen(host, ref origin) && origin == hostOrigin && GetAncestor(WindowFromPoint(point), 2) == host;
    }

    private delegate nint MouseProcedure(int code, nuint message, nint info);

    [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW", ExactSpelling = true)]
    private static extern nint SetWindowsHookEx(int type, MouseProcedure callback, nint module, uint thread);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool UnhookWindowsHookEx(nint hook);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint CallNextHookEx(nint hook, int code, nuint message, nint info);
}
