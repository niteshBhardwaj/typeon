using System.Drawing;

namespace WritingAssistant.Badge;

public sealed record FloatingPosition(string Display, double X, double Y);

public static class FloatingPlacement
{
    // Right is exclusive. A field ending exactly at a monitor boundary
    // must use the last pixel of its own display for an RTL caret.
    public static Point WritingStart(Rectangle field, bool rtl) =>
        new(rtl ? field.Right - 1 : field.Left, field.Top);

    public static Rectangle CaretMarker(Rectangle work, Rectangle caret, int dpi, bool rtl)
    {
        if (dpi <= 0 || caret.Height <= 0) return Rectangle.Empty;
        int size = (int)Math.Round(32 * dpi / 96d);
        int gap = (int)Math.Ceiling(2 * dpi / 96d);
        int y = Math.Clamp(caret.Top + (caret.Height - size) / 2, work.Top, Math.Max(work.Top, work.Bottom - size));
        foreach (bool right in new[] { rtl, !rtl })
        {
            var candidate = new Rectangle(right ? caret.Right + gap : caret.Left - gap - size, y, size, size);
            if (work.Contains(candidate)) return candidate;
        }
        return Rectangle.Empty;
    }

    public static Rectangle FlowMarker(Rectangle work, Rectangle field, int dpi, bool rtl, bool video = false,
        Rectangle? caret = null)
    {
        var start = WritingStart(caret ?? field, rtl);
        if (dpi <= 0 || field.Width <= 0 || field.Height <= 0 || !work.Contains(start))
            return Rectangle.Empty;
        int size = (int)Math.Round(32 * dpi / 96d);
        int gap = (int)Math.Ceiling(4 * dpi / 96d);
        if (caret is { } line)
        {
            // A padded or centered prompt can have an insertion point well
            // inside its viewport. Prefer the free space before that line.
            var beside = CaretMarker(work, line, dpi, rtl);
            if (!beside.IsEmpty && field.Contains(beside) &&
                (rtl ? beside.Left >= line.Right : beside.Right <= line.Left)) return beside;
        }
        // The upload button is beside the line and the reference tile above it.
        // Use their shared free corner, keeping the entire hover target clear.
        int edge = rtl ? field.Right : field.Left;
        int x = rtl ? edge + gap : edge - size - gap;
        int top = field.Top - size - gap;
        if (video && Math.Abs(start.X - edge) < size * 3)
        {
            var corner = new Rectangle(x, top, size, size);
            if (work.Contains(corner)) return corner;
        }
        x = rtl ? start.X - size + 1 : start.X;
        var above = new Rectangle(x, top, size, size);
        if ((!video || Math.Abs(start.X - edge) >= size * 3) && work.Contains(above)) return above;
        var outside = new Rectangle(rtl ? field.Left - size - gap : field.Right + gap, field.Top, size, size);
        if (work.Contains(outside)) return outside;
        var below = new Rectangle(x, field.Bottom + gap, size, size);
        return work.Contains(below) ? below : Rectangle.Empty;
    }

    // Choose a side from the field geometry, independent of the changing card
    // height. The pencil vanishes on click, so its space is available if needed.
    public static Rectangle FlowPopover(Rectangle work, Rectangle field, Rectangle marker, Size size, int gap, bool rtl)
    {
        size = Fit(work, size);
        int x = rtl ? marker.Right - size.Width : marker.Left;
        int above = field.Top - work.Top - gap;
        int below = work.Bottom - field.Bottom - gap;
        bool up = above >= below;
        int y = up ? field.Top - gap - size.Height : field.Bottom + gap;
        if (Math.Max(above, below) < size.Height)
        {
            // On a short display a narrow editor can still leave room beside it.
            int left = field.Left - gap - size.Width, right = field.Right + gap;
            bool fitsLeft = left >= work.Left, fitsRight = right + size.Width <= work.Right;
            if (fitsLeft || fitsRight)
                return Clamp(new(fitsLeft && (rtl || !fitsRight) ? left : right, field.Top, size.Width, size.Height), work);
        }
        return Clamp(new(x, y, size.Width, size.Height), work);
    }

