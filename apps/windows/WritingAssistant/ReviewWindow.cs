using System.Runtime.InteropServices;
using System.Drawing;
using System.Diagnostics;
using System.Windows.Forms;
using System.Windows.Forms.Automation;
using TypeOn.Preferences;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI.ViewManagement;
using WritingAssistant.Engine;
using WritingAssistant.Focus;

namespace WritingAssistant;

internal sealed partial class ReviewWindow : Form
{
    private FocusedParagraph snapshot = null!;
    private Suggestion[] suggestions = [];
    private Func<IReadOnlyCollection<string>, bool, Task<bool>> dismiss = null!;
    private Action collapse = null!;
    private Action pause = null!;
    private Func<Task<bool>> exclude = null!;
    private Func<string, Task<bool>> addWord = null!;
    private Action? rewrite;
    private Action? improve;
    private Action? chat;
    private Action? reviewDocument;
    private DocumentContent? document;
    private Action? recordCorrection;
    private Action<NotepadAcceptedEdit>? afterNotepadAccept;
    private Action<NotepadDismissRequest>? dismissAndContinue;
    private Func<bool> currentRequest = null!;
    private Action? closed;
    private Action<string>? trace;
    private IDisposable? watch;
    private ReviewEdit? edit;
    private Suggestion? selected;
    private long session;
    private bool open;
    private bool destroying;
    private bool targetChanged;
    private bool activated;
    private bool accepting;
    private bool returningFocus;
    private bool showWithoutActivating;
    private readonly UISettings systemSettings = new();
    private System.Windows.Forms.Timer? cardEntranceTimer;
    private long cardEntranceStart;
    private const string CopyOnlyStatus = "Automatic changes are unavailable in this field.";

    public ReviewWindow(bool taskbarForQa)
    {
        InitializeControls(taskbarForQa);
        _ = Handle;
        Activated += (_, _) =>
        {
            if (!open || activated || pointerInline)
                return;
            activated = true;
            FocusReviewControl();
        };
        Deactivate += (_, _) =>
        {
            if (!open || !activated || returningFocus || pointerInline)
                return;
            edit?.Revoke();
            trace?.Invoke("ReviewFocusChanged");
            long activeSession = session;
            BeginInvoke(() =>
            {
                if (session == activeSession)
                    CloseCard(restoreEditor: false);
            });
        };
        LocationChanged += (_, _) =>
        {
            if (open && activated)
                trace?.Invoke("ReviewCardMoved");
        };
        FormClosing += (_, args) =>
        {
            if (destroying)
                return;
            args.Cancel = true;
            CloseCard(restoreEditor: true);
        };
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        const int transitionsDisabled = 3; // DWMWA_TRANSITIONS_FORCEDISABLED
        int immediate = 1;
        DwmSetWindowAttribute(Handle, transitionsDisabled, in immediate, sizeof(int));
        const int roundedWindowCorners = 33; // DWMWA_WINDOW_CORNER_PREFERENCE
        int rounded = 2; // DWMWCP_ROUND
        DwmSetWindowAttribute(Handle, roundedWindowCorners, in rounded, sizeof(int));
    }

