using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using WritingAssistant.Focus;

namespace WritingAssistant;

public sealed partial class MainWindow
{
    private FloatingLauncher? floatingLauncher;
    private LauncherPopup? activeLauncherPopup;
    private (LauncherPopup Popup, FieldIdentity Field)? waitingLauncherReview;
    private (FocusedParagraph Draft, FocusedTarget Target)? launcherDraftSource;
    private FocusedParagraph? lastLauncherDraft;
    private long? floatingDocumentCheck;
    private (FocusedParagraph Origin, LauncherPopup Popup, long Request, long Started)? floatingReviewRefresh;
    private bool FloatingLauncherActive => floatingLauncher is { Enabled: true };

    private void InitializeFloatingLauncher(StartupSetting<FloatingLauncher.Settings> setting)
    {
        try
        {
            floatingLauncher = new(setting.Path, setting.Value ?? new(), OpenFloatingReview,
                trace is null ? null : (kind, detail) => trace.Policy(kind, detail), reviewTaskbarForQa);
        }
        catch (Win32Exception error)
        {
            trace?.Policy("FloatingLauncherUnavailable", error.GetType().Name);
            FloatingLauncherToggle.IsEnabled = false;
            return;
        }
        FloatingLauncherToggle.IsOn = floatingLauncher.Enabled;
        FloatingLauncherToggle.Toggled += (_, _) =>
        {
            floatingLauncher.SetEnabled(FloatingLauncherToggle.IsOn);
            RefreshLauncherMode();
        };
        floatingLauncher.SetTheme(DarkAppearance);
    }

    private void RefreshLauncherMode()
    {
        UpdateShortcutHints();
        // The desk and the launcher's settings page share the popup window.
        // Hiding the icon must not dismiss the page that owns this toggle.
        if (!FloatingLauncherActive && launcherWorkspaceRoot is null &&
            activeLauncherPopup is { WritingDesk: false } popup)
            CancelLauncherPopup(popup);
        UpdateFloatingLauncherVisibility();
        UpdateFloatingLauncher();
    }

    private void UpdateFloatingLauncherVisibility() =>
        floatingLauncher?.SetVisible(!launcherShuttingDown && FloatingLauncherActive &&
            activeLauncherPopup is null);

    private void FloatingReviewOpened(long request)
    {
        if (request != reviewRequest)
            return;
        FloatingDocumentCheckFinished(request);
        UpdateFloatingLauncherVisibility();
    }

    private void FloatingDocumentCheckFinished(long request)
    {
        if (floatingDocumentCheck != request)
            return;
        floatingDocumentCheck = null;
        UpdateFloatingLauncher();
    }

    private void UpdateFloatingLauncher()
    {
        if (floatingLauncher is null)
            return;
        bool canReview = currentTarget is { } active && CanInspectTarget(active) &&
            FloatingLauncher.IsForeground(active.Field.Window.Handle) && candidate?.Snapshot.Field == active.Field;
        int? count = null;
        bool analyzing = false;
        bool textChanged = false;
        bool draftFocused = false;
        bool resetActivity = lastLauncherDraft is { } last &&
            (!CanInspectApps || !FloatingLauncher.IsForeground(last.Field.Window.Handle));
        if (resetActivity)
            lastLauncherDraft = null;
        if (currentTarget is { } target && CanInspectTarget(target) && FloatingLauncher.IsForeground(target.Field.Window.Handle))
        {
            floatingLauncher.SetEditorBounds(target.Bounds);
            if (currentParagraph is { } paragraph && paragraph.Field == target.Field)
            {
                bool sameField = lastLauncherDraft is { } prior && SameReviewedField(prior, paragraph);
                resetActivity |= lastLauncherDraft is not null && !sameField;
                // Returning from review reveals the launcher without starting
                // a second typing animation for text that was already there.
                textChanged = sameField && lastLauncherDraft!.Text != paragraph.Text;
                draftFocused = !sameField && paragraph.Text.Length > 0;
                lastLauncherDraft = paragraph;
                analyzing = paragraphChecks.IsPending((ulong)paragraph.Revision, writingSnapshot.Version) ||
                    notepadUnderlineCheck is not null || floatingDocumentCheck == reviewRequest;
            }
            count = markedNotepadDocument is { } marks && marks.Document.Field == target.Field ? marks.Count :
                canReview && candidate is { } current && (!ChecksNotepadDocument(current.Snapshot, target) ||
                    notepadParagraphCountRevision == current.Snapshot.Revision) ? current.Suggestions.Length : null;
        }
        floatingLauncher.Update(count, analyzing, textChanged, resetActivity, draftFocused);
        if (count > 0)
            reviewDispatcher.Prepare();
    }

