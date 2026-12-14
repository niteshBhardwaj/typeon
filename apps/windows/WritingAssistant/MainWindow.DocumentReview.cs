using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using TypeOn.Preferences;
using WritingAssistant.Badge;
using WritingAssistant.Engine;
using WritingAssistant.Focus;

namespace WritingAssistant;

public sealed partial class MainWindow
{
    private readonly NotepadDismissalHistory dismissedDocument;
    private FocusedTarget? documentReviewTarget;
    private (FocusedTarget Target, nint Editor)? editedNotepadDocument;
    private (FocusedTarget Target, nint Editor, long Input)? pendingKeyboardReview;
    private (HostWindow Window, nint Editor, long Input)? pendingDocumentShortcut;

    private bool TryUpdateDismissalHistory(Func<bool> update)
    {
        try { return update(); }
        catch (Exception error) when (IsPreferenceError(error))
        {
            trace?.Policy("NotepadDismissalsUnavailable", error.GetType().Name);
            return false;
        }
    }

    private void RequestDocumentShortcut()
    {
        if (!CanInspectApps || NativeEditHost.GetFocusedNotepadEditor() is not { } editor)
            return;

        // The shortcut may arrive before the focus event for a tab switch or an Undo.
        // Bind it to the native editor focused at keypress and request a fresh, policy-checked capture.
        pendingKeyboardReview = null;
        CloseReview(restoreEditor: false);
        pendingDocumentShortcut = (editor.Window, editor.Editor, Stopwatch.GetTimestamp());
        focusMonitor.Invalidate();
    }

    private void OpenDocumentFromShortcut(FocusObservation observation)
    {
        if (pendingDocumentShortcut is not { } pending)
            return;

        if (Stopwatch.GetElapsedTime(pending.Input) > TimeSpan.FromSeconds(2) ||
            (observation.Window is { } window && window != pending.Window) ||
            !NativeEditHost.IsEditorActive(pending.Window, pending.Editor) ||
            observation.State is FocusState.Excluded or FocusState.Protected or FocusState.Disabled)
        {
            pendingDocumentShortcut = null;
            return;
        }

        if (observation.Paragraph is not { } origin)
            return;
        pendingDocumentShortcut = null;
        if (origin.NativeWindow != pending.Editor || origin.Field.Window != pending.Window ||
            currentTarget is not { } target || target.Field != origin.Field || !CanInspectTarget(target))
            return;

        trace?.Review("ReviewInputDocumentShortcut", origin, pending.Input);
        _ = OpenDocumentReview(origin, target);
    }

    private bool RefreshNotepadReview()
    {
        if (editedNotepadDocument is not { } document || reviewedParagraph is not null ||
            !CanInspectTarget(document.Target) || !NativeEditHost.IsEditorActive(document.Target.Field.Window, document.Editor))
            return false;

        // Native Undo can happen before Notepad sends its next text event. Wait for a new
        // capture of this editor instead of opening a cached suggestion or bringing TypeOn forward.
        pendingKeyboardReview = (document.Target, document.Editor, Stopwatch.GetTimestamp());
        trace?.Policy("ReviewNotepadRefreshRequested");
        focusMonitor.Invalidate();
        return true;
    }

    private bool RefreshActiveReview()
    {
        // A provider can revoke the revision between painting the mark and
        // receiving the hotkey. Recheck the same field before opening it.
        var last = currentParagraph ?? previousSnippetParagraph;
        if (last is null || currentTarget is not { } target || target.Field != last.Field ||
            !CanInspectTarget(target) || !NativeEditHost.IsActive(last))
            return false;
        pendingKeyboardReview = (target, last.NativeWindow, Stopwatch.GetTimestamp());
        trace?.Policy("ReviewRefreshRequested");
        focusMonitor.Invalidate();
        return true;
    }

    private void CancelKeyboardReviewOnFocusChange(FocusObservation observation)
    {
        if (pendingKeyboardReview is { } pending && (observation.Window != pending.Target.Field.Window ||
            (observation.Paragraph is { } paragraph && paragraph.Field != pending.Target.Field) ||
            !NativeEditHost.IsEditorActive(pending.Target.Field.Window, pending.Editor)))
            pendingKeyboardReview = null;
    }

