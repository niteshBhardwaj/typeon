namespace WritingAssistant.Focus;

// Keep the automatic checker and the overlay in excerpt coordinates. UI
// Automation addresses the full composer or a native paragraph.
internal sealed class TextExcerpt
{
    private const int Limit = NativeEditHost.MaxLength;
    private const string Breaks = "\r\n\u2028\u2029";
    internal string Draft { get; }
    internal int Start { get; }
    internal string Text { get; }

    private TextExcerpt(string draft, int start, int end) =>
        (Draft, Start, Text) = (draft, start, draft[start..end]);

    internal static TextExcerpt? Around(string draft, (int Start, int End) selection)
    {
        var (start, end) = selection;
        if (draft.Length is <= Limit or > NativeEditHost.MaxDocumentLength ||
            start < 0 || end < start || end > draft.Length ||
            !RewriteSelection.IsBoundary(draft, start) || !RewriteSelection.IsBoundary(draft, end))
            return null;

        // Check the current paragraph, or the paragraphs in a short selection.
        // A long selection can still be reviewed in full on explicit Improve.
        if (end - start > Limit)
            end = start;
        while (start > 0 && !Breaks.Contains(draft[start - 1])) start--;
        while (end < draft.Length && !Breaks.Contains(draft[end])) end++;
        if (end - start <= Limit)
            return new(draft, start, end);

        // A single long paragraph needs a window around the caret. Avoid
        // inventing a misspelling by clipping through either boundary word.
        // Center on the selection, not its first character. Reserve room for
        // both boundary words when they fit so trimming cannot hide an issue
        // at the far end of a selected passage.
        int anchor = selection.Start;
        if (selection.End > selection.Start && selection.End - selection.Start <= Limit)
        {
            int first = selection.Start, last = selection.End;
            while (first > start && !char.IsWhiteSpace(draft[first - 1])) first--;
            while (last < end && !char.IsWhiteSpace(draft[last])) last++;
            if (last - first <= Limit)
                anchor = first + (last - first + 1) / 2;
        }
        int left = Math.Clamp(anchor - Limit / 2, start, end - Limit);
        int right = left + Limit;
        if (left > start)
            while (left < right && !char.IsWhiteSpace(draft[left - 1])) left++;
        if (right < end)
            while (right > left && !char.IsWhiteSpace(draft[right])) right--;
        if (left >= right)
            return new(draft, selection.Start, selection.Start);
        if (!RewriteSelection.IsBoundary(draft, left)) left++;
        if (!RewriteSelection.IsBoundary(draft, right)) right--;
        return new(draft, left, Math.Max(left, right));
    }

    internal PreparedParagraph Bind(PreparedParagraph source)
    {
        UnderlineRectangle[] Measure(string text, IReadOnlyList<UnderlineSpan> spans)
        {
            if (text != Text || source.Measure is null)
                return [];
            var translated = spans.Where(s => s.Start >= 0 && s.Start < s.End && s.End <= Text.Length)
                .Select(s => s with { Start = Start + s.Start, End = Start + s.End }).ToArray();
            return source.Measure(Draft, translated)
                .Select(r => r with { Span = r.Span with { Start = r.Span.Start - Start, End = r.Span.End - Start } })
                .ToArray();
        }

        return new(() => source.Read() == Draft ? Text : null, Measure,
            LocateCaret: text => text == Text && source.LocateCaret?.Invoke(Draft) is int offset &&
                offset >= Start && offset <= Start + Text.Length ? offset - Start : null);
    }
}
