using System.Diagnostics;
using WritingAssistant.Engine;
using WritingAssistant.Focus;

namespace WritingAssistant;

internal sealed record NotepadDismissRequest(Suggestion Issue, string Text, bool IsDocument);

public sealed partial class MainWindow
{
    private long notepadJumpRequest;
    private NotepadIssueJump? pendingNotepadIssueJump;

    private void CancelNotepadIssueJump()
    {
        Interlocked.Increment(ref notepadJumpRequest);
        pendingNotepadIssueJump = null;
    }

    private async Task RequestNotepadIssueJump(bool forward, bool undoDismissal = false)
    {
        CancelNotepadIssueJump();
        if (!CanInspectApps)
            return;

        pendingInlineShortcut = null;
        pendingDocumentShortcut = null;
        pendingKeyboardReview = null;
        long request = notepadJumpRequest;
        var editor = NativeEditHost.GetFocusedNotepadEditor();
        if (editor is null && reviewedParagraph is { NotepadCaret: not null } reviewed)
        {
            if (undoDismissal && !TryUpdateDismissalHistory(() =>
                dismissedDocument.HasInlineDismissal(reviewed, NotepadHistoryScope(writingSnapshot))))
                return;

            bool returned = false;
            await reviewDispatcher.Run(card => returned = card.TryReturnFromInline(reviewed));
            if (!returned || !await Task.Run(() => NativeEditHost.WaitForNotepadEditorFocus(reviewed)))
                return;
            editor = (reviewed.Field.Window, reviewed.NativeWindow);
        }

        if (request != notepadJumpRequest || !CanInspectApps || editor is not { } focused ||
            !NativeEditHost.IsEditorActive(focused.Window, focused.Editor) ||
            NativeEditHost.CaptureNotepadCaret(focused.Window, focused.Editor) is not int caret)
            return;

        pendingNotepadIssueJump = new(request, focused.Window, focused.Editor, caret, forward, Stopwatch.GetTimestamp(),
            UndoDismissal: undoDismissal);
        if (!undoDismissal && currentParagraph is { } paragraph && currentTarget is { } target && markedNotepadDocument is { } marks &&
            TryJumpToNotepadIssue(paragraph, target, marks))
            return;
        focusMonitor.Invalidate();
    }

    private Action<NotepadAcceptedEdit>? ContinueNotepadReview(FocusedParagraph origin, FocusedTarget target, long review)
    {
        if (!inlineJumpOption.ContinueAfterAccept || underline is null || !ChecksNotepadDocument(origin, target))
            return null;

        var queue = DispatcherQueue;
        long navigation = notepadJumpRequest;
        return accepted => queue.TryEnqueue(() =>
        {
            if (inlineJumpOption.ContinueAfterAccept && StartNotepadAdvance(origin, target, review, navigation, accepted: accepted))
                trace?.Review("ReviewContinueAfterAccept", origin);
        });
    }

    private Action<NotepadDismissRequest>? DismissAndContinueNotepadReview(FocusedParagraph origin, FocusedTarget target, long review)
    {
        if (underline is null || !ChecksNotepadDocument(origin, target))
            return null;

        var queue = DispatcherQueue;
        long navigation = notepadJumpRequest;
        return dismissed => queue.TryEnqueue(async () =>
        {
            if (review != reviewRequest || navigation != notepadJumpRequest || !CanInspectTarget(target))
                return;
            if (NativeEditHost.IsActive(origin) || await Task.Run(() => NativeEditHost.WaitForNotepadEditorFocus(origin)))
                StartNotepadAdvance(origin, target, review, navigation, dismissal: dismissed);
        });
    }

    private bool StartNotepadAdvance(FocusedParagraph origin, FocusedTarget target, long review, long navigation,
        NotepadAcceptedEdit? accepted = null, NotepadDismissRequest? dismissal = null)
    {
        if (review != reviewRequest || navigation != notepadJumpRequest || reviewedParagraph is not null ||
            !CanInspectTarget(target) || !NativeEditHost.IsActive(origin) ||
            NativeEditHost.CaptureNotepadCaret(origin.Field.Window, origin.NativeWindow) is not int caret ||
            dismissal is { IsDocument: false } && caret != origin.NotepadCaret)
            return false;

        CancelNotepadIssueJump();
        pendingNotepadIssueJump = new(notepadJumpRequest, origin.Field.Window, origin.NativeWindow, caret,
            Forward: true, RequestedAt: Stopwatch.GetTimestamp(), Accepted: accepted, Dismissal: dismissal);
        focusMonitor.Invalidate();
        return true;
    }

