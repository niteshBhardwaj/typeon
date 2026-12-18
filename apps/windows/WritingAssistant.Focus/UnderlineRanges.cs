using System.Drawing;
using System.Runtime.InteropServices;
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
    Func<string, (int Start, int End)?>? SelectionOffsets = null,
    Func<string?>? ReadLongParagraph = null,
    Func<string, bool>? MatchesBlankComposer = null);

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

    public static UnderlineRectangle[] Measure(IUIAutomationTextRange paragraph, string snapshot, IReadOnlyList<UnderlineSpan> spans,
        bool searchText = false)
    {
        var rectangles = new List<UnderlineRectangle>();
        foreach (UnderlineSpan span in spans)
        {
            if (FindRange(paragraph, snapshot, span, searchText) is { } exact)
                foreach (Rectangle bounds in ParseRectangles(exact.GetBoundingRectangles()))
                    rectangles.Add(new(span, bounds));
        }

        return rectangles.ToArray();
    }

    internal static IUIAutomationTextRange? FindRange(IUIAutomationTextRange paragraph, string snapshot, UnderlineSpan span,
        bool searchText = false)
    {
        if (span.Start < 0 || span.End <= span.Start || span.End > snapshot.Length ||
            !snapshot.AsSpan(span.Start, span.End - span.Start).SequenceEqual(span.Original))
            return null;

        if (searchText)
        {
            try
            {
                if (SearchVerified(paragraph, snapshot, span) is { } match)
                    return match;
            }
            catch (COMException error) when (error.HResult is unchecked((int)0x80004001) or unchecked((int)0x80040204))
            {
                // E_NOTIMPL and UIA_E_NOTSUPPORTED. Use verified character positions below.
            }
        }

        IUIAutomationTextRange? start = FindEndpoint(paragraph, snapshot[..span.Start]);
        IUIAutomationTextRange? end = FindEndpoint(paragraph, snapshot[..span.End]);
        if (start is null || end is null)
            return null;

        start.MoveEndpointByRange(TextPatternRangeEndpoint_Start, start, TextPatternRangeEndpoint_End);
        start.MoveEndpointByRange(TextPatternRangeEndpoint_End, end, TextPatternRangeEndpoint_End);
        return start.GetText(span.Original.Length + 1) == span.Original ? start : null;
    }

    // Chromium's MoveEndpointByUnit can step through thousands of characters
    // for each endpoint. FindText jumps to a candidate. Never trust a matching
    // word alone, especially in a repeated sentence or after emoji.
    private static IUIAutomationTextRange? SearchVerified(IUIAutomationTextRange document, string snapshot, UnderlineSpan span)
    {
        bool last = span.Start > snapshot.Length - span.End;
        int nearest = last ? snapshot.LastIndexOf(span.Original, StringComparison.Ordinal) :
            snapshot.IndexOf(span.Original, StringComparison.Ordinal);
        if (nearest == span.Start)
        {
            var match = document.FindText(span.Original, last ? 1 : 0, 0);
            return match is not null && Matches(match) ? match : null;
        }

        // Anchor a repeated occurrence to the nearer document edge, then
        // search inward from the opposite edge of that verified context.
        string context = last ? snapshot[span.Start..] : snapshot[..span.End];
        var anchored = document.FindText(context, last ? 1 : 0, 0);
        var candidate = anchored?.FindText(span.Original, last ? 0 : 1, 0);
        return candidate is not null && Matches(candidate) ? candidate : null;

        bool Matches(IUIAutomationTextRange range)
        {
            if (range.CompareEndpoints(TextPatternRangeEndpoint_Start, document, TextPatternRangeEndpoint_Start) < 0 ||
                range.CompareEndpoints(TextPatternRangeEndpoint_End, document, TextPatternRangeEndpoint_End) > 0 ||
                range.GetText(span.Original.Length + 1) != span.Original)
                return false;
            var prefix = document.Clone();
            prefix.MoveEndpointByRange(TextPatternRangeEndpoint_End, range, TextPatternRangeEndpoint_Start);
            return prefix.GetText(span.Start + 1) is { } before && snapshot.AsSpan(0, span.Start).SequenceEqual(before);
        }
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
        if (direct is null || direct.Length == expected.Length)
            return -1;

        int lower = 0;
        int upper = expected.Length - 1;
        if (direct.Length < expected.Length)
        {
            // Some providers count cursor stops which contribute no text.
            // Only extend a verified prefix, with a small fixed UIA call budget.
            // The callback leaves the live range at its last requested endpoint.
            const int maxExtraStops = 16;
            if (expected.Length - direct.Length > maxExtraStops ||
                !expected.StartsWith(direct, StringComparison.Ordinal))
                return -1;
            lower = expected.Length + 1;
            upper = expected.Length + maxExtraStops;
        }
        while (lower <= upper)
        {
            int units = lower + (upper - lower) / 2;
            string? prefix = readPrefix(units);
            if (prefix is null)
                return -1;
            if (prefix.Length == expected.Length)
                return prefix == expected ? units : -1;
            if (prefix.Length < expected.Length)
            {
                if (!expected.StartsWith(prefix, StringComparison.Ordinal))
                    return -1;
                lower = units + 1;
            }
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