    public void Prepare(FocusedParagraph snapshot, Suggestion[] suggestions, ToneFinding[] tones, ImpactNote? impact,
        FocusedTarget target, System.Drawing.Rectangle? edge,
        Func<IReadOnlyCollection<string>, bool, Task<bool>> dismiss, Action collapse, Action pause, Func<Task<bool>> exclude, Func<string, Task<bool>> addWord,
        Action<string>? trace, Func<bool> currentRequest, Action closed, Action? rewrite = null, Action? chat = null,
        Func<Task<bool>>? verifyGuide = null, Action? recordCorrection = null, int initialSuggestion = 0,
        Action? reviewDocument = null, DocumentContent? document = null, Action? improve = null, Rectangle? anchor = null,
        Action<NotepadAcceptedEdit>? afterNotepadAccept = null, Action<NotepadDismissRequest>? dismissAndContinue = null,
        bool pointerInline = false, Action<nint, bool>? pointerWindow = null, Func<bool>? pointerSwitchPending = null)
    {
        StopCardEntrance();
        long activeSession = ++session;
        this.snapshot = snapshot;
        this.suggestions = suggestions;
        this.dismiss = dismiss;
        this.collapse = collapse;
        this.pause = pause;
        this.exclude = exclude;
        this.addWord = addWord;
        this.trace = trace;
        this.currentRequest = currentRequest;
        this.closed = closed;
        this.rewrite = rewrite;
        this.improve = improve;
        this.chat = chat;
        this.reviewDocument = reviewDocument;
        this.document = document;
        this.verifyGuide = verifyGuide;
        this.recordCorrection = recordCorrection;
        this.afterNotepadAccept = afterNotepadAccept;
        this.dismissAndContinue = dismissAndContinue;
        this.pointerWindow = pointerWindow;
        this.pointerSwitchPending = pointerSwitchPending;
        lastDismissedBatch = document?.LastDismissedBatch ?? [];
        ReviewSurface.SuspendLayout();
        Primary.Enabled = AcceptAll.Enabled = Dismiss.Enabled = DismissAll.Enabled = ExplainFix.Enabled = Collapse.Enabled = AddWord.Enabled = true;
        UndoDismissAll.Enabled = true;
        Rewrite.Enabled = Rewrite.Visible = rewrite is not null;
        Improve.Enabled = Improve.Visible = improve is not null;
        Chat.Enabled = Chat.Visible = chat is not null;
        ReviewDocument.Enabled = ReviewDocument.Visible = reviewDocument is not null;
        Occurrences.Enabled = DocumentOccurrences.Enabled = JumpToText.Enabled = Alternatives.Enabled = Pause.Enabled = ExcludeApp.Enabled = true;
        Dismiss.Text = "Dismiss";
        if (!inline)
            Text = document is null ? "TypeOn Review" : "TypeOn Document Review";
        DocumentScope.Text = document?.Scope ?? "";
        DocumentScope.Visible = document is not null;
        DocumentFilterGroup.Visible = document is { Failure: null };
        DocumentFilter.Enabled = true;
        DocumentFilter.SelectedIndex = (int)DocumentSuggestionFilter.All;
        visibleDocumentSuggestions = document is null ? [] : suggestions;
        SetExtraActions(false);
        SetExplanationExpanded(false);
        ReviewSurface.AutoScrollPosition = Point.Empty;
        if (suggestions.Length > 0 || lastDismissedBatch.Length > 0 || tones.Length > 0 || impact is not null || improve is not null)
        {
            void Invalidate()
            {
                if (open && session == activeSession)
                    MarkTargetChanged();
            }
            watch = document?.Source is { } source ? source.Watch(Invalidate) : NativeEditHost.Watch(snapshot, Invalidate);
        }
        SetContent(suggestions, tones, impact, initialSuggestion);
        open = true;
        if (suggestions.Length > 0)
            ShowReplacement(suggestions[initialSuggestion], 0);
        if (document?.Failure is { } failure)
            ReviewStatus.Text = failure;
        ExcludeApp.AccessibleName = $"Exclude {target.Executable}";
        if (anchor is { } location && selected is { } issue)
            PrepareInline(issue, location, target, pointerInline);
        else
            Place(target, edge, tones.Length, impact is not null);
        ReviewSurface.ResumeLayout(true);
    }

    private void FocusReviewControl()
    {
        (inline ? inlineAccept : DocumentOccurrences.Visible ? DocumentOccurrences :
            DocumentFilterGroup.Visible ? DocumentFilter : ExtraActions.Visible && Occurrences.Visible ? Occurrences : Alternatives.Visible ? Alternatives :
            Primary.Visible ? (Control)Primary : Improve.Visible ? Improve : MoreActions).Focus();
    }

