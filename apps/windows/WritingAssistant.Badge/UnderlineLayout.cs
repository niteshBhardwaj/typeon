using System.Drawing;
using WritingAssistant.Focus;

namespace WritingAssistant.Badge;

internal static class UnderlineLayout
{
    internal static UnderlineRectangle[] Clip(IEnumerable<UnderlineRectangle> glyphs, Rectangle field, Rectangle host,
        IReadOnlyList<Rectangle> displays)
    {
        Rectangle viewport = Rectangle.Intersect(field, host);
        var segments = new List<UnderlineRectangle>();
        foreach (var (span, glyph) in glyphs)
        {
            if (glyph.Width < 2 || glyph.Height < 3 || !glyph.IntersectsWith(viewport))
                continue;

            int height = Math.Clamp((glyph.Height + 3) / 4, 5, 12);
            if (glyph.Bottom - height / 2 > viewport.Bottom)
                continue;
            int bottom = Math.Min(glyph.Bottom + height / 2, viewport.Bottom);
            Rectangle area = new(glyph.X, bottom - height, glyph.Width, height);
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

    internal static UnderlineRectangle[] Unambiguous(UnderlineRectangle[] segments) => segments.Where(segment =>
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
