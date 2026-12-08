using System.ComponentModel;
using System.Runtime.InteropServices;
using TypeOn.Preferences;
using WritingAssistant.Engine;
using WritingAssistant.Focus;

namespace WritingAssistant;

public sealed partial class MainWindow
{
    private CancellationTokenSource? notepadUnderlineCheck;
    private NotepadMarks? markedNotepadDocument;
    private long? notepadParagraphCountRevision;

    private static bool ChecksNotepadDocument(FocusedParagraph paragraph, FocusedTarget target) =>
        paragraph.NativeWindow != 0 && paragraph.Field == target.Field && target.Executable.Equals("notepad", StringComparison.OrdinalIgnoreCase);

    private void CancelNotepadUnderlines(bool keepMarks = false)
    {
        notepadUnderlineCheck?.Cancel();
        notepadUnderlineCheck = null;
        notepadParagraphCountRevision = null;
        if (!keepMarks)
            markedNotepadDocument = null;
    }

    private async Task CheckNotepadUnderlines(FocusedParagraph origin, FocusedTarget target)
    {
        CancelNotepadUnderlines(keepMarks: markedNotepadDocument is { } previous && previous.Document.Field == origin.Field &&
            previous.Document.NativeWindow == origin.NativeWindow);
        using var run = new CancellationTokenSource();
        notepadUnderlineCheck = run;
        var settings = writingSnapshot;
        var redact = Volatile.Read(ref workAccess).Redact;
        var hiddenHere = dismissed.Get(origin)?.ToHashSet(StringComparer.Ordinal);
        string historyScope = NotepadHistoryScope(settings);
        try
        {
            // Leave the existing paragraph check responsive and wait for a pause in typing before reading the draft.
            await Task.Delay(TimeSpan.FromMilliseconds(180), run.Token);
            if (!CanInspectTarget(target)) return;
            var result = await Task.Run(async () =>
            {
                bool current = false;
                focusMonitor.UseCurrentRevision(origin.Revision, () => current = !run.IsCancellationRequested);
                if (!current || !ManagedTargetAllowed(target) || NotepadDocument.Capture(origin, out _) is not { } document)
                    return (Document: (NotepadDocument?)null, Review: (DocumentReview?)null, Guide: (GuideFinding?)null,
                        All: Array.Empty<Suggestion>(), Visible: Array.Empty<Suggestion>());
                run.Token.ThrowIfCancellationRequested();
                var snapshot = document.Snapshot;
                var checkedDocument = await AnalyzeNotepadDocument(snapshot, settings, redact).ConfigureAwait(false);
                run.Token.ThrowIfCancellationRequested();
                var findings = checkedDocument.Review.Findings;
                var history = dismissedDocument.Read(snapshot, historyScope, findings.Select(item => item.Suggestion.OccurrenceId));
                int? lineStart = CurrentNotepadParagraphStart(origin, snapshot.Text);
                var all = findings.Select(item => item.Suggestion).ToArray();
                var visible = all.Where(item => !history.Hidden.Contains(item.OccurrenceId) && !LocallyDismissed(item)).ToArray();
                return (Document: (NotepadDocument?)document, Review: (DocumentReview?)checkedDocument.Review,
                    Guide: checkedDocument.Guide, All: all, Visible: visible);

                bool LocallyDismissed(Suggestion item) => hiddenHere is not null && lineStart is int start &&
                    item.Start >= start && item.End <= start + origin.Text.Length &&
                    hiddenHere.Contains(FormattableString.Invariant($"{item.RuleId}:{item.Start - start}"));
            }, run.Token);

            if (!ReferenceEquals(notepadUnderlineCheck, run) || settings.Version != writingSnapshot.Version ||
                redact != Volatile.Read(ref workAccess).Redact || !CanInspectTarget(target))
                return;
            var visible = result.Document is { } checkedDocument ?
                UpdateNotepadInlineDismissals(origin, target, checkedDocument.Snapshot, result.All, result.Visible, historyScope) : result.Visible;
            focusMonitor.UseCurrentRevision(origin.Revision, () =>
            {
                if (result.Document is { } documentResult && result.Review is { } review)
                {
                    HideDismissedNotepadParagraphSuggestions(origin, documentResult.Snapshot.Text, result.All.Except(visible));
                    var spans = UnderlineSpans(visible);
                    markedNotepadDocument = new(origin, documentResult, spans, review, result.Guide, settings.Version, redact);
                    focusMonitor.TrackUnderlines(origin.Revision, origin.Field.RuntimeId, spans, documentResult.Snapshot.Text,
                        locateCaret: WantsInlineAtCaret(origin), notepadEditor: (origin.Field, origin.NativeWindow));
                    bool tone = candidate is { } current && current.Snapshot.Revision == origin.Revision && current.Tones.Length > 0;
                    badge?.SetAnalysis(origin.Field, spans.Length, tone, documentTotal: true);
                    UpdateFloatingLauncher();
                    showingAnalysis = true;
                    FocusStatus.Text = spans.Length == 1 ? "1 suggestion in this Notepad draft." :
                        $"{spans.Length} suggestions in this Notepad draft.";
                    trace?.Policy("NotepadDocumentUnderlines", $"suggestions={spans.Length}");
                }
                else
                    ShowNotepadParagraphCount(origin);
            });
            if (markedNotepadDocument is { } marks)
                TryJumpToNotepadIssue(origin, target, marks);
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested) { }
        catch (Exception error) when (IsPreferenceError(error) || error is InvalidOperationException or InvalidDataException or
            COMException or Win32Exception or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or NotSupportedException)
        {
            trace?.Policy("NotepadDocumentUnderlinesUnavailable", error.GetType().Name);
            if (ReferenceEquals(notepadUnderlineCheck, run) && CanInspectTarget(target))
                focusMonitor.UseCurrentRevision(origin.Revision, () => ShowNotepadParagraphCount(origin));
        }
        finally
        {
            if (ReferenceEquals(notepadUnderlineCheck, run)) notepadUnderlineCheck = null;
        }
    }

