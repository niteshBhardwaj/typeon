using System.Runtime.InteropServices;
using System.Drawing;
using System.Diagnostics;
using System.Windows.Forms;
using Microsoft.UI.Xaml.Automation;
using Visibility = Microsoft.UI.Xaml.Visibility;
using static WritingAssistant.FloatingSurface;
using TypeOn.Preferences;
using WritingAssistant.Badge;
using WritingAssistant.Engine;
using WritingAssistant.Focus;

namespace WritingAssistant;

internal sealed partial class ReviewWindow : Form
{
    private FocusedParagraph snapshot = null!;
    private Suggestion[] suggestions = [];
    private ToneFinding[] reviewTones = [];
    private ImpactNote? reviewImpact;
    private Func<IReadOnlyCollection<string>, bool, Task<bool>> dismiss = null!;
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
    private Action? afterLauncherAccept;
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
    private volatile bool accepting;
    public bool IsApplyingSuggestion => accepting;
    private bool returningFocus;
    private bool showWithoutActivating;
    private const string CopyOnlyStatus = "Automatic changes are unavailable in this field.";

    public ReviewWindow(bool taskbarForQa, bool dark, bool launcher = false)
    {
        reviewDark = dark;
        InitializeControls(taskbarForQa, launcher);
        _ = Handle;
        Activated += (_, _) =>
        {
            if (!open || activated || pointerInline)
                return;
            activated = true;
        };
        Deactivate += (_, _) =>
        {
            if (returningFocus || pointerInline || popupRefreshing)
                return;
            if (!open || !activated)
                return;
            long activeSession = session;
            if (popup is not null)
            {
                // Menus and hosted pages may activate a separate TypeOn window.
                BeginInvoke(() =>
                {
                    if (!open || session != activeSession || returningFocus || popupRefreshing || chrome?.MenuOpen == true)
                        return;
                    GetWindowThreadProcessId(GetForegroundWindow(), out uint processId);
                    if (processId == Environment.ProcessId)
                        return;
                    trace?.Invoke("ReviewFocusChanged");
                    MarkTargetChanged();
                });
                return;
            }
            edit?.Revoke();
            trace?.Invoke("ReviewFocusChanged");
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
        FocusedTarget target,
        Func<IReadOnlyCollection<string>, bool, Task<bool>> dismiss, Action pause, Func<Task<bool>> exclude, Func<string, Task<bool>> addWord,
        Action<string>? trace, Func<bool> currentRequest, Action closed, Action? rewrite = null, Action? chat = null,
        Func<Task<bool>>? verifyGuide = null, Action? recordCorrection = null, int initialSuggestion = 0,
        Action? reviewDocument = null, DocumentContent? document = null, Action? improve = null, Rectangle? anchor = null,
        Action<NotepadAcceptedEdit>? afterNotepadAccept = null, Action<NotepadDismissRequest>? dismissAndContinue = null,
        bool pointerInline = false, Action<nint, bool>? pointerWindow = null, Func<bool>? pointerSwitchPending = null,
        LauncherPopup? launcherPopup = null, Action? afterLauncherAccept = null, Action? cancelPointerSwitch = null,
        SensitiveData previewRedaction = SensitiveData.None)
    {
        if (launcherPopup is not null)
            BeginLauncherPopup(launcherPopup);
        else if (popup is not null)
            CloseCard(restoreEditor: false);
        long activeSession = ++session;
        this.snapshot = snapshot;
        this.suggestions = suggestions;
        reviewTones = tones;
        reviewImpact = impact;
        this.dismiss = dismiss;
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
        this.afterLauncherAccept = afterLauncherAccept;
        this.dismissAndContinue = dismissAndContinue;
        this.pointerWindow = pointerWindow;
        this.pointerSwitchPending = pointerSwitchPending;
        this.cancelPointerSwitch = cancelPointerSwitch;
        lastDismissedBatch = document?.LastDismissedBatch ?? [];
        launcherContextSource = launcherLayout
            ? ContentRedaction.Apply(document?.Source?.Snapshot.Text ?? snapshot.Text, previewRedaction).Text
            : null;
        Primary.IsEnabled = AcceptAll.IsEnabled = Dismiss.IsEnabled = DismissAll.IsEnabled = ExplainFix.IsEnabled = AddWord.IsEnabled = true;
        UndoDismissAll.IsEnabled = true;
        Rewrite.Visibility = Display(Rewrite.IsEnabled = popup is null && rewrite is not null);
        Improve.Visibility = Display(Improve.IsEnabled = improve is not null);
        Chat.Visibility = Display(Chat.IsEnabled = popup is null && chat is not null);
        ReviewDocument.Visibility = Display(ReviewDocument.IsEnabled = popup is null && reviewDocument is not null);
        Occurrences.IsEnabled = DocumentOccurrences.IsEnabled = JumpToText.IsEnabled = Alternatives.IsEnabled = Pause.IsEnabled = ExcludeApp.IsEnabled = true;
        Dismiss.Content = "Dismiss";
        if (!inline && popup is null)
            Text = document is null ? "TypeOn Review" : "TypeOn Document Review";
        string scope = document?.Scope ?? (launcherLayout ? "Active paragraph" : "");
        DocumentScope.Text = scope.Length == 0 ? "" : $"·  {scope}";
        DocumentFilter.Visibility = Display(!launcherLayout && document is { Failure: null });
        if (!launcherLayout) suggestionChips.Visibility = Visibility.Collapsed;
        SetReviewFiltersEnabled(true);
        DocumentFilter.SelectedIndex = (int)DocumentSuggestionFilter.All;
        visibleDocumentSuggestions = launcherLayout ? FilterLauncherSuggestions() : document is null ? [] : suggestions;
        Suggestion[] available = UsesSuggestionList ? visibleDocumentSuggestions : suggestions;
        if (available.Length > 0 && !ReferenceEquals(available, suggestions))
        {
            int preferred = Array.IndexOf(available, suggestions[initialSuggestion]);
            initialSuggestion = Math.Max(0, preferred);
        }
        SetExtraActions(false);
        SetExplanationExpanded(false);
        ReviewSurface.ChangeView(null, 0, null, true);
        if (suggestions.Length > 0 || lastDismissedBatch.Length > 0 || tones.Length > 0 || impact is not null || improve is not null)
        {
            void Invalidate()
            {
                if (open && session == activeSession && !accepting)
                    MarkTargetChanged();
            }
            watch = document?.Source is { } source ? source.Watch(Invalidate) : NativeEditHost.Watch(snapshot, Invalidate);
        }
        SetContent(available, tones, impact, initialSuggestion);
        open = true;
        popupRefreshing = false;
        if (available.Length > 0)
            ShowReplacement(available[initialSuggestion], 0);
        if (document?.Failure is { } failure)
            ReviewStatus.Text = failure;
        AutomationProperties.SetName(ExcludeApp, $"Exclude {target.Executable}");
        if (anchor is { } location && selected is { } issue)
        {
            inlineField = target.Bounds;
            PrepareInline(issue, location, pointerInline);
        }
        else
            Place(target, tones.Length, impact is not null);
        if (popup is not null)
            SelectLauncherPage(popupPage, focus: false);
    }

    private void FocusReviewControl()
    {
        if (pointerInline) return;
        FloatingSurface.Focus(inline ? inlineAccept : DocumentOccurrences.Visibility == Visibility.Visible ? DocumentOccurrences :
            DocumentFilter.Visibility == Visibility.Visible ? DocumentFilter :
            Occurrences.Visibility == Visibility.Visible ? Occurrences : Alternatives.Visibility == Visibility.Visible ? Alternatives :
            Primary.Visibility == Visibility.Visible ? Primary : Improve.Visibility == Visibility.Visible ? Improve : MoreActions);
    }

    private void SetContent(Suggestion[] next, ToneFinding[] tones, ImpactNote? impact, int initialSuggestion)
    {
        bool hasSuggestion = next.Length > 0;
        CategoryLabel.Visibility = ExplainFix.Visibility = Primary.Visibility = Dismiss.Visibility =
            popupOriginal.Visibility = Display(hasSuggestion);
        AcceptAll.Visibility = Display(document?.Source is { CanReplaceAsBatch: true } && watch is not null && hasSuggestion);
        AcceptAll.Content = $"Accept all ({next.Length})";
        DismissAll.Visibility = Display(document?.Source is not null && next.Length > 1);
        DismissAll.Content = $"Dismiss all ({next.Length})";
        UndoDismissAll.Visibility = Display(!targetChanged && lastDismissedBatch.Length > 0);
        JumpToText.Visibility = Display(document?.Source is not null && hasSuggestion);
        Preview.Visibility = Display(hasSuggestion || (tones.Length == 0 && impact is null));
        Occurrences.Visibility = Display(!UsesSuggestionList && next.Length > 1);
        DocumentOccurrences.Visibility = Display(UsesSuggestionList && hasSuggestion);
        if (!hasSuggestion) { suggestionPosition.Text = ""; ClearSuggestionContext(); }
        keyboardHint.Text = (UsesSuggestionList && hasSuggestion) || next.Length > 1
            ? "↑ / ↓ in the list   ·   Tab for actions   ·   Esc to close"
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
        ToneDetails.Visibility = Display(tones.Length > 0);
        ImpactDetails.Text = impact is null ? "" : $"Delivery · {impact.Title}\n{impact.Explanation}";
        ImpactDetails.Visibility = Display(impact is not null);
        if (UsesSuggestionList)
        {
            UpdateReviewRows(next);
            if (hasSuggestion)
            {
                DocumentOccurrences.SelectedIndex = initialSuggestion;
                if (initialSuggestion > 0)
                    DocumentOccurrences.ScrollIntoView(DocumentOccurrences.SelectedItem);
            }
        }
        else if (next.Length > 1)
        {
            Occurrences.ItemsSource = next.Select((item, index) =>
                $"{index + 1} of {next.Length} · {item.Original} → {item.Replacements[0]}").ToArray();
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
                    _ when launcherLayout && launcherCategory.Length != 0 =>
                        $"No {SuggestionCategoryLabel(launcherCategory).ToLowerInvariant()} suggestions",
                    not null when ActiveDocumentFilter != DocumentSuggestionFilter.All =>
                        $"No {ActiveDocumentFilter.ToString().ToLowerInvariant()} suggestions",
                    not null => "No remaining suggestions",
                    _ => "No suggestions in this paragraph",
                };
            Alternatives.Visibility = AddWord.Visibility = Visibility.Collapsed;
            SetPreviewHelp("");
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
            // Show the island without taking keyboard focus from the editor.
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
            if (popup is not null)
                OpenLauncherPopup();
            else
            {
                Show();
                SetForegroundWindow(Handle);
            }
        }
        if (inline)
        {
            // The click originates in Notepad, so Windows may leave keyboard focus there.
            // Keep the borderless dropdown visible and clickable even in that case.
            SetWindowPos(Handle, -1, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); // NOSIZE, NOMOVE, NOACTIVATE
        }
        if (popup is null)
        {
            // A newly created island may not be connected when WM_ACTIVATE arrives.
            long opening = session;
            surface.Root.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (!open || opening != session || pointerInline || !NativeEditHost.IsReviewForeground(Handle)) return;
                surface.Enter();
                FocusReviewControl();
            });
        }
        trace?.Invoke("ReviewShown");
    }

    private void SelectSuggestion()
    {
        Suggestion[] visible = UsesSuggestionList ? visibleDocumentSuggestions : suggestions;
        int index = UsesSuggestionList ? DocumentOccurrences.SelectedIndex : Occurrences.SelectedIndex;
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
        AddWord.Visibility = Display(IsDictionarySuggestion(suggestion));
        bool hasAlternatives = suggestion.Replacements.Length > 1;
        Alternatives.Visibility = Display(hasAlternatives);
        updatingChoices = true;
        try
        {
            // ShowReplacement uses the suggestion directly. Avoid building
            // hidden combo items for the common single-replacement case.
            Alternatives.ItemsSource = hasAlternatives ? suggestion.Replacements : null;
            if (hasAlternatives)
                Alternatives.SelectedIndex = 0;
        }
        finally { updatingChoices = false; }
    }

    private static bool IsDictionarySuggestion(Suggestion suggestion) =>
        suggestion.Category == "spelling" && PreferenceState.DictionaryKey(suggestion.Original) is not null;

    private async void AddToDictionary()
    {
        if (!open || accepting || targetChanged || selected is not { } suggestion || !IsDictionarySuggestion(suggestion))
            return;
        long activeSession = session;
        inlineDictionary.IsEnabled = AddWord.IsEnabled = false;
        bool saved = await addWord(suggestion.Original);
        if (!open || activeSession != session)
            return;
        inlineDictionary.IsEnabled = AddWord.IsEnabled = !targetChanged;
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
        Primary.Content = watch is null || edit.RequiresCopy ? "Copy suggestion" : snapshot.UsesComposerPaste ? "Copy and replace" : "Accept";
        if (targetChanged)
            MarkTargetChanged();
        else
            ReviewStatus.Text = watch is null ? CopyOnlyStatus : edit.RequiresCopy
                ? "Copy this suggestion to keep the original formatting intact." : snapshot.UsesComposerPaste
                ? "Replacing copies the suggestion to the clipboard and pastes it in the draft." : "";
    }

    private void SetPreview(Suggestion suggestion, string replacement)
    {
        CategoryLabel.Text = launcherLayout ? SuggestionCategoryLabel(SuggestionCategory(suggestion)) :
            suggestion.Source == "organization" ? "Organization style" :
            $"{char.ToUpperInvariant(suggestion.Category[0])}{suggestion.Category[1..]}";
        popupOriginal.Text = suggestion.Original;
        Change.Text = replacement;
        SetSuggestionContext(suggestion, replacement);
        Explanation.Text = suggestion.Explanation;
        ExplainFix.Visibility = Display(!string.IsNullOrWhiteSpace(Explanation.Text));
        if (explanationExpanded && ExplainFix.Visibility != Visibility.Visible)
            SetExplanationExpanded(false);
        string context = $"{CategoryLabel.Text}. Replace {suggestion.Original} with {replacement}.";
        SetPreviewHelp(context);
    }

    private void SetPreviewHelp(string context)
    {
        AutomationProperties.SetHelpText(Occurrences, context);
        AutomationProperties.SetHelpText(DocumentOccurrences, context);
        AutomationProperties.SetHelpText(Alternatives, context);
        AutomationProperties.SetHelpText(Primary, context);
    }

    private void MarkTargetChanged()
    {
        targetChanged = true;
        edit?.Revoke();
        EnableInlineChoices(false);
        ToneDetails.Visibility = ImpactDetails.Visibility = Visibility.Collapsed;
        ExplainFix.IsEnabled = false;
        SetReviewFiltersEnabled(false);
        DismissAll.IsEnabled = false;
        UndoDismissAll.Visibility = Visibility.Collapsed;
        SetExplanationExpanded(false);
        if (!accepting)
        {
            Primary.IsEnabled = AcceptAll.IsEnabled = Dismiss.IsEnabled = false;
            Alternatives.IsEnabled = JumpToText.IsEnabled = ReviewDocument.IsEnabled = false;
            inlineDictionary.IsEnabled = AddWord.IsEnabled = false;
            Rewrite.IsEnabled = Improve.IsEnabled = false;
            Chat.IsEnabled = false;
            ReviewStatus.Text = "The draft changed. Return to the editor and open a fresh suggestion.";
        }
    }

    private void Place(FocusedTarget target, int toneCount, bool hasImpact)
    {
        if (launcherDock is { } launcher)
        {
            PlaceLauncherPopup(launcher);
            return;
        }
        var field = target.Bounds;
        Screen display = Screen.FromRectangle(field);
        Rectangle work = display.WorkingArea;
        int dpi = FloatingSurface.DisplayDpi(display, target.Field.Window.Handle);
        int Scale(int dip) => (int)((dip * dpi + 48) / 96);
        int width = Math.Min(work.Width, Scale(document is not null ? 485 : 418));
        int height = Math.Min(work.Height, Scale((document is { Failure: null } ? 650 : document is not null ? 495 : 480) +
            (!UsesSuggestionList && suggestions.Length > 1 ? 36 : 0) +
            (suggestions.Any(item => item.Replacements.Length > 1) ? 58 : 0) +
            (suggestions.Any(item => item.Category is "clarity" or "delivery") ? 125 : 0) +
            (toneCount == 0 ? 0 : 32 + 48 * toneCount) + (hasImpact ? 90 : 0)));
        int gap = Scale(8);
        int workRight = work.X + work.Width;
        int workBottom = work.Y + work.Height;
        bool besideField = field.Right + gap + width <= workRight;
        bool insideField = !besideField && field.Width >= width + 2 * gap && field.Height >= height + 2 * gap;
        int left = besideField ? field.Right + gap : field.Right - width - (insideField ? gap : 0);
        int below = field.Bottom + gap;
        int top = insideField ? field.Top + gap : besideField ? field.Top : below + height <= workBottom ? below : field.Top - height - gap;
        Bounds = new(Math.Clamp(left, work.X, workRight - width), Math.Clamp(top, work.Y, workBottom - height), width, height);
    }

    private Func<Task<bool>>? verifyGuide;

    private async void AcceptReview(bool keyboard = false)
    {
        if (!open || accepting || targetChanged || edit is not { } action || !currentRequest())
            return;

        await ApplyReview(action, selected?.Source == "organization", keyboard);
    }

    private async Task ApplyReview(ReviewEdit action, bool requiresGuide, bool keyboard, int batchCount = 0)
    {
        if (requiresGuide)
        {
            long guideSession = session;
            accepting = true;
            EnableInlineChoices(false);
            Primary.IsEnabled = AcceptAll.IsEnabled = DismissAll.IsEnabled = Alternatives.IsEnabled = Occurrences.IsEnabled = DocumentOccurrences.IsEnabled =
                ExplainFix.IsEnabled = false;
            SetReviewFiltersEnabled(false);
            UndoDismissAll.IsEnabled = false;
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
            Primary.IsEnabled = AcceptAll.IsEnabled = DismissAll.IsEnabled = Alternatives.IsEnabled = Occurrences.IsEnabled =
                DocumentOccurrences.IsEnabled = true;
            SetReviewFiltersEnabled(true);
            UndoDismissAll.IsEnabled = true;
            EnableInlineChoices(true);
        }

        if (watch is null || action.RequiresCopy)
        {
            if (action.Replacement.Length == 0)
                ReviewStatus.Text = "Remove the highlighted text manually.";
            else if (WritingClipboard.TryCopy(action.Replacement))
            {
                trace?.Invoke("ReviewCopied");
                Announce("Suggestion copied.");
                if (popup is not null)
                    ReviewStatus.Text = "Suggestion copied.";
                else
                    CloseCard(restoreEditor: true);
            }
            else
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
        Primary.IsEnabled = AcceptAll.IsEnabled = Dismiss.IsEnabled = DismissAll.IsEnabled = ExplainFix.IsEnabled = Improve.IsEnabled = false;
        UndoDismissAll.IsEnabled = false;
        Occurrences.IsEnabled = DocumentOccurrences.IsEnabled = Alternatives.IsEnabled = JumpToText.IsEnabled =
            ReviewDocument.IsEnabled = Pause.IsEnabled = ExcludeApp.IsEnabled = false;
        SetReviewFiltersEnabled(false);
        if (keyboard)
        {
            trace?.Invoke("ReviewKeyboardAccept");
            // Finish routing key-up before returning focus to the editor.
            await Task.Yield();
        }
        else
        {
            // A second pointer click must not land in the editor.
            await Task.Delay((int)GetDoubleClickTime());
        }
        if (!open || session != activeSession)
            return;
        if (!permitted())
        {
            CloseCard(restoreEditor: false);
            return;
        }

        returningFocus = true;
        bool restored = (pointerInline && NativeEditHost.IsActive(snapshot)) || NativeEditHost.TryRestore(snapshot, Handle);
        // Browser range confirmation and clipboard preparation can take time.
        // Keep the nonactivating card visible until the edit is confirmed.
        if (restored && inline && snapshot.UsesComposerPaste)
            ReviewStatus.Text = "Checking the selection and applying the correction...";
        else if (restored && popup is null)
            Hide();
        EditOutcome outcome = EditOutcome.Stale;
        if (restored)
        {
            trace?.Invoke(batchCount > 0 ? "ReviewAcceptAllDispatched" : "ReviewAcceptDispatched");
            outcome = await action.ApplyFromReviewAsync(permitted);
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
            Action? refreshLauncher = afterLauncherAccept;
            CloseCard(restoreEditor: false, preserveLauncher: refreshLauncher is not null);
            if (refreshLauncher is not null)
                refreshLauncher();
            else if (action.NotepadAcceptance is { } accepted)
                advance?.Invoke(accepted);
            var reader = await ReviewSpeech.AnnounceApplied(confirmed, multiple: batchCount > 1,
                returningLauncher: refreshLauncher is null ? 0 : Handle);
            if (reader != ReviewReader.None)
                report?.Invoke($"ReviewSpokenConfirmation.{reader}");
            return;
        }

        accepting = false;
        edit?.Revoke();
        edit = null;
        selected = null;
        bool offerCopy = inline && restored && outcome == EditOutcome.Unavailable &&
            snapshot.UsesComposerPaste && action.Replacement.Length > 0 && !targetChanged && currentRequest();
        if (offerCopy) OfferInlineCopy(action.Replacement, requiresGuide);
        ReviewStatus.Text = outcome switch
        {
            EditOutcome.Unconfirmed => "TypeOn couldn’t confirm the change. Check the draft.",
            EditOutcome.Unavailable when snapshot.UsesComposerPaste =>
                "No paste was sent. " + (action.ComposerFailureHint ?? "Check the draft and clipboard.") +
                (offerCopy ? " Copy instead replaces clipboard contents." : " Reopen to retry."),
            _ => "The draft changed or is unavailable. Reopen the suggestion to try again.",
        };
        inlineIssue = null;
        SetExplanationExpanded(false);
        Dismiss.Content = "Close";
        Dismiss.IsEnabled = true;
        if (inline)
        {
            inlineDismiss.Content = "Close";
            inlineDismiss.IsEnabled = true;
        }
        if (!restored)
        {
            if (!inline)
                FloatingSurface.Focus(Dismiss);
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
            Announce("Suggestion dismissed.");
            if (launcherDock is not null && !targetChanged && currentRequest())
            {
                RemoveLauncherSuggestion(suggestion);
                return;
            }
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
        ExcludeApp.IsEnabled = false;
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

    public void CloseCard(bool restoreEditor, FocusedParagraph? expected = null, bool preserveLauncher = false)
    {
        if (expected is not null && (!open || !ReferenceEquals(snapshot, expected)))
            return;
        if (!open)
        {
            bool closeLauncher = popup is not null && !preserveLauncher;
            if (closeLauncher)
            {
                Hide();
                EndLauncherPopup();
            }
            return;
        }
        open = false;
        edit?.Revoke();
        watch?.Dispose();
        if (restoreEditor && NativeEditHost.TryRestore(snapshot, Handle))
            trace?.Invoke("ReviewFocusRestored");
        if (!preserveLauncher)
            Hide();
        trace?.Invoke("ReviewClosed");
        ClearInline();
        watch = null;
        edit = null;
        selected = null;
        snapshot = null!;
        trace = null;
        dismiss = null!;
        pause = null!;
        exclude = null!;
        addWord = null!;
        rewrite = improve = chat = reviewDocument = null;
        afterNotepadAccept = null;
        afterLauncherAccept = null;
        dismissAndContinue = null;
        document = null;
        reviewTones = [];
        reviewImpact = null;
        launcherContextSource = null;
        currentRequest = null!;
        suggestions = visibleDocumentSuggestions = [];
        lastDismissedBatch = [];
        activated = accepting = returningFocus = targetChanged = false;
        Occurrences.IsDropDownOpen = Alternatives.IsDropDownOpen = DocumentFilter.IsDropDownOpen = false;
        ClearContent();
        Action? finished = closed;
        closed = null;
        finished?.Invoke();
        if (preserveLauncher && popup is not null)
        {
            popupRefreshing = true;
            popupNotice = "Checking the updated draft…";
            SelectLauncherPage(popupPage, focus: false, navigate: false);
        }
        else
            EndLauncherPopup();
    }

    private void ClearContent()
    {
        Occurrences.ItemsSource = null;
        ClearReviewRows();
        Alternatives.ItemsSource = null;
        occurrencesLabel.Text = "";
        SetExplanationExpanded(false);
        CategoryLabel.Text = Change.Text = Explanation.Text = ToneDetails.Text = ImpactDetails.Text = ReviewStatus.Text = "";
        ClearSuggestionContext();
        popupOriginal.Text = suggestionPosition.Text = "";
        SetPreviewHelp("");
    }

    public void Destroy()
    {
        CloseCard(restoreEditor: false);
        destroying = true;
        pointerReviewTimer.Dispose();
        surface.Dispose();
        Close();
        Dispose();
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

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
