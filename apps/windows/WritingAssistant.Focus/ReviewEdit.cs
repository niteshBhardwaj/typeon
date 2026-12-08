using System.Runtime.InteropServices;

namespace WritingAssistant.Focus;

public enum EditOutcome
{
    Applied,
    AlreadyUsed,
    Stale,
    Unavailable,
    Unconfirmed,
}

public sealed record NotepadAcceptedEdit(string Text, int ReplacementEnd, bool IsDocument);

public sealed class ReviewEdit(FocusedParagraph snapshot, int start, int end, string original, string replacement,
    (int Start, int End)? intendedSelection = null)
{
    private int used;
    private int revoked;

    public FocusedParagraph Snapshot => snapshot;
    public string Original => original;
    public string Replacement => replacement;
    public NotepadAcceptedEdit? NotepadAcceptance { get; private set; }
    internal bool AllowMultiline { get; init; }
    internal bool WholeNotepadDocument { get; init; }
    internal bool RequirePlainText { get; init; }

    public void Revoke() => Volatile.Write(ref revoked, 1);

    public EditOutcome Apply()
    {
        if (snapshot.CopyOnly)
            return EditOutcome.Unavailable;

        bool focused = WholeNotepadDocument || snapshot.NotepadCaret is not null
            ? NativeEditHost.WaitForNotepadEditorFocus(snapshot)
            : NativeEditHost.WaitForEditorFocus(snapshot);
        if (!focused)
            return EditOutcome.Stale;

        if (snapshot.Outlook is { } outlook)
        {
            OutlookDraft.OutlookReview? review = null;
            try
            {
                review = new(outlook, snapshot);
                return Apply(review);
            }
            catch (Exception error) when (OutlookDraft.IsProviderFailure(error))
            {
                return review?.Dispatched == true ? EditOutcome.Unconfirmed : EditOutcome.Unavailable;
            }
        }

        var host = new NativeEditHost(snapshot, AllowMultiline, WholeNotepadDocument, RequirePlainText,
            WholeNotepadDocument ? intendedSelection : null);
        try
        {
            return Apply(host);
        }
        catch (COMException)
        {
            return host.ReplaceDispatched ? EditOutcome.Unconfirmed : EditOutcome.Unavailable;
        }
    }

    internal EditOutcome Apply(IReviewHost host)
    {
        if (snapshot.CopyOnly)
            return EditOutcome.Unavailable;

        if (Interlocked.Exchange(ref used, 1) != 0)
            return EditOutcome.AlreadyUsed;
        if (!IsCurrent() || start < 0 || end <= start || end > snapshot.Text.Length ||
            !snapshot.Text.AsSpan(start, end - start).SequenceEqual(original))
            return EditOutcome.Stale;
        if (AllowMultiline && snapshot.Text.Length - original.Length + replacement.Length > NativeEditHost.MaxLength)
            return EditOutcome.Unavailable;
        if (WholeNotepadDocument && snapshot.Text.Length - original.Length + replacement.Length > NotepadDocument.MaximumLength)
            return EditOutcome.Unavailable;

        string? current = host.Read();
        if (current is null)
            return EditOutcome.Unavailable;
        if (current != snapshot.Text || !IsCurrent() ||
            (intendedSelection is { } selection && !host.HasSelection(selection.Start, selection.End)))
            return EditOutcome.Stale;

        if (!host.Select(start, end))
            return EditOutcome.Unavailable;
        if (!IsCurrent() || host.Read() != snapshot.Text || !host.HasSelection(start, end) || !IsCurrent())
            return EditOutcome.Stale;

        string expected = string.Concat(snapshot.Text.AsSpan(0, start), replacement, snapshot.Text.AsSpan(end));
        // A timed-out native call may already have been dispatched. Always read back and never retry it.
        host.Replace(replacement);
        if (host.Read() != expected)
            return EditOutcome.Unconfirmed;
        if (WholeNotepadDocument || snapshot.NotepadCaret is not null)
            NotepadAcceptance = new(expected, start + replacement.Length, WholeNotepadDocument);
        return EditOutcome.Applied;

        bool IsCurrent() => Volatile.Read(ref revoked) == 0 && host.IsCurrent;
    }
}

internal interface IReviewHost
{
    bool IsCurrent { get; }
    string? Read();
    bool Select(int start, int end);
    bool HasSelection(int start, int end);
    void Replace(string replacement);
}
