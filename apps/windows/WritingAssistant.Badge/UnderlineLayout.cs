using System.Drawing;
using WritingAssistant.Focus;

namespace WritingAssistant.Badge;

internal static class UnderlineLayout
{
    internal static UnderlineRectangle[] Clip(IEnumerable<UnderlineRectangle> glyphs, Rectangle field, Rectangle host,
        IReadOnlyList<Rectangle> displays)
    {
        var segments = new List<UnderlineRectangle>();
        ClipInto(glyphs, field, host, displays, segments);
        return segments.ToArray();
    }

    internal static void ClipInto(IEnumerable<UnderlineRectangle> glyphs, Rectangle field, Rectangle host,
        IReadOnlyList<Rectangle> displays, List<UnderlineRectangle> segments)
    {
        segments.Clear();
        Rectangle viewport = Rectangle.Intersect(field, host);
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
            for (int i = 0; i < displays.Count; i++)
            {
                Rectangle display = displays[i];
                Rectangle part = Rectangle.Intersect(area, display);
                var segment = new UnderlineRectangle(span, part);
                if (part.Width >= 2 && part.Height >= 2 && !segments.Contains(segment))
                    segments.Add(segment);
            }
        }
    }

    internal static UnderlineRectangle[] Unambiguous(UnderlineRectangle[] segments) => segments.Where(segment =>
        !segments.Any(other => other.Span != segment.Span && other.Bounds.IntersectsWith(segment.Bounds))).ToArray();

    internal static UnderlineRectangle[] HoverAreas(UnderlineRectangle[] segments, UnderlineGeometry geometry,
        Rectangle host, IReadOnlyList<Rectangle> displays)
    {
        var result = new List<UnderlineRectangle>();
        var viewport = Rectangle.Intersect(geometry.FieldBounds, host);
        foreach (var segment in Unambiguous(segments))
        {
            Rectangle hit = segment.Bounds;
            // A single word can straddle displays with different work-area
            // origins. Expand each painted part only inside its own viewport.
            int topLimit = hit.Top;
            for (int i = 0; i < displays.Count; i++)
            {
                if (!displays[i].Contains(hit)) continue;
                topLimit = Math.Max(viewport.Top, displays[i].Top);
                break;
            }
            foreach (var glyph in geometry.TextRects)
            {
                if (glyph.Span != segment.Span || !glyph.Bounds.IntersectsWith(segment.Bounds))
                    continue;
                int top = Math.Max(topLimit, glyph.Bounds.Top);
                hit = Rectangle.FromLTRB(hit.Left, Math.Min(top, hit.Top), hit.Right, hit.Bottom);
                break;
            }
            result.Add(new(segment.Span, hit));
        }
        return result.ToArray();
    }

    internal static UnderlineRectangle? Hit(UnderlineRectangle[] segments, Point point)
    {
        UnderlineRectangle? match = null;
        foreach (var segment in segments)
            if (segment.Bounds.Contains(point))
            {
                if (match is { } prior && prior.Span != segment.Span)
                    return null;
                match = segment;
            }
        return match;
    }

    internal static UnderlineRectangle? AtCaret(UnderlineRectangle[] segments, int offset)
    {
        UnderlineRectangle? match = null;
        UnderlineRectangle? atEnd = null;
        bool ambiguousEnd = false;
        foreach (var segment in segments)
        {
            if (segment.Span.End == offset)
            {
                if (atEnd is { } previousEnd && previousEnd.Span != segment.Span)
                    ambiguousEnd = true;
                // At a wrapped phrase's end, anchor the card on its last line.
                if (atEnd is null || segment.Bounds.Top > atEnd.Value.Bounds.Top)
                    atEnd = segment;
            }
            if (segment.Span.Start > offset || segment.Span.End <= offset)
                continue;
            if (match is { } previous && previous.Span != segment.Span)
                return null;
            match ??= segment;
        }
        return match ?? (ambiguousEnd ? null : atEnd);
    }
}