    private void SetContent(Suggestion[] next, ToneFinding[] tones, ImpactNote? impact, int initialSuggestion)
    {
        bool hasSuggestion = next.Length > 0;
        CategoryLabel.Visible = ExplainFix.Visible = Primary.Visible = Dismiss.Visible = hasSuggestion;
        AcceptAll.Visible = document?.Source is { CanReplaceAsBatch: true } && watch is not null && hasSuggestion;
        AcceptAll.Text = $"Accept all ({next.Length})";
        AcceptAll.AccessibleDescription = "Apply the listed replacements as one undoable change.";
        DismissAll.Visible = document?.Source is not null && next.Length > 1;
        DismissAll.Text = $"Dismiss all ({next.Length})";
        DismissAll.AccessibleDescription = "Hide the listed suggestions for this draft without editing it.";
        UndoDismissAll.Visible = !targetChanged && lastDismissedBatch.Length > 0;
        JumpToText.Visible = document?.Source is not null && hasSuggestion;
        Preview.Visible = hasSuggestion || (tones.Length == 0 && impact is null);
        Occurrences.Visible = document is null && next.Length > 1;
        DocumentOccurrences.Visible = document is not null && hasSuggestion;
        keyboardHint.Text = document is not null && hasSuggestion
            ? "↑ / ↓ in the list   ·   Tab for actions   ·   Esc to close"
            : next.Length > 1
                ? "More actions for suggestions   ·   Tab for actions   ·   Esc to close"
                : "Tab for actions   ·   Esc to close";
        occurrencesLabel.Text = next.Length switch
        {
            _ when document is not null && ActiveDocumentFilter != DocumentSuggestionFilter.All =>
                $"{next.Length} of {suggestions.Length} {(suggestions.Length == 1 ? "suggestion" : "suggestions")}",
            0 when document is not null => "Document review",
            0 => "Writing feedback",
            1 => "1 suggestion",
            _ => $"{next.Length} suggestions",
        };
        ToneDetails.Text = tones.Length == 0 ? "" : "Tone in the active paragraph\n" +
            string.Join("\n", tones.Select(tone => $"{tone.Label} · {tone.Explanation}"));
        ToneDetails.Visible = tones.Length > 0;
        ImpactDetails.Text = impact is null ? "" : $"Delivery · {impact.Title}\n{impact.Explanation}";
        ImpactDetails.Visible = impact is not null;
        if (document is { } scope)
        {
            DocumentOccurrences.BeginUpdate();
            try
            {
                DocumentOccurrences.Items.Clear();
                DocumentOccurrences.Items.AddRange(next.Select(item =>
                    $"Paragraph {scope.Paragraphs[item.OccurrenceId]} · {item.Original} → {item.Replacements[0]}").ToArray());
                if (hasSuggestion)
                    DocumentOccurrences.SelectedIndex = initialSuggestion;
            }
            finally { DocumentOccurrences.EndUpdate(); }
        }
        else if (next.Length > 1)
        {
            Occurrences.Items.AddRange(next.Select((item, index) =>
                $"{index + 1} of {next.Length} · {item.Original} → {item.Replacements[0]}").ToArray());
            Occurrences.SelectedIndex = initialSuggestion;
        }
        if (hasSuggestion)
            SetReplacementOptions(next[initialSuggestion]);
        else
        {
            if (tones.Length == 0 && impact is null)
                Change.Text = document switch
                {
                    { Failure: not null } => "Document unavailable",
                    not null when ActiveDocumentFilter != DocumentSuggestionFilter.All =>
                        $"No {ActiveDocumentFilter.ToString().ToLowerInvariant()} suggestions",
                    not null => "No remaining suggestions",
                    _ => "No suggestions in this paragraph",
                };
            Alternatives.Visible = alternativesLabel.Visible = AddWord.Visible = false;
            DocumentOccurrences.AccessibleDescription = Primary.AccessibleDescription = "";
        }
    }