    private void OpenRefreshedKeyboardReview()
    {
        if (pendingKeyboardReview is not { } pending)
            return;

        pendingKeyboardReview = null;
        if (Stopwatch.GetElapsedTime(pending.Input) > TimeSpan.FromSeconds(2) ||
            currentParagraph is not { } paragraph || paragraph.Field != pending.Target.Field ||
            paragraph.NativeWindow != pending.Editor || !NativeEditHost.IsActive(paragraph))
            return;

        editedNotepadDocument = null;
        if (!TryOpenReview("Keyboard", input: pending.Input))
            OpenLauncherHome(LauncherDestination.Suggestions);
    }

    private static string NotepadHistoryScope(PreferenceSnapshot settings) =>
        (settings.Account is { } account ? PreferenceProfiles.ProfileId(account) : "local") +
        JsonSerializer.Serialize(settings.Preferences, PreferenceFiles.Json);

    private async Task<(DocumentReview Review, GuideFinding? Guide)> AnalyzeNotepadDocument(FocusedParagraph snapshot,
        PreferenceSnapshot settings, SensitiveData redaction)
    {
        var input = new AnalysisRequest(CheckerClient.SupportedSchemaVersion, "notepad", "document", (ulong)snapshot.Revision,
            settings.Preferences.Locale, snapshot.Text, settings.Version, settings.Preferences.Options, settings.Preferences.LanguageMode);
        var result = await AnalyzeWithGuide(input, settings.Account).ConfigureAwait(false);
        var masked = ContentRedaction.Apply(snapshot.Text, redaction);
        return (DocumentReview.Locate(snapshot.Text, result.Suggestions.Where(item => !masked.Intersects(item.Start, item.End))), result.Guide);
    }

    private long pendingNotepadPointerClick;
    private (UnderlineClick Hit, long Input)? queuedNotepadPointerReview;
    private bool processingNotepadPointerReview;

    private bool IsNotepadPointerSwitchPending() =>
        Interlocked.Read(ref pendingNotepadPointerClick) != 0;

    private void QueueNotepadPointerReview(UnderlineClick hit, long input)
    {
        queuedNotepadPointerReview = (hit, input);
        if (!processingNotepadPointerReview)
            _ = ProcessNotepadPointerReviews();
    }

    private async Task ProcessNotepadPointerReviews()
    {
        processingNotepadPointerReview = true;
        try
        {
            while (queuedNotepadPointerReview is { } next)
            {
                queuedNotepadPointerReview = null;
                await OpenNotepadPointerReview(next.Hit, next.Input);
            }
        }
        finally { processingNotepadPointerReview = false; }
    }

    private async Task OpenNotepadPointerReview(UnderlineClick hit, long click)
    {
        bool LatestClick() => Interlocked.Read(ref pendingNotepadPointerClick) == click;
        try
        {
            if (!LatestClick() || markedNotepadDocument is not { } marks || marks.Document.Field != hit.Field ||
                !marks.Spans.Contains(hit.Span) || (currentTarget ?? documentReviewTarget) is not { } target ||
                target.Field != hit.Field || !CanInspectTarget(target))
                return;

            trace?.Review("ReviewInputNotepadPointer", marks.Origin, click);
            if (documentReviewTarget?.Field == target.Field)
            {
                long review = Interlocked.Read(ref reviewRequest);
                bool CurrentSwitch() => LatestClick() && Interlocked.Read(ref reviewRequest) == review && ManagedTargetAllowed(target);
                var document = await Task.Run(() => CurrentSwitch() ? NotepadDocument.Capture(marks.Origin, out _) : null);
                if (document is null && CurrentSwitch())
                {
                    // The first capture can land while the owned card is becoming visible.
                    // Retry once before treating the editor as unavailable.
                    await Task.Delay(80);
                    document = await Task.Run(() => CurrentSwitch() ? NotepadDocument.Capture(marks.Origin, out _) : null);
                }
                if (!CurrentSwitch() || !CanInspectTarget(target) || reviewDispatcher.IsApplyingSuggestion)
                    return;
                if (document?.Matches(marks.Source) != true)
                {
                    CloseReview(restoreEditor: false);
                    return;
                }

                bool retargeted = false;
                await reviewDispatcher.Run(card =>
                {
                    if (CurrentSwitch())
                        retargeted = card.TryRetargetNotepadPointer(document, hit.Span, hit.Anchor);
                });
                if (retargeted || !CurrentSwitch())
                    return;
            }

            CloseReview(restoreEditor: false);
            // Let the verified card finish opening before processing another queued hover.
            await OpenDocumentReview(marks.Origin, target, new(marks, hit.Span, hit.Anchor, Pointer: true));
        }
        catch (Exception error) when (IsPreferenceError(error) || error is InvalidOperationException or InvalidDataException or
            COMException or Win32Exception or DllNotFoundException or EntryPointNotFoundException or NotSupportedException)
        {
            if (LatestClick())
                CloseReview(restoreEditor: false);
        }
        finally { Interlocked.CompareExchange(ref pendingNotepadPointerClick, 0, click); }
    }

