using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using TypeOn.Preferences;
using WritingAssistant.Engine;

namespace WritingAssistant;

public sealed partial class MainWindow
{
    private sealed record DraftOptionsState(bool Live);
    private DispatcherQueueTimer? liveTimer;
    private bool preserveReview;
    private bool welcomePending;
    private readonly DraftReview draftReview = new();

    private void InitializeReviewOptions(string directory)
    {
        var path = Path.Combine(directory, "draft-review.json");
        try
        {
            LiveChecking.IsChecked = PreferenceFiles.Read<DraftOptionsState>(path)?.Live ?? true;
        }
        catch (Exception error) when (IsPreferenceError(error))
        {
            LiveChecking.IsChecked = false;
            DocumentStatus.Text = "Couldn’t read automatic review settings. Use Check now or enable live checks.";
        }
        liveTimer = DispatcherQueue.CreateTimer();
        liveTimer.IsRepeating = false;
        liveTimer.Tick += async (_, _) =>
        {
            if (!LiveEligible)
                return;
            if (checking || draftCommandRunning)
                ScheduleLiveCheck();
            else
                await CheckDraft(includeGuide: false);
        };
        LiveChecking.Click += (_, _) =>
        {
            bool enabled = LiveChecking.IsChecked == true;
            try
            {
                PreferenceFiles.Save(path, new DraftOptionsState(enabled));
                DocumentStatus.Text = enabled ? "Live checks run on this device." : "Use Check now when you’re ready.";
            }
            catch (Exception error) when (IsPreferenceError(error))
            {
                DocumentStatus.Text = "This change applies until you close TypeOn. The setting couldn’t be saved.";
            }
            ScheduleLiveCheck();
        };
        SettingsSection.SelectionChanged += (_, _) =>
        {
            var cards = new[] { LanguageSettings, DictionarySettings, AppearanceSettings, KeyboardSettings, SelectionSettings, ModelSettings };
            for (int i = 0; i < cards.Length; i++)
                cards[i].Visibility = SettingsSection.SelectedIndex == i ? Visibility.Visible : Visibility.Collapsed;
            if (SettingsSection.SelectedIndex >= 0)
                WorkspaceLayout.Reveal(cards[SettingsSection.SelectedIndex]);
            if (ModelSettings.Visibility == Visibility.Visible)
                _ = RefreshWritingModels();
        };
        SettingsSection.SelectedIndex = 0;
    }

    private bool LiveEligible => LiveChecking.IsChecked == true && CanCheck && !quitting &&
        Sample.Text.Length <= DraftLibrary.MaxLength && !string.IsNullOrWhiteSpace(Sample.Text);

    private void ScheduleLiveCheck()
    {
        liveTimer?.Stop();
        if (liveTimer is null || !LiveEligible || sampleAnalysis != null)
            return;
        liveTimer.Interval = TimeSpan.FromMilliseconds(Sample.Text.Length > 4096 ? 800 : 360);
        liveTimer.Start();
    }

    private bool OtherCategoriesAvailable => displayedSuggestions.Length == 0 &&
        sampleAnalysis is { } analysis && analysis.Suggestions.Length > draftReview.DismissalCount;

    private void UpdateReviewShortcut()
    {
        int count = displayedSuggestions.Length;
        JumpToSuggestions.Visibility = sampleAnalysis is { Suggestions.Length: > 0 } && SuggestionsColumn.Width.Value == 0
            ? Visibility.Visible : Visibility.Collapsed;
        JumpToSuggestions.Content = count switch
        {
            0 when OtherCategoriesAvailable => "Review all suggestions",
            0 => "Review dismissed suggestions",
            1 => "Review 1 suggestion",
            _ => $"Review {count} suggestions",
        };
    }

    private void JumpToDraftReview(object sender, RoutedEventArgs args) => ShowDraftReview();