    private Suggestion[] UpdateNotepadInlineDismissals(FocusedParagraph origin, FocusedTarget target, FocusedParagraph document,
        Suggestion[] all, Suggestion[] visible, string historyScope)
    {
        if (pendingNotepadIssueJump is not { } jump || jump.Dismissal is null && !jump.UndoDismissal ||
            Stopwatch.GetElapsedTime(jump.RequestedAt) > TimeSpan.FromSeconds(2) ||
            jump.Window != origin.Field.Window || jump.Editor != origin.NativeWindow || jump.Caret != origin.NotepadCaret)
            return visible;

        bool current = false;
        focusMonitor.UseCurrentRevision(origin.Revision, () => current = true);
        if (!current)
            return visible;
        if (!CanInspectTarget(target) || !NativeEditHost.IsActive(origin) ||
            NativeEditHost.CaptureNotepadCaret(jump.Window, jump.Editor) != jump.Caret)
        {
            CancelNotepadIssueJump();
            return visible;
        }

        if (jump.UndoDismissal)
            return RestoreNotepadIssue(origin, document, all, visible, historyScope, jump);

        var dismissal = jump.Dismissal!;
        int? offset = dismissal.IsDocument ? (dismissal.Text == document.Text ? 0 : null) :
            origin.Text == dismissal.Text ? CurrentNotepadParagraphStart(origin, document.Text) : null;
        var issue = dismissal.Issue;
        var finding = offset is int start ? visible.FirstOrDefault(item => item.Start == start + issue.Start &&
            item.End == start + issue.End && item.Original == issue.Original && item.RuleId == issue.RuleId) : null;
        if (finding is null || !TryUpdateDismissalHistory(() =>
            dismissedDocument.DismissInline(document, historyScope, finding.OccurrenceId)))
        {
            CancelNotepadIssueJump();
            return visible;
        }

        pendingNotepadIssueJump = jump with { Dismissal = null, DismissedStart = finding.Start };
        trace?.Review("NotepadIssueDismissed", origin);
        return visible.Where(item => item.OccurrenceId != finding.OccurrenceId).ToArray();
    }

    private Suggestion[] RestoreNotepadIssue(FocusedParagraph origin, FocusedParagraph document, Suggestion[] all,
        Suggestion[] visible, string historyScope, NotepadIssueJump jump)
    {
        string? restored = null;
        if (!TryUpdateDismissalHistory(() =>
            (restored = dismissedDocument.UndoInline(document, historyScope, all.Select(item => item.OccurrenceId))) is not null))
        {
            CancelNotepadIssueJump();
            return visible;
        }

        var issue = all.First(item => item.OccurrenceId == restored);
        pendingNotepadIssueJump = jump with { UndoDismissal = false, RestoredIssue = new(issue.Start, issue.End, issue.Original) };
        trace?.Review("NotepadInlineDismissalUndone", origin);
        return visible.Where(item => item.OccurrenceId != restored).Append(issue).OrderBy(item => item.Start).ToArray();
    }

    private bool TryJumpToNotepadIssue(FocusedParagraph origin, FocusedTarget target, NotepadMarks marks)
    {
        if (pendingNotepadIssueJump is not { Dismissal: null, UndoDismissal: false } jump ||
            Stopwatch.GetElapsedTime(jump.RequestedAt) > TimeSpan.FromSeconds(2) ||
            jump.Window != origin.Field.Window || jump.Editor != origin.NativeWindow || jump.Caret != origin.NotepadCaret ||
            marks.Document.Field != origin.Field || marks.Document.Revision != origin.Revision ||
            !ChecksNotepadDocument(origin, target) || !CanInspectTarget(target))
            return false;

        bool current = false;
        focusMonitor.UseCurrentRevision(origin.Revision, () => current = true);
        if (!current)
            return false;

        pendingNotepadIssueJump = null;
        if (jump.Accepted is { } accepted && !IsAtAcceptedEdit(origin, marks.Document.Text, jump.Caret, accepted))
            return true;

        if ((jump.RestoredIssue ?? NotepadDocument.FindAdjacentIssue(marks.Spans, jump.DismissedStart ?? jump.Caret,
            jump.Forward, includeCaret: jump.Accepted is not null)) is { } issue)
            _ = MoveToNotepadIssue(origin, target, marks.Source, jump, issue);
        return true;
    }

    private static bool IsAtAcceptedEdit(FocusedParagraph origin, string document, int caret, NotepadAcceptedEdit accepted) =>
        accepted.IsDocument ? document == accepted.Text && caret == accepted.ReplacementEnd :
        origin.Text == accepted.Text && CurrentNotepadParagraphStart(origin, document) is int start &&
            caret == start + accepted.ReplacementEnd;

    private async Task MoveToNotepadIssue(FocusedParagraph origin, FocusedTarget target, NotepadDocument document,
        NotepadIssueJump jump, UnderlineSpan issue)
    {
        bool Allowed()
        {
            bool current = false;
            focusMonitor.UseCurrentRevision(origin.Revision, () =>
                current = jump.Request == Volatile.Read(ref notepadJumpRequest) && ManagedTargetAllowed(target));
            return current;
        }

        if (!await Task.Run(() => document.MoveCaret(issue, jump.Caret, Allowed)))
            return;

        trace?.Policy("NotepadIssueJumped", $"direction={(jump.Forward ? "next" : "previous")}; offset={issue.Start}");
        if (jump.Request != notepadJumpRequest)
            return;

        if ((inlineJumpOption.OpenReplacements || jump.DismissedStart is not null || jump.RestoredIssue is not null ||
            jump.Accepted is not null && inlineJumpOption.ContinueAfterAccept) &&
            underline is not null && CanInspectTarget(target))
            pendingInlineShortcut = new(jump.Window, jump.Editor, issue.Start, Stopwatch.GetTimestamp(), (document.Snapshot.Text, issue));
        focusMonitor.Invalidate();
    }

    private sealed record NotepadIssueJump(long Request, HostWindow Window, nint Editor, int Caret, bool Forward,
        long RequestedAt, NotepadAcceptedEdit? Accepted = null, NotepadDismissRequest? Dismissal = null, int? DismissedStart = null,
        bool UndoDismissal = false, UnderlineSpan? RestoredIssue = null);
}