    private async Task OpenDocumentReview(FocusedParagraph origin, FocusedTarget target, NotepadMark? mark = null,
        LauncherPopup? popup = null, bool afterLauncherEdit = false)
    {
        if (!CanInspectTarget(target) || origin.Field != target.Field)
        {
            if (popup is not null)
                CancelLauncherPopup(popup);
            return;
        }

        var queue = DispatcherQueue;
        var settings = writingSnapshot;
        string historyScope = NotepadHistoryScope(settings);
        var redaction = Volatile.Read(ref workAccess).Redact;
        var recordCorrection = CorrectionRecorder(queue);
        long request = Interlocked.Increment(ref reviewRequest);
        var afterNotepadAccept = ContinueNotepadReview(origin, target, request);
        var dismissAndContinue = DismissAndContinueNotepadReview(origin, target, request);
        reviewedParagraph = origin;
        reviewedLauncherPopup = popup;
        documentReviewTarget = target;
        if (popup is not null)
        {
            floatingDocumentCheck = request;
            UpdateFloatingLauncher();
        }
        bool applied = false;

        bool CurrentRequest() => request == Interlocked.Read(ref reviewRequest) && ManagedTargetAllowed(target);
        void Finished() => queue.TryEnqueue(() =>
        {
            FloatingDocumentCheckFinished(request);
            if (request != reviewRequest)
                return;
            if (applied)
                editedNotepadDocument = (target, origin.NativeWindow);
            reviewedParagraph = null;
            reviewedLauncherPopup = null;
            documentReviewTarget = null;
        });
        void CancelPopup()
        {
            if (popup is not null)
                queue.TryEnqueue(() =>
                {
                    if (afterLauncherEdit)
                        ShowLauncherPage(popup, chat: false, "Focus the draft to check it again.");
                    else
                        CancelLauncherPopup(popup);
                });
        }

        NotepadDocument? captured = null;
        GuideFinding? guide = null;
        int paragraphCount = 0;
        DocumentFinding[] findings = [];
        Suggestion[] suggestions = [];
        Suggestion[] lastDismissedBatch = [];
        int initialSuggestion = 0;
        string? failure;
        try
        {
            var read = await Task.Run(() =>
            {
                if (!CurrentRequest()) return (Document: (NotepadDocument?)null, TooLong: false);
                var document = NotepadDocument.Capture(origin, out bool tooLong);
                return (Document: document, TooLong: tooLong);
            });
            captured = read.Document;
            if (!CurrentRequest() || !CanInspectTarget(target) || mark is not null && (captured is null || !captured.Matches(mark.Marks.Source)))
            {
                Finished();
                CancelPopup();
                return;
            }

            if (captured is { } source)
            {
                var checkedDocument = mark?.Marks is { } previous && previous.SettingsVersion == settings.Version && previous.Redaction == redaction
                    ? (previous.Review, previous.Guide)
                    : await Task.Run(() => AnalyzeNotepadDocument(source.Snapshot, settings, redaction));
                guide = checkedDocument.Guide;
                paragraphCount = checkedDocument.Review.ParagraphCount;
                findings = checkedDocument.Review.Findings;
                var found = findings.Select(item => item.Suggestion).ToArray();
                suggestions = found;
                TryUpdateDismissalHistory(() =>
                {
                    var history = dismissedDocument.Read(source.Snapshot, historyScope, found.Select(item => item.OccurrenceId));
                    suggestions = found.Where(item => !history.Hidden.Contains(item.OccurrenceId)).ToArray();
                    lastDismissedBatch = found.Where(item => history.Batch.Contains(item.OccurrenceId)).ToArray();
                    return true;
                });
                if (mark is not null)
                    initialSuggestion = Array.FindIndex(suggestions, item => item.Start == mark.Span.Start &&
                        item.End == mark.Span.End && item.Original == mark.Span.Original);
                failure = null;
            }
            else
            {
                failure = read.TooLong ? "This document exceeds the 32,768-character review limit." :
                    "TypeOn couldn’t read this Notepad document. Return to the editor and try again.";
            }
        }
        catch (Exception error) when (IsPreferenceError(error) || error is InvalidOperationException or InvalidDataException or
            COMException or Win32Exception or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or NotSupportedException)
        {
            failure = "TypeOn couldn’t check this document. Return to the editor and try again.";
        }

        if (!CurrentRequest() || !CanInspectTarget(target) || mark is not null && (initialSuggestion < 0 || failure is not null))
        {
            Finished();
            CancelPopup();
            return;
        }
        if (popup is not null && suggestions.Length == 0)
        {
            Finished();
            queue.TryEnqueue(() =>
            {
                if (NativeEditHost.IsActive(origin))
                    ShowLauncherPage(popup, chat: !afterLauncherEdit, failure);
                else
                    CancelLauncherPopup(popup);
            });
            return;
        }

        string scope = failure is not null ? "Whole document" : paragraphCount == 1 ? "Whole document · 1 paragraph" :
            $"Whole document · {paragraphCount.ToString(CultureInfo.CurrentCulture)} paragraphs";
        var content = new ReviewWindow.DocumentContent(captured,
            findings.ToDictionary(item => item.Suggestion.OccurrenceId, item => item.Paragraph, StringComparer.Ordinal), scope, failure, lastDismissedBatch,
            occurrences => RunReviewSetting(queue, () => CurrentRequest() && captured is { } source &&
                TryUpdateDismissalHistory(() => dismissedDocument.Undo(source.Snapshot, historyScope, occurrences))));
        Func<Task<bool>>? verify = guide is { } checkedGuide && settings.Account is { } guideAccount
            ? () => IsGuideCurrent(guideAccount, checkedGuide) : null;
        // The launcher, refresh after Accept and document shortcut all arrive
        // here. Improve the original paragraph or selection, never the entire
        // document just because its suggestions are displayed together.
        var improve = mark is null && captured is not null && failure is null ? ImproveAction(origin, target) : null;
        await UseReviewWindow(popup, card =>
        {
            if (!CurrentRequest() || !NativeEditHost.IsActive(origin) || captured?.IsCurrent() == false)
            {
                Finished();
                CancelPopup();
                return;
            }

            if (mark?.Pointer == true)
                focusMonitor.BeginNotepadPointerReview(target.Field);
            card.Prepare(origin, suggestions, [], null, target,
                (occurrences, rememberBatch) => RunReviewSetting(queue, () => CurrentRequest() && captured is { } source &&
                    TryUpdateDismissalHistory(() => dismissedDocument.Dismiss(source.Snapshot, historyScope, occurrences, rememberBatch))),
                () => queue.TryEnqueue(StartPause),
                () => RunReviewSetting(queue, () => CurrentRequest() &&
                    SaveExclusions(AppExclusions.Normalize(exclusions.Append(target.Executable + ".exe")))),
                word => RunReviewSetting(queue, () => CurrentRequest() && AddReviewWord(word)),
                trace is null ? null : kind => trace.Review(kind, origin), CurrentRequest, Finished,
                verifyGuide: verify, recordCorrection: () =>
                {
                    applied = true;
                    recordCorrection?.Invoke();
                }, initialSuggestion: initialSuggestion, document: content, improve: improve, anchor: mark?.Anchor,
                afterNotepadAccept: afterNotepadAccept, dismissAndContinue: dismissAndContinue, pointerInline: mark?.Pointer == true,
                pointerWindow: (window, open) => focusMonitor.SetNotepadPointerReviewWindow(target.Field, window, open),
                pointerSwitchPending: mark?.Pointer == true ? IsNotepadPointerSwitchPending : null,
                launcherPopup: popup, afterLauncherAccept: popup is not null ?
                    () => queue.TryEnqueue(() => RefreshFloatingReviewAfterAccept(origin, popup, request)) : null,
                cancelPointerSwitch: mark?.Pointer == true ? () => Interlocked.Exchange(ref pendingNotepadPointerClick, 0) : null,
                previewRedaction: redaction);
            if (!CurrentRequest() || !(NativeEditHost.IsActive(origin) || popup is not null && card.OwnsLauncherFocus))
            {
                card.CloseCard(restoreEditor: false);
                return;
            }
            trace?.Policy("DocumentReviewScanned", $"paragraphs={paragraphCount}; suggestions={suggestions.Length}; acceptAll={captured?.CanReplaceAsBatch == true}");
            trace?.Review("ReviewOpenedDocument", origin);
            if (popup is not null)
                queue.TryEnqueue(() => FloatingReviewOpened(request));
            card.Open();
        });
    }
}
