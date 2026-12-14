using System.Diagnostics;
using WritingAssistant.Focus;

namespace WritingAssistant;

public sealed partial class MainWindow
{
    private InlineShortcutRequest? pendingInlineShortcut;

    private sealed record InlineShortcutRequest(HostWindow Window, nint Editor, int? NotepadCaret, long Input,
        (string DocumentText, UnderlineSpan Span)? JumpedIssue = null);

    private void RequestInlineShortcut()
    {
        CancelNotepadIssueJump();
        pendingInlineShortcut = null;
        if (!CanInspectApps || underline is null || NativeEditHost.GetForegroundEditor() is not { } focused ||
            focused.Window.ProcessId == Environment.ProcessId)
            return;

        // Refresh even if the provider hasn't reported the last caret movement or native Undo yet.
        pendingDocumentShortcut = null;
        pendingKeyboardReview = null;
        pendingInlineShortcut = new(focused.Window, focused.Editor, NativeEditHost.CaptureNotepadCaret(focused.Window, focused.Editor),
            Stopwatch.GetTimestamp());
        focusMonitor.Invalidate();
    }

    private bool WantsInlineAtCaret(FocusedParagraph paragraph) => pendingInlineShortcut is { } pending &&
        Stopwatch.GetElapsedTime(pending.Input) <= TimeSpan.FromSeconds(2) && paragraph.Field.Window == pending.Window &&
        (paragraph.NativeWindow == 0 || paragraph.NativeWindow == pending.Window.Handle || paragraph.NativeWindow == pending.Editor);

    private void OpenInlineFromShortcut(UnderlineGeometry geometry)
    {
        if (geometry.CaretOffset is null || underline?.IsScrollSettling == true || pendingInlineShortcut is not { } pending ||
            currentParagraph is not { } paragraph || paragraph.Revision != geometry.Revision || paragraph.Field != geometry.Field ||
            !WantsInlineAtCaret(paragraph) || pending.JumpedIssue is not null && !geometry.IsDocument)
            return;

        if (!NativeEditHost.IsEditorActive(pending.Window, pending.Editor) || currentTarget is not { } target ||
            target.Field != paragraph.Field || !CanInspectTarget(target) ||
            (ChecksNotepadDocument(paragraph, target) && (pending.NotepadCaret is null || paragraph.NotepadCaret != pending.NotepadCaret ||
                NativeEditHost.CaptureNotepadCaret(pending.Window, pending.Editor) != pending.NotepadCaret)))
        {
            pendingInlineShortcut = null;
            return;
        }

        if (underline?.AtCaret(geometry) is not { } hit)
        {
            if (geometry.IsDocument || !ChecksNotepadDocument(paragraph, target))
                pendingInlineShortcut = null;
            return;
        }

        pendingInlineShortcut = null;
        if (pending.JumpedIssue is { } jumped && (hit.Span != jumped.Span || markedNotepadDocument?.Document.Text != jumped.DocumentText))
            return;

        TryOpenReview(pending.JumpedIssue is null ? "InlineShortcut" : "InlineAfterJump", input: pending.Input, underlineHit: hit);
    }
}