    public void Open()
    {
        if (pointerInline)
        {
            // Keep the pointer reveal out of the managed visibility, opacity, and z-order paths.
            TracePointerForeground("BeforeShow");
            pointerWindow?.Invoke(Handle, true);
            // An unowned tool window avoids joining the host's input queue. Notepad's
            // document review retains its owner for the document-overlay handoff.
            SetWindowLongPtr(Handle, -8, pointerWindow is null ? 0 : snapshot.Field.Window.Handle); // GWLP_HWNDPARENT
            TracePointerForeground("AfterOwner");
            // ShowWindow notifies WinForms to create the visible child controls.
            ShowWindow(Handle, 8); // SW_SHOWNA
            const uint raiseWithoutActivation = 0x0001 | 0x0002 | 0x0010 | 0x0200; // NOSIZE, NOMOVE, NOACTIVATE, NOOWNERZORDER
            if (!Visible || !SetWindowPos(Handle, -1, 0, 0, 0, 0, raiseWithoutActivation))
            {
                CloseCard(restoreEditor: false);
                return;
            }
            TracePointerForeground("AfterShow");
            pointerWindow?.Invoke(Handle, true);
            RedrawWindow(Handle, 0, 0, 0x0001 | 0x0080 | 0x0100);
            TracePointerForeground("AfterPaint");
            StartPointerReview();
            trace?.Invoke("ReviewShown");
            return;
        }
        else
        {
            Show();
            SetForegroundWindow(Handle);
        }
        if (inline)
        {
            // The click originates in Notepad, so Windows may leave keyboard focus there.
            // Keep the borderless dropdown visible and clickable even in that case.
            SetWindowPos(Handle, -1, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); // NOSIZE, NOMOVE, NOACTIVATE
        }
        RedrawWindow(Handle, 0, 0, 0x0001 | 0x0080 | 0x0100); // INVALIDATE, ALLCHILDREN, UPDATENOW
        trace?.Invoke("ReviewShown");
        if (!inline && Preview.Visible && !SystemInformation.HighContrast)
        {
            long shownSession = session;
            BeginInvoke(() =>
            {
                if (open && session == shownSession && systemSettings.AnimationsEnabled && !SystemInformation.HighContrast)
                    StartCardEntrance();
            });
        }
    }

    private void SelectSuggestion()
    {
        Suggestion[] visible = document is null ? suggestions : visibleDocumentSuggestions;
        int index = document is null ? Occurrences.SelectedIndex : DocumentOccurrences.SelectedIndex;
        if (open && !accepting && !refreshingDocumentSuggestions && index >= 0 && index < visible.Length)
        {
            DisplaySuggestion(visible[index]);
            trace?.Invoke("ReviewSuggestionSelected");
            if (explanationExpanded)
                AnnounceExplanation();
        }
    }

    private void DisplaySuggestion(Suggestion suggestion)
    {
        selected = suggestion;
        SetReplacementOptions(suggestion);
        ShowReplacement(suggestion, 0);
    }

    private void SetReplacementOptions(Suggestion suggestion)
    {
        AddWord.Visible = IsDictionarySuggestion(suggestion);
        Alternatives.Visible = alternativesLabel.Visible = suggestion.Replacements.Length > 1;
        Alternatives.Items.Clear();
        Alternatives.Items.AddRange(suggestion.Replacements);
        Alternatives.SelectedIndex = 0;
    }

    private static bool IsDictionarySuggestion(Suggestion suggestion) =>
        suggestion.Category == "spelling" && PreferenceState.DictionaryKey(suggestion.Original) is not null;

    private async void AddToDictionary()
    {
        if (!open || accepting || targetChanged || selected is not { } suggestion || !IsDictionarySuggestion(suggestion))
            return;
        long activeSession = session;
        AddWord.Enabled = false;
        bool saved = await addWord(suggestion.Original);
        if (!open || activeSession != session)
            return;
        AddWord.Enabled = !targetChanged;
        if (!saved)
            ReviewStatus.Text = "TypeOn couldn’t save the word.";
        else
            CloseCard(restoreEditor: true);
    }

