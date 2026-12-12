using System.Drawing;

namespace WritingAssistant.Badge;

public sealed record FloatingPosition(string Display, double X, double Y);

public static class FloatingPlacement
{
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
