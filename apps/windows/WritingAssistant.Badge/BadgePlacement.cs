using System.Drawing;

namespace WritingAssistant.Badge;

public enum BadgeCorner
{
    TopRight,
    TopLeft,
    BottomRight,
    BottomLeft,
}

internal static class BadgePlacement
{
    internal static Rectangle? Place(Rectangle field, Rectangle workArea, Size size, int gap, BadgeCorner corner)
    {
        Rectangle visible = Rectangle.Intersect(field, workArea);
        if (visible.Width <= 0 || visible.Height <= 0 || size.Width > workArea.Width || size.Height > workArea.Height)
            return null;

        bool left = corner is BadgeCorner.TopLeft or BadgeCorner.BottomLeft;
        bool top = corner is BadgeCorner.TopLeft or BadgeCorner.TopRight;
        int x = left ? visible.Left : visible.Right - size.Width;
        int above = visible.Top - gap - size.Height;
        int below = visible.Bottom + gap;
        int y = top ? above : below;
        // Prefer the other edge over covering text when the requested edge is against the screen.
        if (top && above < workArea.Top && below + size.Height <= workArea.Bottom)
            y = below;
        if (!top && below + size.Height > workArea.Bottom && above >= workArea.Top)
            y = above;

        return Clamp(new(x, y, size.Width, size.Height), workArea);
    }

    internal static Rectangle Clamp(Rectangle badge, Rectangle workArea) => new(
        Math.Clamp(badge.X, workArea.Left, workArea.Right - badge.Width),
        Math.Clamp(badge.Y, workArea.Top, workArea.Bottom - badge.Height), badge.Width, badge.Height);

    internal static Rectangle? PlaceAtEdge(Rectangle workArea, Size size, double verticalPosition)
    {
        if (size.Width > workArea.Width || size.Height > workArea.Height)
            return null;

        int distance = workArea.Height - size.Height;
        return new(workArea.Right - size.Width, workArea.Top + (int)Math.Round(distance * Math.Clamp(verticalPosition, 0, 1)),
            size.Width, size.Height);
    }

    internal static double EdgePosition(Rectangle workArea, int tabHeight, int top) =>
        Math.Clamp((top - (double)workArea.Top) / Math.Max(1, workArea.Height - tabHeight), 0, 1);

    internal static BadgeCorner ClosestCorner(Rectangle field, Rectangle workArea, Rectangle badge, int gap,
        BadgeCorner current)
    {
        BadgeCorner best = current;
        double distance = double.PositiveInfinity;
        foreach (BadgeCorner corner in Enum.GetValues<BadgeCorner>())
        {
            if (Place(field, workArea, badge.Size, gap, corner) is not { } candidate)
                continue;

            double dx = (double)badge.X - candidate.X;
            double dy = (double)badge.Y - candidate.Y;
            double next = dx * dx + dy * dy;
            if (next < distance || (next == distance && corner == current))
            {
                distance = next;
                best = corner;
            }
        }
        return best;
    }
}
