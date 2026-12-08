using System.Runtime.InteropServices;

namespace WritingAssistant.Focus;

public sealed class NotepadDocument
{
    public const int MaximumLength = 32768;

    private NotepadDocument(FocusedParagraph snapshot, bool canReplaceAsBatch) => (Snapshot, CanReplaceAsBatch) = (snapshot, canReplaceAsBatch);

    public FocusedParagraph Snapshot { get; }
    public bool CanReplaceAsBatch { get; }

    public static NotepadDocument? Capture(FocusedParagraph origin, out bool exceedsLimit)
    {
        exceedsLimit = false;
        try
        {
            if (!NativeEditHost.WaitForNotepadEditorFocus(origin))
                return null;
            var host = new NativeEditHost(origin, allowMultiline: false, notepadDocument: true);
            if (((IReviewHost)host).Read() is not { } text || !host.IsCurrent)
                return null;
            exceedsLimit = text.Length > MaximumLength;
            if (exceedsLimit)
                return null;

            string? reopenIdentity = host.ReadNotepadReopenIdentity();
            return host.IsCurrent ? new(origin with { Text = text, NotepadReopenIdentity = reopenIdentity }, host.IsPlainText) : null;
        }
        catch (COMException) { return null; }
    }

    public bool IsCurrent()
    {
        try { return ((IReviewHost)Host()).Read() == Snapshot.Text; }
        catch (COMException) { return false; }
    }

    public bool Matches(NotepadDocument other) => Snapshot.Field == other.Snapshot.Field &&
        Snapshot.NativeWindow == other.Snapshot.NativeWindow && Snapshot.NotepadReopenIdentity == other.Snapshot.NotepadReopenIdentity &&
        Snapshot.Text == other.Snapshot.Text;

    public static UnderlineSpan? FindAdjacentIssue(IReadOnlyList<UnderlineSpan> spans, int caret, bool forward,
        bool includeCaret = false)
    {
        // At a shared boundary the issue starting there is the active one, as with inline review.
        bool startsAtCaret = !forward && spans.Any(span => span.Start == caret);
        UnderlineSpan? nearest = null;
        foreach (var span in spans)
        {
            bool eligible = forward ? span.Start > caret || includeCaret && span.Start == caret : span.Start < caret &&
                (span.End < caret || span.End == caret && startsAtCaret);
            if (eligible && (nearest is not { } current || (forward ? span.Start < current.Start : span.Start > current.Start)))
                nearest = span;
        }
        return nearest;
    }

    public bool MoveCaret(UnderlineSpan issue, int from, Func<bool> permitted)
    {
        try { return Host().MoveNotepadCaret(issue, from, permitted); }
        catch (COMException) { return false; }
    }

    public IDisposable? Watch(Action changed) => NativeEditHost.Watch(Snapshot, changed, allowMultiline: false, notepadDocument: true);

    public ReviewEdit Edit(int start, int end, string original, string replacement) =>
        new(Snapshot, start, end, original, replacement) { WholeNotepadDocument = true };

    public ReviewEdit EditBatch(int start, int end, string original, string replacement) =>
        new(Snapshot, start, end, original, replacement) { WholeNotepadDocument = true, RequirePlainText = true };

    public bool Reveal(int start, int end, string original)
    {
        if (start < 0 || end <= start || end > Snapshot.Text.Length ||
            !Snapshot.Text.AsSpan(start, end - start).SequenceEqual(original) || !NativeEditHost.WaitForEditorFocus(Snapshot))
            return false;

        var native = Host();
        IReviewHost host = native;
        try
        {
            if (host.Read() != Snapshot.Text || !host.Select(start, end) || !host.HasSelection(start, end))
                return false;
            native.ScrollDocumentSelection();
            return host.HasSelection(start, end);
        }
        catch (COMException) { return false; }
    }

    private NativeEditHost Host() => new(Snapshot, allowMultiline: false, notepadDocument: true);
}
