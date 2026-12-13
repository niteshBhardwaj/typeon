using System.Drawing;
using Interop.UIAutomationClient;
using static Interop.UIAutomationClient.TextPatternRangeEndpoint;

namespace WritingAssistant.Focus;

public readonly record struct UnderlineSpan(int Start, int End, string Original, string? Category = null)
{
    public bool IsWritingSuggestion => Category is "clarity" or "delivery" or "fluency" or "vocabulary" or "consistency";
}
public readonly record struct UnderlineRectangle(UnderlineSpan Span, Rectangle Bounds);
public sealed record UnderlineGeometry(FieldIdentity Field, long Revision, Rectangle FieldBounds, UnderlineRectangle[] TextRects,
    bool IsDocument = false, int? CaretOffset = null, nint NativeWindow = 0, long MeasuredAt = 0);

internal sealed record PreparedParagraph(Func<string?> Read,
    Func<string, IReadOnlyList<UnderlineSpan>, UnderlineRectangle[]>? Measure = null,
    Func<string, UnderlineSpan, PreparedSelection?>? PrepareSelection = null,
    Func<string, UnderlineSpan, bool>? MatchesSelection = null,
    Func<string, int?>? LocateCaret = null,
    Func<string, UnderlineSpan, PreparedSelection?>? PrepareCaret = null,
    Func<string, (int Start, int End)?>? SelectionOffsets = null);

internal sealed record PreparedSelection(Action Select, Func<bool> IsSelected, Action? ScrollIntoView = null);

internal static class UnderlineRanges
{
    internal static UnderlineRectangle[] MeasureVisible(IUIAutomationTextPattern pattern, IUIAutomationTextRange document,
        string snapshot, IReadOnlyList<UnderlineSpan> spans)
    {
        if (pattern.GetVisibleRanges() is not { Length: > 0 } visible) return [];
        var selected = new HashSet<UnderlineSpan>();
        for (int i = 0; i < visible.Length; i++)
        {
            var range = visible.GetElement(i);
            var prefix = document.Clone();
            prefix.MoveEndpointByRange(TextPatternRangeEndpoint_End, range, TextPatternRangeEndpoint_Start);
            string before = prefix.GetText(snapshot.Length + 1);
            if (!snapshot.AsSpan().StartsWith(before, StringComparison.Ordinal)) continue;
            var window = range.GetText(snapshot.Length - before.Length + 1);
            int end = before.Length + window.Length;
            foreach (var span in spans)
                if (span.Start < end && span.End > before.Length)
                    selected.Add(span);
        }
        return Measure(document, snapshot, selected.ToArray());
    }

    public static UnderlineRectangle[] Measure(IUIAutomationTextRange paragraph, string snapshot, IReadOnlyList<UnderlineSpan> spans)
    {
        var rectangles = new List<UnderlineRectangle>();
        foreach (UnderlineSpan span in spans)
        {
            if (FindRange(paragraph, snapshot, span) is { } exact)
                foreach (Rectangle bounds in ParseRectangles(exact.GetBoundingRectangles()))
                    rectangles.Add(new(span, bounds));
        }

        return rectangles.ToArray();
    }

    internal static IUIAutomationTextRange? FindRange(IUIAutomationTextRange paragraph, string snapshot, UnderlineSpan span)
    {
        if (span.Start < 0 || span.End <= span.Start || span.End > snapshot.Length ||
            !snapshot.AsSpan(span.Start, span.End - span.Start).SequenceEqual(span.Original))
            return null;

        IUIAutomationTextRange? start = FindEndpoint(paragraph, snapshot[..span.Start]);
        IUIAutomationTextRange? end = FindEndpoint(paragraph, snapshot[..span.End]);
        if (start is null || end is null)
            return null;

        start.MoveEndpointByRange(TextPatternRangeEndpoint_Start, start, TextPatternRangeEndpoint_End);
        start.MoveEndpointByRange(TextPatternRangeEndpoint_End, end, TextPatternRangeEndpoint_End);
        return start.GetText(span.Original.Length + 1) == span.Original ? start : null;
    }

    private static IUIAutomationTextRange? FindEndpoint(IUIAutomationTextRange paragraph, string prefix)
    {
        var range = paragraph.Clone();
        int units = FindCharacterUnits(prefix, count =>
        {
            range.MoveEndpointByRange(TextPatternRangeEndpoint_End, range, TextPatternRangeEndpoint_Start);
            range.MoveEndpointByUnit(TextPatternRangeEndpoint_End, TextUnit.TextUnit_Character, count);
            return range.GetText(prefix.Length + 1);
        });
        return units >= 0 ? range : null;
    }

    // A provider character can contain multiple UTF-16 units. Confirm the entire prefix so a repeated word
    // cannot validate the wrong occurrence, even when it has the same original text.
    internal static int FindCharacterUnits(string expected, Func<int, string?> readPrefix)
    {
        string? direct = readPrefix(expected.Length);
        if (direct == expected)
            return expected.Length;
        if (direct is null || direct.Length <= expected.Length)
            return -1;

        int lower = 0;
        int upper = expected.Length - 1;
        while (lower <= upper)
        {
            int units = lower + (upper - lower) / 2;
            string? prefix = readPrefix(units);
            if (prefix is null)
                return -1;
            if (prefix.Length == expected.Length)
                return prefix == expected ? units : -1;
            if (prefix.Length < expected.Length)
                lower = units + 1;
            else
                upper = units - 1;
        }
        return -1;
    }

    internal static IEnumerable<Rectangle> ParseRectangles(double[]? packed)
    {
        if (packed is null || packed.Length % 4 != 0)
            yield break;
        for (int i = 0; i < packed.Length; i += 4)
        {
            double left = Math.Floor(packed[i]);
            double top = Math.Floor(packed[i + 1]);
            double right = Math.Ceiling(packed[i] + packed[i + 2]);
            double bottom = Math.Ceiling(packed[i + 1] + packed[i + 3]);
            if (packed[i + 2] > 0 && packed[i + 3] > 0 &&
                left >= int.MinValue && top >= int.MinValue && right <= int.MaxValue && bottom <= int.MaxValue &&
                right - left is > 0 and <= int.MaxValue && bottom - top is > 0 and <= int.MaxValue)
            {
                yield return Rectangle.FromLTRB((int)left, (int)top, (int)right, (int)bottom);
            }
        }
    }
}
