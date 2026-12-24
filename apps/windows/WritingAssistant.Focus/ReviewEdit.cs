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
    public bool RequiresCopy => NeedsCopy(snapshot, start, end, replacement) ||
        (AllowMultiline && snapshot.Formatting is not null && intendedSelection != (start, end));

    public static bool NeedsCopy(FocusedParagraph paragraph, int from, int to, string text) =>
        paragraph.CopyOnly || paragraph.Formatting is { } runs &&
        (!runs.Includes(from, to) || !RichEditRuns.SimpleText(text));
    public string? ComposerFailureHint { get; private set; }
    public NotepadAcceptedEdit? NotepadAcceptance { get; private set; }
    internal bool AllowMultiline { get; init; }
    internal bool WholeNotepadDocument { get; init; }
    internal bool RequirePlainText { get; init; }

    public void Revoke() => Volatile.Write(ref revoked, 1);

    public EditOutcome Apply() => ApplyCore(false);

    public Task<EditOutcome> ApplyFromReviewAsync(Func<bool>? permitted = null)
    {
        if (!snapshot.UsesComposerPaste)
            return Task.Run(() => permitted?.Invoke() != false ? ApplyCore(false, permitted) : EditOutcome.Stale);
        return RunPasteAsync(() => permitted?.Invoke() != false ? CopyAndReplace(permitted) : EditOutcome.Stale);
    }

    internal static Task<EditOutcome> RunPasteAsync(Func<EditOutcome> paste)
    {
        // WinRT clipboard calls need an OLE-initialized STA. Keep UIA and
        // editor waits off both the review and the main dispatcher threads.
        var result = new TaskCompletionSource<EditOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            if (OleInitialize(0) < 0)
            {
                result.TrySetResult(EditOutcome.Unavailable);
                return;
            }
            try { result.TrySetResult(paste()); }
            catch (Exception error) { result.TrySetException(error); }
            finally { OleUninitialize(); }
        }) { IsBackground = true, Name = "TypeOn composer paste" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        return result.Task;
    }

    [DllImport("ole32.dll")] private static extern int OleInitialize(nint reserved);
    [DllImport("ole32.dll")] private static extern void OleUninitialize();

    private EditOutcome CopyAndReplace(Func<bool>? permitted)
    {
        if (!snapshot.UsesComposerPaste || snapshot.CopyOnly || Volatile.Read(ref used) != 0 ||
            Volatile.Read(ref revoked) != 0 || string.IsNullOrEmpty(replacement) || replacement.Contains('\0') ||
            snapshot.ComposerText.Length - original.Length + replacement.Length > NativeEditHost.MaxDocumentLength)
            return EditOutcome.Unavailable;
        return ApplyCore(true, permitted);
    }

    private EditOutcome ApplyCore(bool copyRequested, Func<bool>? permitted = null)
    {
        if (RequiresCopy)
            return EditOutcome.Unavailable;

        bool focused = WholeNotepadDocument || snapshot.NotepadCaret is not null
            ? NativeEditHost.WaitForNotepadEditorFocus(snapshot)
            : NativeEditHost.WaitForEditorFocus(snapshot);
        if (!focused)
            return EditOutcome.Stale;
        if (Volatile.Read(ref revoked) != 0 || permitted?.Invoke() == false)
            return EditOutcome.Stale;

        if (snapshot.UsesComposerPaste)
        {
            if (!copyRequested)
                return EditOutcome.Unavailable;
            ComposerEdit? composer = null;
            try
            {
                composer = new(snapshot, () => Volatile.Read(ref revoked) == 0 && permitted?.Invoke() != false, intendedSelection);
                return Apply(composer, permitted);
            }
            catch (Exception error) when (FocusMonitor.IsProviderFailure(error))
            {
                return composer?.Dispatched == true ? EditOutcome.Unconfirmed : EditOutcome.Unavailable;
            }
            finally
            {
                if (composer is { Dispatched: false })
                    ComposerFailureHint = composer.FailureHint;
            }
        }

        if (snapshot.Outlook is { } outlook)
        {
            OutlookDraft.OutlookReview? review = null;
            try
            {
                review = new(outlook, snapshot);
                return Apply(review, permitted);
            }
            catch (Exception error) when (OutlookDraft.IsProviderFailure(error))
            {
                return review?.Dispatched == true ? EditOutcome.Unconfirmed : EditOutcome.Unavailable;
            }
        }

        var host = new NativeEditHost(snapshot, AllowMultiline || snapshot.NativeParagraphStart is not null,
            WholeNotepadDocument, RequirePlainText,
            WholeNotepadDocument ? intendedSelection : null);
        try
        {
            return Apply(host, permitted);
        }
        catch (Exception error) when (FocusMonitor.IsProviderFailure(error))
        {
            return host.ReplaceDispatched ? EditOutcome.Unconfirmed : EditOutcome.Unavailable;
        }
    }

    internal EditOutcome Apply(IReviewHost host, Func<bool>? permitted = null)
    {
        if (RequiresCopy)
            return EditOutcome.Unavailable;

        if (Interlocked.Exchange(ref used, 1) != 0)
            return EditOutcome.AlreadyUsed;
        if (!IsCurrent() || start < 0 || end <= start || end > snapshot.Text.Length ||
            !snapshot.Text.AsSpan(start, end - start).SequenceEqual(original))
            return EditOutcome.Stale;
        if (AllowMultiline && snapshot.Text.Length - original.Length + replacement.Length > NativeEditHost.MaxDocumentLength)
            return EditOutcome.Unavailable;
        if (WholeNotepadDocument && snapshot.Text.Length - original.Length + replacement.Length > NotepadDocument.MaximumLength)
            return EditOutcome.Unavailable;

        string? current = host.Read();
        if (current is null)
            return EditOutcome.Unavailable;
        int from = start, to = end;
        if (snapshot.UsesComposerPaste && snapshot.Excerpt is { } excerpt)
        {
            if (current != excerpt.Draft || snapshot.Text != excerpt.Text)
                return EditOutcome.Stale;
            from += excerpt.Start;
            to += excerpt.Start;
        }
        else if (!AllowMultiline && snapshot.NativeParagraphStart is int offset)
        {
            if (host is not NativeEditHost native ||
                !NativeEditHost.ParagraphMatches(snapshot, current, native.ReadSimpleSelection()))
                return EditOutcome.Stale;
            if (current.Length - original.Length + replacement.Length > NativeEditHost.MaxDocumentLength)
                return EditOutcome.Unavailable;
            int origin = offset + (snapshot.Excerpt?.Start ?? 0);
            from += origin;
            to += origin;
        }
        else if (snapshot.Excerpt is not null || current != snapshot.Text)
            return EditOutcome.Stale;
        if (!IsCurrent() || (intendedSelection is { } selection && !host.HasSelection(selection.Start, selection.End)))
            return EditOutcome.Stale;

        if (!Allowed())
            return EditOutcome.Stale;
        if (!host.Select(from, to))
            return EditOutcome.Unavailable;
        if (!IsCurrent() || host.Read() != current || !Allowed() || !host.HasSelection(from, to) || !IsCurrent())
            return EditOutcome.Stale;

        string inserted = host is NativeEditHost editor ? editor.EditorText(replacement) : replacement;
        if (!Allowed())
            return EditOutcome.Stale;
        // A timed-out call may already have been dispatched. Verify only
        // while access is still valid and never retry the edit.
        host.Replace(inserted);
        if (host is ComposerEdit { Dispatched: false } or NativeEditHost { ReplaceDispatched: false })
            return EditOutcome.Unavailable;
        if (!Allowed())
            return EditOutcome.Unconfirmed;
        if (host is ComposerEdit composer)
            return composer.ConfirmedText is not null ? EditOutcome.Applied : EditOutcome.Unconfirmed;
        string? actual = host.Read();
        if (snapshot.UsesComposerPaste)
            return ComposerEdit.ConfirmedPaste(current, (from, to), inserted, actual)
                ? EditOutcome.Applied : EditOutcome.Unconfirmed;
        string expected = string.Concat(current.AsSpan(0, from), inserted, current.AsSpan(to));
        if (actual != expected) return EditOutcome.Unconfirmed;
        if (WholeNotepadDocument || snapshot.NotepadCaret is not null)
            NotepadAcceptance = new(expected, start + replacement.Length, WholeNotepadDocument);
        return EditOutcome.Applied;

        // Editor calls can block while the review is cancelled or policy changes.
        bool Allowed() => Volatile.Read(ref revoked) == 0 && permitted?.Invoke() != false;
        bool IsCurrent() => Allowed() && host.IsCurrent && Allowed();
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