    public static Rectangle WritingMarker(Rectangle work, Rectangle field, int dpi, bool rtl,
        bool blankWebEditor = false)
    {
        if (field.Width <= 0 || field.Height <= 0 || dpi <= 0 ||
            !work.Contains(WritingStart(field, rtl))) return Rectangle.Empty;

        double scale = dpi / 96d;
        int size = (int)Math.Round(32 * scale);
        int gap = (int)Math.Ceiling(3 * scale);
        // A web editor's gutter may belong to another compose pane or the
        // inbox. Leave the first 16 DIPs free for clicking the empty caret.
        if (blankWebEditor)
        {
            int inset = (int)Math.Ceiling(16 * scale);
            // Let a short composer use the available padding.
            int topInset = Math.Clamp((field.Height - size) / 2, 0, gap);
            var inside = new Rectangle(rtl ? field.Right - inset - size : field.Left + inset,
                field.Top + topInset, size, size);
            if (field.Width >= size + 2 * inset && field.Contains(inside) && work.Contains(inside))
                return inside;
        }
        var gutter = new Rectangle(rtl ? field.Right + gap : field.Left - size - gap,
            field.Top + (int)(3 * scale), size, size);
        if (work.Contains(gutter)) return gutter;

        // A narrow gutter or a low first line can leave too little room.
        // Keep the fallback outside the editor on the starting display.
        var above = new Rectangle(rtl ? field.Right - size : field.Left,
            field.Top - size - gap, size, size);
        return work.Contains(above) ? above : Rectangle.Empty;
    }

    // Keep the grabbed row under the pointer as the launcher changes height.
    // Both endpoints are inclusive so the bottom row stays inside on a smaller display.
    public static int DragTop(int cursorY, int grabbedRow, int originalHeight, int targetHeight)
    {
        int lastRow = Math.Max(1, originalHeight - 1);
        double fraction = Math.Clamp(grabbedRow, 0, lastRow) / (double)lastRow;
        return cursorY - (int)Math.Round(fraction * Math.Max(0, targetHeight - 1));
    }

    public static Rectangle Icon(Rectangle work, Size size, int margin, FloatingPosition? position)
    {
        size = Fit(work, size);
        Rectangle area = Inset(work, size, margin);
        int x = area.Left + (int)Math.Round(Math.Clamp(position?.X ?? 1, 0, 1) * (area.Width - size.Width));
        int y = area.Top + (int)Math.Round(Math.Clamp(position?.Y ?? 0.64, 0, 1) * (area.Height - size.Height));
        return new(x, y, size.Width, size.Height);
    }

    public static Rectangle DockedIcon(Rectangle work, Size expandedSize, Size visibleSize, int verticalMargin,
        FloatingPosition? position, int? dragTop = null)
    {
        var size = new Size(Math.Min(expandedSize.Width, work.Width), Math.Min(expandedSize.Height, work.Height));
        // Reserve the full height so the right edge and top stay fixed on hover.
        Rectangle area = Inset(work, size, verticalMargin);
        int travel = area.Height - size.Height;
        int top = dragTop is int y ? Math.Clamp(y, area.Top, area.Top + travel) :
            area.Top + (int)Math.Round(Math.Clamp(position?.Y ?? 0.64, 0, 1) * travel);
        int width = Math.Min(visibleSize.Width, size.Width);
        return new(work.Right - width, top, width, Math.Min(visibleSize.Height, size.Height));
    }

    public static Rectangle Drag(Rectangle work, Rectangle icon, int margin) =>
        Clamp(icon, Inset(work, icon.Size, margin));

    public static FloatingPosition Remember(string display, Rectangle work, Rectangle icon, int margin)
    {
        Rectangle area = Inset(work, icon.Size, margin);
        double x = (icon.Left - area.Left) / (double)Math.Max(1, area.Width - icon.Width);
        double y = (icon.Top - area.Top) / (double)Math.Max(1, area.Height - icon.Height);
        return new(display, Math.Clamp(x, 0, 1), Math.Clamp(y, 0, 1));
    }

    public static Rectangle WritingPopover(Rectangle work, Rectangle anchor, Size size, int gap, bool result, bool rtl)
    {
        size = Fit(work, size);
        int left = rtl ? anchor.Right - size.Width : anchor.Left;
        int above = anchor.Top - gap - size.Height;
        int below = anchor.Bottom + gap;
        bool moveUp = above >= work.Top && (result || below + size.Height > work.Bottom);
        return Clamp(new(left, moveUp ? above : below, size.Width, size.Height), work);
    }

    public static Rectangle Panel(Rectangle work, Rectangle icon, Size size, int gap)
    {
        size = Fit(work, size);
        bool preferLeft = icon.Left + icon.Width / 2 >= work.Left + work.Width / 2;
        int left = icon.Left - gap - size.Width;
        int right = icon.Right + gap;
        Rectangle wanted = new(preferLeft ? left : right, icon.Top - (size.Height - icon.Height) / 2, size.Width, size.Height);
        if (wanted.Left < work.Left || wanted.Right > work.Right)
        {
            if (preferLeft ? right + size.Width <= work.Right : left >= work.Left)
                wanted.X = preferLeft ? right : left;
            else
            {
                wanted.X = icon.Left + (icon.Width - size.Width) / 2;
                wanted.Y = icon.Top >= work.Top + work.Height / 2 ? icon.Top - gap - size.Height : icon.Bottom + gap;
            }
        }
        return Clamp(wanted, work);
    }

