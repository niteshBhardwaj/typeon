using System.Diagnostics;
using System.Drawing;
using WritingAssistant.Focus;
using static WritingAssistant.Badge.OverlayNative;

namespace WritingAssistant.Badge;

public sealed partial class InlineUnderline
{
    private static readonly TimeSpan HoverDelay = TimeSpan.FromMilliseconds(110);
    private readonly Action<UnderlineClick>? onHover;
    private readonly Func<FieldIdentity, nint, bool>? beginNotepadHover;
    private UnderlineRectangle[] hits = [];
    private (FieldIdentity Field, long Revision, UnderlineRectangle Mark)? hoverTarget;
    private long hoverStarted;
    private bool hoverOpened;
    private Point hostOrigin;

    private void CheckHover()
    {
        if (onHover is null || visible is not { } geometry || pendingClear ||
            !IsForeground(geometry.Field.Window.Handle) || !GetCursorPos(out var point) ||
            GetAsyncKeyState(0x01) < 0 || GetAsyncKeyState(0x02) < 0 || GetAsyncKeyState(0x04) < 0 ||
            GetAsyncKeyState(0x10) < 0 || GetAsyncKeyState(0x11) < 0 || GetAsyncKeyState(0x12) < 0 ||
            UnderlineLayout.Hit(hits, point) is not { } mark || !IsHoverOverHost(geometry.Field, point))
        {
            hoverTarget = null;
            return;
        }

        var target = (geometry.Field, geometry.Revision, mark);
        if (hoverTarget != target)
        {
            hoverTarget = target;
            hoverStarted = Stopwatch.GetTimestamp();
            hoverOpened = false;
            return;
        }
        if (hoverOpened || Stopwatch.GetElapsedTime(hoverStarted) < HoverDelay)
            return;

        hoverOpened = true;
        if (geometry.IsDocument && beginNotepadHover?.Invoke(geometry.Field, geometry.Field.Window.Handle) == false)
            return;
        var anchor = geometry.IsDocument && mark.Span.IsWritingSuggestion
            ? new Rectangle(point.X, mark.Bounds.Top, 1, mark.Bounds.Height) : mark.Bounds;
        onHover(new(geometry.Field, geometry.Revision, mark.Span, anchor, geometry.IsDocument));
    }

    private bool IsHoverOverHost(FieldIdentity field, Point point)
    {
        nint host = field.Window.Handle;
        var origin = Point.Empty;
        return ClientToScreen(host, ref origin) && origin == hostOrigin && GetAncestor(WindowFromPoint(point), 2) == host;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point point);
}