    private void SelectReplacement()
    {
        if (open && !accepting && selected is { } suggestion && Alternatives.SelectedIndex is >= 0 and var index &&
            index < suggestion.Replacements.Length)
            ShowReplacement(suggestion, index);
    }

    private void ShowReplacement(Suggestion suggestion, int index)
    {
        selected = suggestion;
        edit?.Revoke();
        edit = document?.Source?.Edit(suggestion.Start, suggestion.End, suggestion.Original, suggestion.Replacements[index]) ??
            new(snapshot, suggestion.Start, suggestion.End, suggestion.Original, suggestion.Replacements[index]);
        SetPreview(suggestion, edit.Replacement);
        Primary.Text = watch is null ? "Copy suggestion" : "Accept";
        if (targetChanged)
            MarkTargetChanged();
        else
            ReviewStatus.Text = watch is null ? CopyOnlyStatus : "";
    }

    private void SetPreview(Suggestion suggestion, string replacement)
    {
        CategoryLabel.Text = suggestion.Source == "organization" ? "Organization style"
            : $"{char.ToUpperInvariant(suggestion.Category[0])}{suggestion.Category[1..]}";
        Change.Text = suggestion.Category is "clarity" or "delivery"
            ? $"Original\n{suggestion.Original}\n\nSuggested\n{replacement}"
            : $"{suggestion.Original} → {replacement}";
        Explanation.Text = suggestion.Explanation;
        ExplainFix.Visible = !string.IsNullOrWhiteSpace(Explanation.Text);
        if (explanationExpanded && !ExplainFix.Visible)
            SetExplanationExpanded(false);
        string context = $"{CategoryLabel.Text}. Replace {suggestion.Original} with {replacement}.";
        Occurrences.AccessibleDescription = DocumentOccurrences.AccessibleDescription = Alternatives.AccessibleDescription = Primary.AccessibleDescription = context;
    }

    private void MarkTargetChanged()
    {
        targetChanged = true;
        edit?.Revoke();
        EnableInlineChoices(false);
        ToneDetails.Visible = ImpactDetails.Visible = false;
        ExplainFix.Enabled = false;
        DocumentFilter.Enabled = false;
        DismissAll.Enabled = false;
        UndoDismissAll.Visible = false;
        SetExplanationExpanded(false);
        if (!accepting)
        {
            Primary.Enabled = AcceptAll.Enabled = Dismiss.Enabled = false;
            Alternatives.Enabled = JumpToText.Enabled = ReviewDocument.Enabled = false;
            AddWord.Enabled = false;
            Rewrite.Enabled = Improve.Enabled = false;
            Chat.Enabled = false;
            ReviewStatus.Text = "The draft changed. Return to the editor and open a fresh suggestion.";
        }
    }

    private void Place(FocusedTarget target, System.Drawing.Rectangle? edge, int toneCount, bool hasImpact)
    {
        var field = target.Bounds;
        var point = new Point(field.Left + field.Width / 2, field.Top + field.Height / 2);
        Rectangle work = Screen.FromPoint(point).WorkingArea;
        uint dpi = Math.Max(96, GetDpiForWindow(target.Field.Window.Handle));
        int Scale(int dip) => (int)((dip * dpi + 48) / 96);
        int width = Math.Min(work.Width, Scale(document is null ? 380 : 460));
        int height = Math.Min(work.Height, Scale((document is { Failure: null } ? 521 : document is not null ? 465 :
            274) +
            (suggestions.Any(item => item.Replacements.Length > 1) ? 58 : 0) +
            (suggestions.Any(item => item.Category is "clarity" or "delivery") ? 125 : 0) +
            (toneCount == 0 ? 0 : 32 + 48 * toneCount) + (hasImpact ? 90 : 0)));
        int gap = Scale(8);
        int workRight = work.X + work.Width;
        int workBottom = work.Y + work.Height;
        FitContents(width, dpi);
        if (edge is { } tab)
        {
            Bounds = new(Math.Max(work.X, workRight - width - gap),
                Math.Clamp(tab.Top, work.Y, workBottom - height), width, height);
            return;
        }

        bool besideField = field.Right + gap + width <= workRight;
        bool insideField = !besideField && field.Width >= width + 2 * gap && field.Height >= height + 2 * gap;
        int left = besideField ? field.Right + gap : field.Right - width - (insideField ? gap : 0);
        int below = field.Bottom + gap;
        int top = insideField ? field.Top + gap : besideField ? field.Top : below + height <= workBottom ? below : field.Top - height - gap;
        Bounds = new(Math.Clamp(left, work.X, workRight - width), Math.Clamp(top, work.Y, workBottom - height), width, height);
    }

