using System.Windows.Forms.Automation;
using WritingAssistant.Engine;
using WritingAssistant.Focus;

namespace WritingAssistant;

internal sealed partial class ReviewWindow
{
    internal sealed record DocumentContent(NotepadDocument? Source, IReadOnlyDictionary<string, int> Paragraphs,
        string Scope, string? Failure, Suggestion[] LastDismissedBatch, Func<IReadOnlyCollection<string>, Task<bool>> RestoreDismissed);

    private Suggestion[] visibleDocumentSuggestions = [];
    private Suggestion[] lastDismissedBatch = [];
    private bool refreshingDocumentSuggestions;
    private DocumentSuggestionFilter ActiveDocumentFilter => (DocumentSuggestionFilter)DocumentFilter.SelectedIndex;

    private async void AcceptDocumentSuggestions()
    {
        if (!open || accepting || targetChanged || watch is null || !currentRequest() ||
            document?.Source is not { CanReplaceAsBatch: true } source || visibleDocumentSuggestions.Length == 0)
            return;

        Suggestion[] visible = visibleDocumentSuggestions;
        if (DocumentReview.PlanReplacement(source.Snapshot.Text, visible) is not { } plan)
        {
            ReviewStatus.Text = "These suggestions can’t be applied together. Review them individually.";
            ReviewStatus.AccessibilityObject.RaiseAutomationNotification(AutomationNotificationKind.Other,
                AutomationNotificationProcessing.MostRecent, ReviewStatus.Text);
            return;
        }

        var action = source.EditBatch(plan.Start, plan.End, plan.Original, plan.Text);
        await ApplyReview(action, visible.Any(suggestion => suggestion.Source == "organization"), batchCount: visible.Length);
    }

    private void ChangeDocumentFilter()
    {
        if (!open || document is null || accepting || targetChanged || !currentRequest())
            return;

        RefreshDocumentSuggestions(selected?.OccurrenceId, 0);
        trace?.Invoke($"ReviewDocumentFilter{ActiveDocumentFilter}");
        occurrencesLabel.AccessibilityObject.RaiseAutomationNotification(AutomationNotificationKind.Other,
            AutomationNotificationProcessing.MostRecent, occurrencesLabel.Text);
    }

    private void RefreshDocumentSuggestions(string? preferredOccurrence, int fallbackIndex)
    {
        visibleDocumentSuggestions = launcherLayout ? FilterLauncherSuggestions() : DocumentReview.Filter(suggestions, ActiveDocumentFilter);
        int index = Array.FindIndex(visibleDocumentSuggestions, item => item.OccurrenceId == preferredOccurrence);
        if (index < 0)
            index = Math.Min(fallbackIndex, Math.Max(0, visibleDocumentSuggestions.Length - 1));

        refreshingDocumentSuggestions = true;
        ReviewSurface.SuspendLayout();
        try
        {
            edit?.Revoke();
            edit = null;
            selected = null;
            SetExplanationExpanded(false);
            ReviewStatus.Text = "";
            SetContent(visibleDocumentSuggestions, reviewTones, reviewImpact, index);
            if (visibleDocumentSuggestions.Length > 0)
                ShowReplacement(visibleDocumentSuggestions[index], 0);
        }
        finally
        {
            refreshingDocumentSuggestions = false;
            ReviewSurface.ResumeLayout(true);
        }
    }

    private async void DismissDocumentSuggestions(Suggestion[] items, bool allVisible)
    {
        if (!open || accepting || targetChanged || document?.Source is null || !currentRequest() || items.Length == 0)
            return;

        int previous = DocumentOccurrences.SelectedIndex;
        var occurrences = items.Select(item => item.OccurrenceId).ToHashSet(StringComparer.Ordinal);
        long activeSession = session;
        accepting = true;
        bool saved = await dismiss(occurrences, allVisible);
        if (!FinishDismissalUpdate(activeSession, saved))
            return;

        suggestions = suggestions.Where(item => !occurrences.Contains(item.OccurrenceId)).ToArray();
        if (allVisible)
        {
            lastDismissedBatch = items;
            SetExtraActions(false);
        }
        RefreshDocumentSuggestions(null, Math.Max(0, previous));
        FocusDocumentSuggestions();
        ReviewStatus.Text = items.Length == 1 ? "Suggestion dismissed." : $"{items.Length} suggestions dismissed.";
        trace?.Invoke(allVisible ? "ReviewDocumentDismissedAll" : "ReviewDismissed");
        AccessibilityObject.RaiseAutomationNotification(AutomationNotificationKind.ActionCompleted,
            AutomationNotificationProcessing.ImportantMostRecent, ReviewStatus.Text);
    }

    private async void UndoDocumentDismissAll()
    {
        if (!open || accepting || targetChanged || document is not { Source: not null } active ||
            !currentRequest() || lastDismissedBatch.Length == 0)
            return;

        Suggestion[] batch = lastDismissedBatch;
        long activeSession = session;
        accepting = true;
        bool saved = await active.RestoreDismissed(batch.Select(item => item.OccurrenceId).ToArray());
        if (!FinishDismissalUpdate(activeSession, saved))
            return;

        lastDismissedBatch = [];
        suggestions = suggestions.Concat(batch).OrderBy(item => item.Start).ToArray();
        RefreshDocumentSuggestions(selected?.OccurrenceId, 0);
        FocusDocumentSuggestions();
        ReviewStatus.Text = $"{batch.Length} suggestions restored.";
        trace?.Invoke("ReviewDocumentDismissAllUndone");
        AccessibilityObject.RaiseAutomationNotification(AutomationNotificationKind.ActionCompleted,
            AutomationNotificationProcessing.ImportantMostRecent, ReviewStatus.Text);
    }

    private void FocusDocumentSuggestions()
    {
        if (visibleDocumentSuggestions.Length > 0)
            DocumentOccurrences.Focus();
        else if (!launcherLayout)
            DocumentFilter.Focus();
        else if (suggestionChips.Visible && categoryChips.TryGetValue(launcherCategory, out var chip))
            chip.Focus();
        else
            MoreActions.Focus();
    }

    private bool FinishDismissalUpdate(long activeSession, bool saved)
    {
        if (!open || session != activeSession)
            return false;

        accepting = false;
        if (targetChanged || !currentRequest())
        {
            MarkTargetChanged();
            return false;
        }
        if (!saved)
            ReviewStatus.Text = "TypeOn couldn’t update the dismissal history. Reopen review to try again.";
        return saved;
    }

    private async void RevealDocumentSuggestion()
    {
        if (!open || accepting || targetChanged || selected is not { } suggestion ||
            document?.Source is not { } source || !currentRequest())
            return;

        long activeSession = session;
        Func<bool> permitted = currentRequest;
        returningFocus = true;
        if (!NativeEditHost.TryRestore(snapshot, Handle))
        {
            returningFocus = false;
            ReviewStatus.Text = "TypeOn couldn’t return to the editor. Try again.";
            return;
        }

        accepting = true;
        Hide();
        bool located = await Task.Run(() => permitted() && source.Reveal(suggestion.Start, suggestion.End, suggestion.Original));
        if (!open || session != activeSession)
            return;
        trace?.Invoke(located ? "ReviewDocumentJumped" : "ReviewDocumentJumpUnavailable");
        if (located || !NativeEditHost.IsActive(snapshot))
        {
            CloseCard(restoreEditor: false);
            return;
        }

        returningFocus = accepting = false;
        MarkTargetChanged();
        ReviewStatus.Text = "TypeOn couldn’t locate this text. Open a fresh document review.";
        showWithoutActivating = true;
        Show();
        showWithoutActivating = false;
    }
}