    public static Rectangle SelectionArrow(Rectangle work, Rectangle line, int size, int gap)
    {
        var arrow = new Rectangle(line.Left - size - gap, line.Top + (line.Height - size) / 2, size, size);
        if (arrow.Left < work.Left)
        {
            arrow.X = line.Left;
            arrow.Y = line.Top - size - gap;
            if (arrow.Top < work.Top)
                arrow.Y = line.Bottom + gap;
        }
        return Clamp(arrow, work);
    }

    public static Rectangle SelectionPanel(Rectangle work, Rectangle selection, Rectangle arrow,
        int left, Size preferred, int gap)
    {
        var size = Fit(work, preferred);
        int down = selection.Bottom + gap;
        int up = selection.Top - gap - size.Height;
        bool below = down + size.Height <= work.Bottom || up < work.Top &&
            work.Bottom - selection.Bottom >= selection.Top - work.Top;
        var panel = Clamp(new(left, below ? down : up, size.Width, size.Height), work);
        if (!panel.IntersectsWith(arrow))
            return panel;

        // The arrow is drawn above the scrollable card. Reserve its space even
        // when the first line is flush with an edge or spans the entire screen.
        int above = arrow.Top - work.Top;
        int beneath = work.Bottom - arrow.Bottom;
        bool useBottom = beneath >= above;
        int available = Math.Max(above, beneath);
        if (available < size.Height)
        {
            if (arrow.Right + gap + size.Width <= work.Right)
                return panel with { X = arrow.Right + gap };
            if (arrow.Left - gap - size.Width >= work.Left)
                return panel with { X = arrow.Left - gap - size.Width };
        }
        if (available == 0)
            return panel;
        int spacing = Math.Min(gap, Math.Max(0, available - 1));
        panel.Height = Math.Min(size.Height, available - spacing);
        panel.Y = useBottom ? arrow.Bottom + spacing : arrow.Top - spacing - panel.Height;
        return panel;
    }

    public static Rectangle DockedPanel(Rectangle work, int preferredWidth)
    {
        int width = Math.Clamp(preferredWidth, 1, work.Width);
        return new(work.Right - width, work.Top, width, work.Height);
    }

    public static Rectangle Workspace(Rectangle work, Size preferred, FloatingPosition? position, int rightInset, bool fitHeight)
    {
        Size size = new(Math.Clamp(preferred.Width, 1, work.Width), Math.Clamp(preferred.Height, 1, work.Height));
        Rectangle bounds = position is null
            ? new(work.Right - rightInset - size.Width, work.Top + (work.Height - size.Height) / 2, size.Width, size.Height)
            : Icon(work, size, 0, position);
        return WorkspaceHeight(work, bounds, size.Height, fitHeight);
    }

    public static Rectangle WorkspaceHeight(Rectangle work, Rectangle current, int restoredHeight, bool fitHeight)
    {
        int width = Math.Clamp(current.Width, 1, work.Width);
        int height = fitHeight ? work.Height : Math.Clamp(restoredHeight, 1, work.Height);
        int top = fitHeight ? work.Top : current.Top + (current.Height - height) / 2;
        return Clamp(new(current.Left, top, width, height), work);
    }

    private static Size Fit(Rectangle work, Size size) =>
        new(Math.Min(work.Width, size.Width), Math.Min(work.Height, size.Height));

    private static Rectangle Clamp(Rectangle bounds, Rectangle work)
    {
        // A panel can keep its high-DPI dimensions briefly after moving displays.
        var size = Fit(work, bounds.Size);
        return new(Math.Clamp(bounds.X, work.Left, work.Right - size.Width),
            Math.Clamp(bounds.Y, work.Top, work.Bottom - size.Height), size.Width, size.Height);
    }

    private static Rectangle Inset(Rectangle work, Size size, int margin)
    {
        int horizontal = Math.Clamp(margin, 0, Math.Max(0, (work.Width - size.Width) / 2));
        int vertical = Math.Clamp(margin, 0, Math.Max(0, (work.Height - size.Height) / 2));
        return Rectangle.Inflate(work, -horizontal, -vertical);
    }
}