    private void ShowNotepadParagraphCount(FocusedParagraph origin)
    {
        markedNotepadDocument = null;
        if (candidate is { } current && current.Snapshot.Revision == origin.Revision && current.Snapshot.Field == origin.Field)
        {
            notepadParagraphCountRevision = origin.Revision;
            badge?.SetAnalysis(origin.Field, current.Suggestions.Length, current.Tones.Length > 0);
            UpdateFloatingLauncher();
            TrackParagraphUnderlines(origin, current.Suggestions);
            showingAnalysis = true;
            FocusStatus.Text = current.Suggestions.Length switch
            {
                0 => "No suggestions in the active field.",
                1 => "1 suggestion in the active field.",
                int count => $"{count} suggestions in the active field.",
            };
        }
    }

    private void TrackParagraphUnderlines(FocusedParagraph paragraph, Suggestion[] suggestions) =>
        focusMonitor.TrackUnderlines(paragraph.Revision, paragraph.Field.RuntimeId, UnderlineSpans(suggestions),
            locateCaret: WantsInlineAtCaret(paragraph));

    private static UnderlineSpan[] UnderlineSpans(Suggestion[] suggestions) =>
        suggestions.Select(item => new UnderlineSpan(item.Start, item.End, item.Original, item.Category)).ToArray();

    private void HideDismissedNotepadParagraphSuggestions(FocusedParagraph origin, string document, IEnumerable<Suggestion> hidden)
    {
        if (candidate is not { } item || item.Snapshot.Revision != origin.Revision || item.Snapshot.Field != origin.Field ||
            CurrentNotepadParagraphStart(origin, document) is not int start)
            return;

        var hiddenOccurrences = hidden.Select(suggestion => (suggestion.RuleId, suggestion.Start - start)).ToHashSet();
        if (hiddenOccurrences.Count > 0)
            candidate = item with { Suggestions = item.Suggestions.Where(suggestion =>
                !hiddenOccurrences.Contains((suggestion.RuleId, suggestion.Start))).ToArray() };
    }

    private static int? CurrentNotepadParagraphStart(FocusedParagraph paragraph, string document)
    {
        if (paragraph.Text.Length == 0 || paragraph.NotepadCaret is not int caret || caret < 0 || caret > document.Length)
            return null;
        int start = caret;
        while (start > 0 && document[start - 1] is not ('\r' or '\n' or '\u2028' or '\u2029')) start--;
        return document.AsSpan(start).StartsWith(paragraph.Text, StringComparison.Ordinal) ? start : null;
    }

    private sealed record NotepadMark(NotepadMarks Marks, UnderlineSpan Span, System.Drawing.Rectangle Anchor, bool Pointer);
    private sealed record NotepadMarks(FocusedParagraph Origin, NotepadDocument Source, UnderlineSpan[] Spans,
        DocumentReview Review, GuideFinding? Guide, ulong SettingsVersion, SensitiveData Redaction)
    {
        public FocusedParagraph Document => Source.Snapshot;
        public int Count => Spans.Length;
    }
}