    private Func<Task<bool>>? verifyGuide;

    private async void AcceptReview()
    {
        if (!open || accepting || targetChanged || edit is not { } action || !currentRequest())
            return;

        await ApplyReview(action, selected?.Source == "organization");
    }

    private async Task ApplyReview(ReviewEdit action, bool requiresGuide, int batchCount = 0)
    {
        if (requiresGuide)
        {
            long guideSession = session;
            accepting = true;
            EnableInlineChoices(false);
            Primary.Enabled = AcceptAll.Enabled = DismissAll.Enabled = Alternatives.Enabled = Occurrences.Enabled = DocumentOccurrences.Enabled =
                DocumentFilter.Enabled = ExplainFix.Enabled = false;
            UndoDismissAll.Enabled = false;
            bool allowed = verifyGuide is { } verify && await verify();
            if (!open || session != guideSession)
                return;
            accepting = false;
            if (!allowed || targetChanged || !currentRequest())
            {
                MarkTargetChanged();
                ReviewStatus.Text = "The style guide changed or is unavailable. Open a fresh suggestion.";
                return;
            }
            Primary.Enabled = AcceptAll.Enabled = DismissAll.Enabled = Alternatives.Enabled = Occurrences.Enabled =
                DocumentOccurrences.Enabled = DocumentFilter.Enabled = true;
            UndoDismissAll.Enabled = true;
            EnableInlineChoices(true);
        }

        if (watch is null)
        {
            var content = new DataPackage();
            content.SetText(action.Replacement);
            try
            {
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(content);
                Windows.ApplicationModel.DataTransfer.Clipboard.Flush();
                trace?.Invoke("ReviewCopied");
                AccessibilityObject.RaiseAutomationNotification(AutomationNotificationKind.ActionCompleted,
                    AutomationNotificationProcessing.ImportantMostRecent, "Suggestion copied.");
                CloseCard(restoreEditor: true);
            }
            catch (COMException)
            {
                ReviewStatus.Text = "The clipboard is unavailable. Try again.";
            }
            return;
        }

        if (batchCount > 0)
        {
            edit?.Revoke();
            edit = action;
        }
        accepting = true;
        EnableInlineChoices(false);
        long activeSession = session;
        Func<bool> permitted = currentRequest;
        trace?.Invoke(batchCount > 0 ? "ReviewAcceptAllRequested" : "ReviewAcceptRequested");
        Primary.Enabled = AcceptAll.Enabled = Dismiss.Enabled = DismissAll.Enabled = ExplainFix.Enabled = Improve.Enabled = false;
        UndoDismissAll.Enabled = false;
        Occurrences.Enabled = DocumentOccurrences.Enabled = DocumentFilter.Enabled = Alternatives.Enabled = JumpToText.Enabled =
            ReviewDocument.Enabled = Pause.Enabled = ExcludeApp.Enabled = false;
        // Keep the disabled button in place so the second click cannot land in the editor.
        await Task.Delay((int)GetDoubleClickTime());
        if (!open || session != activeSession || !permitted())
            return;

        returningFocus = true;
        bool restored = (pointerInline && NativeEditHost.IsActive(snapshot)) || NativeEditHost.TryRestore(snapshot, Handle);
        if (restored)
            Hide();
        EditOutcome outcome = EditOutcome.Stale;
        if (restored)
        {
            trace?.Invoke(batchCount > 0 ? "ReviewAcceptAllDispatched" : "ReviewAcceptDispatched");
            outcome = await Task.Run(() => permitted() ? action.Apply() : EditOutcome.Stale);
        }
        if (!open || session != activeSession)
            return;
        returningFocus = false;
        trace?.Invoke($"Review{outcome}");
        if (outcome == EditOutcome.Applied)
        {
            recordCorrection?.Invoke();
            trace?.Invoke("ReviewFocusRestored");
            FocusedParagraph confirmed = snapshot;
            Action<string>? report = trace;
            Action<NotepadAcceptedEdit>? advance = batchCount == 0 ? afterNotepadAccept : null;
            CloseCard(restoreEditor: false);
            if (action.NotepadAcceptance is { } accepted)
                advance?.Invoke(accepted);
            bool spoken = await ReviewSpeech.AnnounceApplied(confirmed, multiple: batchCount > 1);
            if (spoken)
                report?.Invoke("ReviewSpokenConfirmation");
            return;
        }

        ReviewStatus.Text = outcome == EditOutcome.Unconfirmed
            ? "TypeOn couldn’t confirm the change. Check the draft."
            : "The draft changed or is unavailable. Reopen the suggestion to try again.";
        SetExplanationExpanded(false);
        Dismiss.Text = "Close";
        Dismiss.Enabled = true;
        if (!restored)
        {
            if (!inline)
                Dismiss.Focus();
        }
        else if (NativeEditHost.IsActive(snapshot))
        {
            showWithoutActivating = true;
            Show();
            showWithoutActivating = false;
        }
        else
            CloseCard(restoreEditor: false);
    }