    private void ShowDraftReview()
    {
        if (sampleAnalysis is not { } analysis)
            return;
        if (OtherCategoriesAvailable)
        {
            sampleSuggestionFilter = "all";
            UpdateSampleFilterChips();
            RefreshSampleSuggestions(analysis);
        }
        SuggestionsPane.StartBringIntoView(new BringIntoViewOptions
        {
            VerticalAlignmentRatio = 0,
            AnimationDesired = WorkspaceLayout.MotionEnabled,
        });
        if (displayedSuggestions.Length == 0 && draftReview.HasDismissals)
            UndoDismissed.Focus(FocusState.Programmatic);
        else
        {
            var selected = SuggestionFilters.Children.OfType<ToggleButton>().FirstOrDefault(button => button.IsChecked == true);
            (selected ?? FilterAllSuggestions).Focus(FocusState.Programmatic);
        }
    }

    private void ReturnToDraftEditor(object sender, RoutedEventArgs args) => FocusDraftEditor();

    private void FocusDraftEditor()
    {
        if (launcherReview is { HasLauncherPopup: true, Destination: LauncherDestination.Suggestions } &&
            activeLauncherPopup?.WritingDesk == true)
            launcherReview.SelectLauncherPage(LauncherDestination.Proofread, focus: false, navigate: false);
        Sample.Focus(FocusState.Programmatic);
        Sample.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = WorkspaceLayout.MotionEnabled });
    }

    private void UndoDraftEdit(object sender, RoutedEventArgs args)
    {
        if (!Sample.IsReadOnly && Sample.CanUndo)
            Sample.Undo();
        Sample.Focus(FocusState.Programmatic);
    }

    private void RedoDraftEdit(object sender, RoutedEventArgs args)
    {
        if (!Sample.IsReadOnly && Sample.CanRedo)
            Sample.Redo();
        Sample.Focus(FocusState.Programmatic);
    }

    private void NextSuggestion(object sender, RoutedEventArgs args) => MoveSuggestion(1);
    private void PreviousSuggestion(object sender, RoutedEventArgs args) => MoveSuggestion(-1);

    private void MoveSuggestion(int step)
    {
        int count = SampleSuggestionPicker.Items.Count;
        if (count > 0)
            SampleSuggestionPicker.SelectedIndex = (SampleSuggestionPicker.SelectedIndex + step + count) % count;
    }

    private bool CurrentDraftReview(AnalysisResult analysis) =>
        !quitting && ProofreadPage.Visibility == Visibility.Visible && CanCheck && !checking && !draftCommandRunning &&
        ReferenceEquals(sampleAnalysis, analysis) &&
        revision == analysis.Revision && writingSnapshot.Version == analysis.PreferencesVersion &&
        Sample.Text == observedDraft;

    private void UndoDraftDismissal(object sender, RoutedEventArgs args)
    {
        if (sampleAnalysis is not { } analysis || !CurrentDraftReview(analysis) ||
            draftReview.UndoDismissal(analysis.Suggestions) is not { } restored)
            return;
        if (!draftReview.Includes(restored, sampleSuggestionFilter))
        {
            sampleSuggestionFilter = "all";
            UpdateSampleFilterChips();
        }
        RefreshSampleSuggestions(analysis, restored);
        FocusReviewAction();
    }

    private void RestoreDraftSuggestions(object sender, RoutedEventArgs args)
    {
        if (sampleAnalysis is not { } analysis || !CurrentDraftReview(analysis) ||
            draftReview.UndoDismissal(analysis.Suggestions) is not { } restored)
            return;
        draftReview.RestoreDismissed();
        sampleSuggestionFilter = "all";
        UpdateSampleFilterChips();
        RefreshSampleSuggestions(analysis, restored);
        FocusReviewAction();
    }

    private void UpdateReviewInsights(AnalysisResult? analysis)
    {
        int dismissed = analysis is null ? 0 : draftReview.DismissalCount;
        DismissalActions.Visibility = dismissed > 0 ? Visibility.Visible : Visibility.Collapsed;
        RestoreDismissed.Visibility = dismissed > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (analysis is null)
        {
            ReviewBreakdown.Text = "Check the draft to see a breakdown by category.";
            return;
        }
        var counts = analysis.Suggestions.Where(s => draftReview.Includes(s, "all"))
            .GroupBy(Category).OrderByDescending(g => g.Count()).Select(g => $"{g.Key}  ·  {g.Count()}");
        ReviewBreakdown.Text = analysis.Suggestions.Length == 0 ? "No suggestions found." :
            string.Join(Environment.NewLine, counts.Append($"{dismissed} dismissed"));
    }
}
