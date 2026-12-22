using System.Drawing;

namespace WritingAssistant.Badge;

public sealed record FloatingPosition(string Display, double X, double Y);

public static class FloatingPlacement
{
    // Right is exclusive. A field ending exactly at a monitor boundary
    // must use the last pixel of its own display for an RTL caret.
    public static Point WritingStart(Rectangle field, bool rtl) =>
        new(rtl ? field.Right - 1 : field.Left, field.Top);

    public static Rectangle WritingMarker(Rectangle work, Rectangle field, int dpi, bool rtl,
        Rectangle? caret = null)
    {
        if (dpi <= 0 || field.Width <= 0 || field.Height <= 0) return Rectangle.Empty;
        int size = (int)Math.Round(32 * dpi / 96d);
        if (size <= 0 || size > work.Width || size > work.Height) return Rectangle.Empty;
        // Use the insertion line itself, including zero-width collapsed ranges.
        // Only estimate the first line if the provider exposes no caret.
        var center = WritingStart(field, rtl);
        center.Y += Math.Min(field.Height, (int)Math.Round(20 * dpi / 96d)) / 2;
        if (caret is { Height: > 0 } line)
        {
            var point = new Point(line.Left + line.Width / 2, line.Top + line.Height / 2);
            if (field.Contains(point)) center = point;
        }
        if (!work.Contains(center)) return Rectangle.Empty;
        // Clear the expanded 15 DIP radius as well as the resting dot.
        int offset = (int)Math.Round(17 * dpi / 96d);
        center.X += rtl ? offset : -offset;
        return Clamp(new(center.X - size / 2, center.Y - size / 2, size, size), work);
    }

    // An active writer owns focus, so asking the target editor for a new
    // caret could read a different field. Remap only its visual anchor.
    public static Rectangle RemapWriterAnchor(Rectangle anchor, Rectangle previous, Rectangle work,
        double previousScale, double scale)
    {
        if (previous.Width <= 0 || previous.Height <= 0 || work.Width <= 0 || work.Height <= 0 ||
            anchor.Width <= 0 || anchor.Height <= 0 || !(previousScale > 0 && scale > 0))
            return Rectangle.Empty;
        if (previous == work && previousScale == scale) return anchor;
        if (previousScale == scale && work.IntersectsWith(previous))
            return Clamp(anchor, work);

        int Axis(int position, int extent, int oldStart, int oldLength, int start, int length, int newExtent)
        {
            double fraction = (position + extent / 2d - oldStart) / oldLength;
            return start + (int)Math.Round(fraction * length - newExtent / 2d);
        }
        int Scale(int length) => length == 1 ? 1 : Math.Max(1, (int)Math.Round(length * scale / previousScale));
        int width = Scale(anchor.Width), height = Scale(anchor.Height);
        int x = Axis(anchor.X, anchor.Width, previous.X, previous.Width, work.X, work.Width, width);
        int y = Axis(anchor.Y, anchor.Height, previous.Y, previous.Height, work.Y, work.Height, height);
        return Clamp(new(x, y, width, height), work);
    }

    // Keep the card attached to the pencil as the editor grows or scrolls.
    // Only use the full field for the tall result's sideways fallback.
    public static Rectangle FlowPopover(Rectangle work, Rectangle field, Rectangle marker, Size size, int gap, bool rtl)
    {
        size = Fit(work, size);
        int x = rtl ? marker.Right - size.Width : marker.Left;
        int above = marker.Top - work.Top - gap;
        int below = work.Bottom - marker.Bottom - gap;
        bool up = above >= below;
        int y = up ? marker.Top - gap - size.Height : marker.Bottom + gap;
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

    // Pick the side using the selection and available space, independent
    // of streaming text length. The card already has a scroll viewer.
    public static Rectangle StableSelectionPanel(Rectangle work, Rectangle selection, Rectangle arrow,
        int left, Size preferred, int gap)
    {
        int top = Math.Min(selection.Top, arrow.Top) - gap;
        int bottom = Math.Max(selection.Bottom, arrow.Bottom) + gap;
        int above = top - work.Top, below = work.Bottom - bottom;
        int room = Math.Max(above, below);
        if (room < Math.Max(1, gap * 24))
            return SelectionPanel(work, selection, arrow, left, preferred, gap);
        var size = Fit(work, preferred);
        int height = Math.Min(size.Height, room);
        return Clamp(new(left, below >= above ? bottom : top - height, size.Width, height), work);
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