    private async void DismissReview()
    {
        if (pointerSwitchPending?.Invoke() == true)
            return;
        if (open && !accepting && !targetChanged && selected is { } suggestion && currentRequest())
        {
            if (document is not null && !inline)
            {
                DismissDocumentSuggestions([suggestion], allVisible: false);
                return;
            }
            long activeSession = session;
            accepting = true;
            EnableInlineChoices(false);
            bool saved = await dismiss([suggestion.OccurrenceId], false);
            if (!open || session != activeSession)
                return;
            accepting = false;
            if (!saved)
            {
                EnableInlineChoices(true);
                ReviewStatus.Text = "TypeOn couldn’t dismiss this suggestion. Try again.";
                return;
            }
            trace?.Invoke("ReviewDismissed");
            AccessibilityObject.RaiseAutomationNotification(AutomationNotificationKind.ActionCompleted,
                AutomationNotificationProcessing.ImportantMostRecent, "Suggestion dismissed.");
        }
        CloseCard(restoreEditor: true);
    }

    private void DismissAndContinue()
    {
        if (accepting || targetChanged || selected is not { } issue || dismissAndContinue is not { } next ||
            !currentRequest() || !NativeEditHost.TryRestore(snapshot, Handle))
            return;

        var dismissed = new NotepadDismissRequest(issue, document?.Source?.Snapshot.Text ?? snapshot.Text,
            document?.Source is not null);
        trace?.Invoke("ReviewFocusRestored");
        CloseCard(restoreEditor: false);
        next(dismissed);
    }

    private void OpenDraftTool(Action? tool)
    {
        if (!open || accepting || targetChanged || tool is null || !currentRequest())
            return;
        if (!NativeEditHost.TryRestore(snapshot, Handle))
            return;
        CloseCard(restoreEditor: false);
        tool();
    }

    public void CollapseToEdge()
    {
        if (!open)
            return;

        collapse();
        trace?.Invoke("ReviewCollapsed");
        CloseCard(restoreEditor: true);
    }

    private void PauseReview()
    {
        pause();
        trace?.Invoke("ReviewPaused");
        CloseCard(restoreEditor: true);
    }

    private async void ExcludeCurrentApp()
    {
        if (!open || accepting)
            return;
        ExcludeApp.Enabled = false;
        long activeSession = session;
        bool saved = await exclude();
        if (!open || session != activeSession)
            return;
        trace?.Invoke(saved ? "ReviewAppExcluded" : "ReviewAppExcludedForSession");
        if (saved)
            CloseCard(restoreEditor: true);
        else
        {
            MarkTargetChanged();
            ReviewStatus.Text = "This app is blocked for this session. TypeOn couldn’t save the exclusion.";
        }
    }

