using System.Drawing;
using WritingAssistant.Focus;

namespace WritingAssistant.Badge;

internal static class UnderlineLayout
{
    internal static UnderlineRectangle[] Clip(IEnumerable<UnderlineRectangle> glyphs, Rectangle field, Rectangle host,
        IReadOnlyList<Rectangle> displays, bool includeTextHitArea = false)
    {
        Rectangle viewport = Rectangle.Intersect(field, host);
        var segments = new List<UnderlineRectangle>();
        foreach (var (span, glyph) in glyphs)
        {
            if (glyph.Width < 2 || glyph.Height < 3)
                continue;

            int height = Math.Clamp(glyph.Height / 7, 3, 8);
            Rectangle area = includeTextHitArea ? glyph : new(glyph.X, glyph.Bottom - height, glyph.Width, height);
            area.Intersect(viewport);
            foreach (Rectangle display in displays)
            {
                Rectangle part = Rectangle.Intersect(area, display);
                var segment = new UnderlineRectangle(span, part);
                if (part.Width >= 2 && part.Height >= 2 && !segments.Contains(segment))
                    segments.Add(segment);
            }
        }
        return segments.ToArray();
    }

    internal static UnderlineRectangle[] Clickable(UnderlineRectangle[] segments) => segments.Where(segment =>
        !segments.Any(other => other.Span != segment.Span && other.Bounds.IntersectsWith(segment.Bounds))).ToArray();

    internal static UnderlineRectangle? Hit(UnderlineRectangle[] segments, Point point)
    {
        foreach (var segment in segments)
            if (segment.Bounds.Contains(point))
                return segment;
        return null;
    }

    internal static UnderlineRectangle? AtCaret(UnderlineRectangle[] segments, int offset)
    {
        UnderlineRectangle? match = null;
        UnderlineRectangle? atEnd = null;
        foreach (var segment in segments)
        {
            if (segment.Span.End == offset)
                atEnd ??= segment;
            if (segment.Span.Start > offset || segment.Span.End <= offset)
                continue;
            if (match is { } previous && previous.Span != segment.Span)
                return null;
            match ??= segment;
        }
        return match ?? atEnd;
    }
}