    private void OpenFloatingReview(Rectangle anchor)
    {
        if (activeLauncherPopup is not null)
            return;
        CancelNotepadIssueJump();
        pendingDocumentShortcut = null;
        floatingReviewRefresh = null;
        LauncherPopup popup = CreateLauncherPopup(anchor);
        activeLauncherPopup = popup;
        var editor = currentTarget is { } target && FloatingLauncher.IsForeground(target.Field.Window.Handle)
            ? (nint?)target.Field.Window.Handle : null;
        trace?.Policy("FloatingPopupOpening");
        // A checked paragraph can go straight to a populated card. Keep the
        // shell entrance for pending checks, document capture and workspace pages.
        if (editor is not null && currentTarget is { } active && currentParagraph is { } paragraph &&
            candidate is { Suggestions.Length: > 0 } ready && ready.Snapshot == paragraph &&
            !ChecksNotepadDocument(paragraph, active) &&
            !paragraphChecks.IsPending((ulong)paragraph.Revision, writingSnapshot.Version))
        {
            CaptureLauncherDraftSource();
            if (TryOpenReview("FloatingLauncher", active, launcherPopup: popup))
            {
                UpdateFloatingLauncherVisibility();
                return;
            }
        }
        GetLauncherReview().ShowLauncherShell(popup, () => ContinueOpeningFloatingReview(popup, editor));
        UpdateFloatingLauncherVisibility();
    }

    private async void ContinueOpeningFloatingReview(LauncherPopup popup, nint? editor)
    {
        if (activeLauncherPopup != popup)
            return;
        trace?.Policy("FloatingPopupEntranceFinished");
        if (editor is nint expected && !FloatingLauncher.IsForeground(expected))
        {
            CancelLauncherPopup(popup);
            return;
        }
        CaptureLauncherDraftSource();
        if (currentTarget is { } target && CanInspectTarget(target) && FloatingLauncher.IsForeground(target.Field.Window.Handle) &&
            (currentParagraph is null || paragraphChecks.IsPending((ulong)currentParagraph.Revision, writingSnapshot.Version)))
        {
            launcherReview?.ShowLauncherNotice(popup, "Checking the active draft…");
            waitingLauncherReview = (popup, target.Field);
            await Task.Delay(450);
            if (waitingLauncherReview?.Popup == popup)
                CompleteWaitingLauncherReview();
            return;
        }
        OpenLauncherDestination(popup);
    }

    private void CompleteWaitingLauncherReview()
    {
        if (waitingLauncherReview is not { } waiting)
            return;
        waitingLauncherReview = null;
        if (currentTarget?.Field == waiting.Field && FloatingLauncher.IsForeground(waiting.Field.Window.Handle))
            OpenLauncherDestination(waiting.Popup);
        else
            CancelLauncherPopup(waiting.Popup);
    }

    private void OpenLauncherDestination(LauncherPopup popup)
    {
        CaptureLauncherDraftSource();
        if (currentTarget is { } target && CanInspectTarget(target) && FloatingLauncher.IsForeground(target.Field.Window.Handle))
        {
            if (currentParagraph is { } origin && ChecksNotepadDocument(origin, target) && NativeEditHost.IsActive(origin))
            {
                launcherReview?.ShowLauncherNotice(popup, "Checking the active draft…");
                CloseReview(restoreEditor: false);
                _ = OpenDocumentReview(origin, target, popup: popup);
                return;
            }
            if (candidate is { Suggestions.Length: > 0 } &&
                TryOpenReview("FloatingLauncher", target, launcherPopup: popup))
            {
                UpdateFloatingLauncherVisibility();
                return;
            }
        }
        UpdateFloatingLauncherVisibility();
        GetLauncherReview().ShowLauncherPage(popup,
            welcomePending ? LauncherDestination.GetStarted : LauncherDestination.Proofread, null);
    }