    public void CloseCard(bool restoreEditor, FocusedParagraph? expected = null)
    {
        if (!open || (expected is not null && !ReferenceEquals(snapshot, expected)))
            return;
        StopCardEntrance();
        open = false;
        edit?.Revoke();
        watch?.Dispose();
        if (restoreEditor && NativeEditHost.TryRestore(snapshot, Handle))
            trace?.Invoke("ReviewFocusRestored");
        ReviewSurface.SuspendLayout();
        Hide();
        trace?.Invoke("ReviewClosed");
        ClearInline();
        watch = null;
        edit = null;
        selected = null;
        snapshot = null!;
        trace = null;
        dismiss = null!;
        collapse = pause = null!;
        exclude = null!;
        addWord = null!;
        rewrite = improve = chat = reviewDocument = null;
        afterNotepadAccept = null;
        dismissAndContinue = null;
        document = null;
        currentRequest = null!;
        suggestions = visibleDocumentSuggestions = [];
        lastDismissedBatch = [];
        activated = accepting = returningFocus = targetChanged = false;
        Occurrences.DroppedDown = Alternatives.DroppedDown = DocumentFilter.DroppedDown = false;
        ClearContent();
        ReviewSurface.ResumeLayout(false);
        Action? finished = closed;
        closed = null;
        finished?.Invoke();
    }

    private void ClearContent()
    {
        Occurrences.Items.Clear();
        DocumentOccurrences.Items.Clear();
        Alternatives.Items.Clear();
        occurrencesLabel.Text = "";
        SetExplanationExpanded(false);
        CategoryLabel.Text = Change.Text = Explanation.Text = ToneDetails.Text = ImpactDetails.Text = ReviewStatus.Text = "";
        Occurrences.AccessibleDescription = DocumentOccurrences.AccessibleDescription = Alternatives.AccessibleDescription = Primary.AccessibleDescription = "";
    }

    private const double CardEntranceDurationMs = 180;
    private static readonly Color PreviewSurface = Color.FromArgb(239, 244, 252);

    private void StartCardEntrance()
    {
        cardEntranceStart = Stopwatch.GetTimestamp();
        // Animate the preview tint after the opaque card has been painted.
        cardEntranceTimer = new System.Windows.Forms.Timer { Interval = 8 };
        cardEntranceTimer.Tick += (_, _) =>
        {
            double elapsed = Stopwatch.GetElapsedTime(cardEntranceStart).TotalMilliseconds;
            double progress = Math.Clamp(elapsed / CardEntranceDurationMs, 0, 1);
            if (progress >= 1)
            {
                StopCardEntrance();
                return;
            }
            double tint = Math.Pow(1 - progress, 3);
            Preview.BackColor = Color.FromArgb(
                PreviewSurface.R + (int)Math.Round(10 * tint),
                PreviewSurface.G + (int)Math.Round(6 * tint),
                PreviewSurface.B + (int)Math.Round(2 * tint));
        };
        cardEntranceTimer.Start();
    }

    private void StopCardEntrance()
    {
        cardEntranceTimer?.Stop();
        cardEntranceTimer?.Dispose();
        cardEntranceTimer = null;
        if (!IsDisposed)
            Preview.BackColor = SystemInformation.HighContrast ? SystemColors.Window : PreviewSurface;
    }

    public void Destroy()
    {
        CloseCard(restoreEditor: false);
        destroying = true;
        Close();
        headingFont?.Dispose();
        previewFont?.Dispose();
        pointerReviewTimer.Dispose();
        inlineHeadingFont?.Dispose();
        inlineOriginalFont?.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    [DllImport("user32.dll")]
    private static extern bool RedrawWindow(nint window, nint rect, nint region, uint flags);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, in int value, int size);
}