    private void ShowLauncherPage(LauncherPopup popup, bool chat, string? notice = null)
    {
        if (activeLauncherPopup != popup)
            return;
        UpdateFloatingLauncherVisibility();
        GetLauncherReview().ShowLauncherPage(popup, chat ? LauncherDestination.Chat : LauncherDestination.Suggestions, notice);
    }

    private void LauncherPopupClosed(LauncherPopup popup)
    {
        if (activeLauncherPopup != popup)
            return;
        Interlocked.Increment(ref chatCapture);
        RestoreLauncherWorkspace();
        activeLauncherPopup = null;
        launcherDraftSource = null;
        waitingLauncherReview = null;
        floatingReviewRefresh = null;
        UpdateFloatingLauncherVisibility();
    }

    private void CancelLauncherPopup(LauncherPopup popup)
    {
        launcherReview?.CloseLauncherPopup(popup);
        LauncherPopupClosed(popup);
    }

    private async void RefreshFloatingReviewAfterAccept(FocusedParagraph origin, LauncherPopup popup, long request)
    {
        if (request != reviewRequest || activeLauncherPopup != popup || !NativeEditHost.IsActive(origin))
        {
            ShowLauncherPage(popup, chat: false, "Focus the draft to check it again.");
            return;
        }
        var next = (origin, popup, request, Stopwatch.GetTimestamp());
        floatingReviewRefresh = next;
        focusMonitor.Invalidate();
        await Task.Delay(TimeSpan.FromSeconds(3));
        if (floatingReviewRefresh == next)
        {
            floatingReviewRefresh = null;
            ShowLauncherPage(popup, chat: false, "Focus the draft to check it again.");
        }
    }

    private void OpenRefreshedFloatingReview()
    {
        if (floatingReviewRefresh is not { } pending)
            return;
        floatingReviewRefresh = null;
        if (pending.Request != reviewRequest || activeLauncherPopup != pending.Popup ||
            currentParagraph is not { } snapshot || !SameReviewedField(pending.Origin, snapshot) ||
            currentTarget is not { } target || target.Field != snapshot.Field ||
            !CanInspectTarget(target) || !NativeEditHost.IsActive(snapshot))
        {
            ShowLauncherPage(pending.Popup, chat: false, "Focus the draft to check it again.");
            return;
        }
        if (ChecksNotepadDocument(snapshot, target))
            _ = OpenDocumentReview(snapshot, target, popup: pending.Popup, afterLauncherEdit: true);
        else if (candidate is not { Suggestions.Length: > 0 } || !TryOpenReview("FloatingLauncher", target, launcherPopup: pending.Popup))
            ShowLauncherPage(pending.Popup, chat: false);
        CaptureLauncherDraftSource();
    }

    internal void ReopenLauncher()
    {
        if (quitting || launcherShuttingDown)
            return;
        trace?.Policy("DesktopReopened");
        tray?.RefreshRegistration();
        if (launcherReview is { HasLauncherPopup: true } review)
            review.RaiseLauncherPopup();
        else
            OpenWritingDesk();
    }

    private bool OpenLauncherHome(LauncherDestination destination)
    {
        if (launcherShuttingDown)
            return false;
        if (activeLauncherPopup is null)
        {
            var work = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).WorkingArea;
            var popup = CreateLauncherPopup(floatingLauncher?.Anchor ?? new Rectangle(work.Right - 1, work.Top, 1, 1), writingDesk: true);
            activeLauncherPopup = popup;
            CaptureLauncherDraftSource();
            UpdateFloatingLauncherVisibility();
            GetLauncherReview().ShowLauncherPage(popup, destination, null);
        }
        else if (launcherReview is { HasLauncherPopup: true } review)
        {
            review.SelectLauncherPage(destination);
            review.RaiseLauncherPopup();
        }
        return launcherReview?.HasLauncherPopup == true;
    }

    private void CaptureLauncherDraftSource()
    {
        if (currentParagraph is { } draft && currentTarget is { } target && draft.Field == target.Field &&
            CanInspectTarget(target) && NativeEditHost.IsActive(draft))
            launcherDraftSource = (draft, target);
    }
}
