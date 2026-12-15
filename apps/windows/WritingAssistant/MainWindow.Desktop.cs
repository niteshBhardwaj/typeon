using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Windows.UI.Text;
using WritingAssistant.Engine;

namespace WritingAssistant;

public sealed partial class MainWindow
{
    private bool checking;
    private bool recheckAfterEdit;
    private string observedDraft = "";
    private AnalysisResult? sampleAnalysis;
    // Rebuilt on analysis, filter and dismissal changes. Navigating the
    // picker and repainting the editor can reuse the exact same ordering.
    private Suggestion[] displayedSuggestions = [];
    private string sampleSuggestionFilter = "all";
    private void InitializeDesktop(bool showFirstUse)
    {
        welcomePending = showFirstUse;
        foreach (var status in new[] { GuidedWritingStatus, WorkspaceStatus, ManagedStatus, KnowledgeStatus, ProgressStatus,
            DocumentStatus, ProgressSummary, ExclusionsStatus, SyncStatus, ShortcutStatus, WritingStatus })
            WorkspaceLayout.CollapseWhenEmpty(status);
        Sample.GotFocus += (_, _) =>
        {
            Sample.ClearValue(Control.ForegroundProperty);
            SampleDecorationOverlay.Visibility = Visibility.Collapsed;
        };
        Sample.SizeChanged += (_, _) => UpdateSampleDecorationOverlay(sampleAnalysis);
        Sample.LostFocus += (_, _) => UpdateSampleDecorationOverlay(sampleAnalysis);
        ShowDesktopPage(showFirstUse ? LauncherDestination.GetStarted : LauncherDestination.Proofread);
    }

    private void ShowDesktopPage(LauncherDestination destination)
    {
        var page = destination switch
        {
            LauncherDestination.Proofread => ProofreadPage,
            LauncherDestination.WritingTools => ToolsPage,
            LauncherDestination.Preferences => PreferencesPage,
            LauncherDestination.Privacy => PrivacyPage,
            LauncherDestination.Connections => ConnectionsPage,
            LauncherDestination.GetStarted => FirstUsePage,
            _ => throw new ArgumentOutOfRangeException(nameof(destination)),
        };
        bool entering = page.Visibility != Visibility.Visible;
        foreach (var view in new[] { FirstUsePage, ProofreadPage, ToolsPage, PreferencesPage, PrivacyPage, ConnectionsPage })
            view.Visibility = page == view ? Visibility.Visible : Visibility.Collapsed;
        ChatPageHost.Visibility = Visibility.Collapsed;
        if (launcherWorkspaceRoot != null && !navigatingLauncher)
            launcherReview?.SelectLauncherPage(destination, focus: false, navigate: false);
        if (entering)
            WorkspaceLayout.Reveal(page);
        if (entering && page == PreferencesPage && ModelSettings.Visibility == Visibility.Visible)
            _ = RefreshWritingModels();
    }

    private void ShowChatPage()
    {
        FirstUsePage.Visibility = ProofreadPage.Visibility = ToolsPage.Visibility = PreferencesPage.Visibility =
            PrivacyPage.Visibility = ConnectionsPage.Visibility = Visibility.Collapsed;
        ChatPageHost.Visibility = Visibility.Visible;
        WorkspaceLayout.Reveal(ChatPageHost);
    }

    private void ReturnToWritingTools()
    {
        ShowDesktopPage(LauncherDestination.WritingTools);
    }

    private void OpenPrivacyHelp(object sender, RoutedEventArgs args)
    {
        ShowDesktopPage(LauncherDestination.Privacy);
    }

    private void OpenShortcutHelp(object sender, RoutedEventArgs args)
    {
        SettingsSection.SelectedIndex = 3;
        ShowDesktopPage(LauncherDestination.Preferences);
    }

    private void OpenConnections(object sender, RoutedEventArgs args)
    {
        ShowDesktopPage(LauncherDestination.Connections);
    }

    private double WorkspaceTextScale => Math.Max(1, systemAppearance.TextScaleFactor);
    private void LayoutToolCards(object sender, SizeChangedEventArgs args) =>
        ArrangeToolCards((Grid)sender, args.NewSize.Width);

    private void ArrangeToolCards(Grid pair, double width)
    {
        bool wide = WorkspaceSizing.PairTools(width, WorkspaceTextScale);
        pair.ColumnSpacing = wide ? 16 : 0;
        pair.RowSpacing = wide ? 0 : 16;
        pair.ColumnDefinitions[1].Width = wide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        var second = (FrameworkElement)pair.Children[1];
        Grid.SetColumn(second, wide ? 1 : 0);
        Grid.SetRow(second, wide ? 0 : 1);
    }

    private bool ReviewMotionEnabled => systemAppearance.AnimationsEnabled &&
        !System.Windows.Forms.SystemInformation.HighContrast;

    private void LayoutShortcutFields(object sender, SizeChangedEventArgs args) =>
        ArrangeShortcutFields(args.NewSize.Width);

    private void ArrangeShortcutFields(double width)
    {
        double keyWidth = WorkspaceSizing.ShortcutColumn(width, WorkspaceTextScale);
        bool together = keyWidth > 0;
        ShortcutKeyColumn.Width = new GridLength(keyWidth);
        ShortcutFields.ColumnSpacing = together ? 12 : 0;
        ShortcutFields.RowSpacing = together ? 0 : 8;
        Grid.SetColumn(ShortcutKey, together ? 1 : 0);
        Grid.SetRow(ShortcutKey, together ? 0 : 1);
    }

    private void LayoutProofreading(object sender, SizeChangedEventArgs args) =>
        ArrangeProofreading(args.NewSize.Width);

    private void ArrangeProofreading(double width)
    {
        double reviewWidth = WorkspaceSizing.ReviewColumn(width, WorkspaceTextScale);
        bool sideBySide = reviewWidth > 0;
        SuggestionsColumn.Width = new GridLength(reviewWidth);
        ProofreadLayout.ColumnSpacing = sideBySide ? 18 : 0;
        ProofreadLayout.RowSpacing = sideBySide ? 0 : 16;
        Grid.SetColumn(SuggestionsPane, sideBySide ? 1 : 0);
        Grid.SetRow(SuggestionsPane, sideBySide ? 0 : 1);
        Sample.MinHeight = sideBySide ? 280 : 154;
        ReturnToDraft.Visibility = sideBySide ? Visibility.Collapsed : Visibility.Visible;
        UpdateReviewShortcut();
    }

    private void LayoutSuggestionNavigation(object sender, SizeChangedEventArgs args) =>
        ArrangeSuggestionNavigation(args.NewSize.Width);

    private void ArrangeSuggestionNavigation(double width)
    {
        bool stacked = WorkspaceSizing.StackNavigation(width, WorkspaceTextScale);
        Grid.SetColumn(SampleSuggestionPicker, stacked ? 0 : 1);
        Grid.SetColumnSpan(SampleSuggestionPicker, stacked ? 3 : 1);
        Grid.SetRow(PreviousDraftSuggestion, stacked ? 1 : 0);
        Grid.SetRow(NextDraftSuggestion, stacked ? 1 : 0);
        SuggestionNavigation.RowSpacing = stacked ? 6 : 0;
        SuggestionPosition.Visibility = stacked ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool CanStartDraftCheck => CanCheck && !checking && !draftCommandRunning;
    private bool CanUseSample => savedDraft is null && sharedDraft is null && importedDraftName is null;

    private void RefreshDraftControls()
    {
        // Read the WinUI editor once for this refresh, even on a large draft.
        string text = Sample.Text;
        bool empty = string.IsNullOrWhiteSpace(text);
        bool offerSample = CanUseSample && empty;
        bool ready = CanStartDraftCheck;
        UndoDraft.IsEnabled = CanEditDraft && !draftCommandRunning && Sample.CanUndo;
        RedoDraft.IsEnabled = CanEditDraft && !draftCommandRunning && Sample.CanRedo;
        OnlineOptions.Visibility = !empty && sharedDraft is null ? Visibility.Visible : Visibility.Collapsed;
        LiveChecking.IsEnabled = CanCheck;
        CheckButton.IsEnabled = ready && !empty;
        CheckButton.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        LoadSampleButton.Visibility = offerSample ? Visibility.Visible : Visibility.Collapsed;
        LoadSampleButton.IsEnabled = ready;
        FirstUseSampleButton.Content = offerSample ? "Try a sample" : "Open your draft";
        FirstUseSampleButton.IsEnabled = !offerSample || LoadSampleButton.IsEnabled;
        RefreshDraftLibraryControls(text);
    }

    private void ResetSampleAnalysis(bool keepDecisions = false)
    {
        currentDraftAction = null;
        sampleAnalysis = null;
        displayedSuggestions = [];
        if (!keepDecisions)
        {
            draftReview.Clear();
            sampleSuggestionFilter = "all";
        }
        UpdateReviewInsights(null);
        UpdateReviewShortcut();
        SampleSuggestionPicker.ItemsSource = null;
        SuggestionNavigation.Visibility = Visibility.Collapsed;
        SampleSuggestions.Children.Clear();
        SampleSuggestions.Visibility = Visibility.Collapsed;
        SuggestionFilters.Visibility = Visibility.Collapsed;
        AcceptAllSampleSuggestions.Visibility = Visibility.Collapsed;
        SampleDecorationOverlay.Blocks.Clear();
        SampleDecorationOverlay.Visibility = Visibility.Collapsed;
        Sample.ClearValue(Control.ForegroundProperty);
        Result.Text = !CanCheck ? "Checking is off. Review Privacy and apps to resume." : string.IsNullOrWhiteSpace(Sample.Text)
            ? "Write a draft or try the sample to see suggestions here."
            : Sample.Text.Length > DraftLibrary.MaxLength ? "Use Check now to review this long draft."
            : "Check your draft for spelling, grammar and style.";
        RefreshDraftControls();
    }

    private async void OnDraftChanged(object sender, TextChangedEventArgs args) => await ObserveDraftChange();

    private async Task ObserveDraftChange()
    {
        if (observedDraft == Sample.Text)
            return;
        observedDraft = Sample.Text;
        revision++;
        bool keep = preserveReview;
        // Only continue a guide review after accepting one of its suggestions.
        // Practice drafts and inference previews start a new local review.
        bool continueGuide = keep && sampleAnalysis?.Guide is not null;
        preserveReview = false;
        ResetSampleAnalysis(keep);
        InvalidateInference();
        if (!recheckAfterEdit || checking)
        {
            recheckAfterEdit = false;
            ScheduleLiveCheck();
            return;
        }
        recheckAfterEdit = false;
        await CheckDraft(includeGuide: continueGuide);
    }

    private async void LoadSample(object sender, RoutedEventArgs args) => await LoadPracticeDraft();

    private async Task<bool> LoadPracticeDraft()
    {
        if (!CanStartDraftCheck || !CanUseSample || !string.IsNullOrWhiteSpace(Sample.Text))
            return false;
        recheckAfterEdit = true;
        Sample.Text = PracticeDraft;
        Sample.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
        // The welcome page can load the draft before its editor raises TextChanged.
        await ObserveDraftChange();
        return true;
    }

    private async void CheckSample(object sender, RoutedEventArgs args) => await CheckDraft(includeGuide: true);

    private async Task CheckDraft(bool includeGuide)
    {
        if (!CanStartDraftCheck || string.IsNullOrWhiteSpace(Sample.Text))
            return;
        liveTimer?.Stop();
        checking = true;
        ResetSampleAnalysis(keepDecisions: true);
        DraftProgress.IsIndeterminate = ReviewMotionEnabled;
        DraftProgress.Visibility = DraftProgress.IsIndeterminate ? Visibility.Visible : Visibility.Collapsed;
        Result.Text = "Checking your draft…";
        var request = CaptureSample();
        var account = includeGuide ? writingSnapshot.Account : null;
        try
        {
            var analysis = await Task.Run(() => AnalyzeWithGuide(request, account));
            if (Current())
                ShowSampleAnalysis(analysis);
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException or InvalidOperationException or
            DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or NotSupportedException or
            System.Text.Json.JsonException or IOException or OperationCanceledException or HttpRequestException)
        {
            if (Current())
                Result.Text = "TypeOn couldn’t check this draft. Try again.";
        }
        finally
        {
            checking = false;
            DraftProgress.IsIndeterminate = false;
            DraftProgress.Visibility = Visibility.Collapsed;
            RefreshDraftControls();
        }

        bool Current() => !quitting && revision == request.Revision && CanCheck &&
            writingSnapshot.Version == request.PreferencesVersion && Sample.Text == request.Text;
    }

    private AnalysisRequest CaptureSample()
    {
        var settings = writingSnapshot;
        return new(CheckerClient.SupportedSchemaVersion, "typeon",
            (sharedDraft?.Info.Id ?? savedDraft?.Id)?.ToString("N") ?? "sample", revision, settings.Preferences.Locale,
            Sample.Text, settings.Version, settings.Preferences.Options, settings.Preferences.LanguageMode);
    }

    private void ShowSampleAnalysis(AnalysisResult analysis)
    {
        draftReview.Reconcile(analysis.Suggestions);
        sampleAnalysis = analysis;
        if (!analysis.Suggestions.Any(s => draftReview.Includes(s, sampleSuggestionFilter)))
            sampleSuggestionFilter = "all";
        UpdateSampleFilterChips();
        SuggestionFilters.Visibility = analysis.Suggestions.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshSampleSuggestions(analysis);
    }

    private void UpdateSampleSummary(AnalysisResult analysis)
    {
        UpdateReviewInsights(analysis);
        UpdateReviewShortcut();
        var lines = new List<string>
        {
            displayedSuggestions.Length switch { 0 when analysis.Suggestions.Length == 0 => "No suggestions found.",
                0 when draftReview.DismissalCount == analysis.Suggestions.Length => "All suggestions dismissed.",
                0 => "Nothing in this category. Choose All to see other suggestions.", 1 => "1 suggestion", var count => $"{count} suggestions" },
        };
        if (LanguageLabel(analysis.Language) is { } language)
            lines.Add(language);
        if (analysis.Guide is { } guide)
            lines.Add($"Style guide {guide.Organization}/{guide.Group} · version {guide.Version}");
        if (analysis.Guide?.BrandTone is { } brand)
            lines.Add($"Brand tone · {brand.Profile} · {brand.Describe()}");
        lines.AddRange((analysis.Tones ?? []).Select(tone => $"{tone.Label} tone · {tone.Explanation}"));
        if (analysis.Impact is { } note)
            lines.Add($"{note.Title} · {note.Explanation}");
        var summary = string.Join(Environment.NewLine, lines);
        if (Result.Text == summary)
            return;
        Result.Text = summary;
        if (AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            FrameworkElementAutomationPeer.CreatePeerForElement(Result)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private Suggestion[] VisibleSampleSuggestions(AnalysisResult analysis) => analysis.Suggestions
        .Where(item => draftReview.Includes(item, sampleSuggestionFilter)).ToArray();

    private void UpdateSampleDecorationOverlay(AnalysisResult? analysis)
    {
        SampleDecorationOverlay.Blocks.Clear();
        // In contrast themes Windows can override a transparent foreground.
        // Keep a single native text layer instead of drawing the draft twice.
        if (System.Windows.Forms.SystemInformation.HighContrast ||
            Sample.FocusState != FocusState.Unfocused || Sample.ActualHeight >= 519 || Sample.Text != observedDraft || analysis is null || revision != analysis.Revision ||
            analysis.Suggestions.Length == 0 || Sample.Text.Length > 1200 ||
            string.IsNullOrWhiteSpace(Sample.Text))
        {
            SampleDecorationOverlay.Visibility = Visibility.Collapsed;
            Sample.ClearValue(Control.ForegroundProperty);
            return;
        }

        var paragraph = new Paragraph { Margin = new Thickness(0) };
        string text = Sample.Text;
        int cursor = 0;
        var visible = displayedSuggestions;
        if (visible.Length == 0)
        {
            SampleDecorationOverlay.Visibility = Visibility.Collapsed;
            Sample.ClearValue(Control.ForegroundProperty);
            return;
        }
        foreach (var suggestion in visible.OrderBy(item => item.Start))
        {
            int length = suggestion.End - suggestion.Start;
            if (suggestion.Start < cursor || suggestion.Start < 0 || length <= 0 || suggestion.End > text.Length ||
                !text.AsSpan(suggestion.Start, length).SequenceEqual(suggestion.Original))
                continue;
            if (suggestion.Start > cursor)
                paragraph.Inlines.Add(new Run { Text = text[cursor..suggestion.Start] });
            var underline = new Underline();
            underline.Inlines.Add(new Run
            {
                Text = suggestion.Original,
                Foreground = new SolidColorBrush(SampleSuggestionColor(suggestion.Category)),
            });
            paragraph.Inlines.Add(underline);
            cursor = suggestion.End;
        }
        if (cursor < text.Length)
            paragraph.Inlines.Add(new Run { Text = text[cursor..] });
        SampleDecorationOverlay.Blocks.Add(paragraph);
        Sample.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
        SampleDecorationOverlay.Visibility = Visibility.Visible;
    }

    private Windows.UI.Color SampleSuggestionColor(string category)
    {
        bool dark = DarkAppearance;
        var palette = InlineCardPalette.For(dark);
        if (System.Windows.Forms.SystemInformation.HighContrast)
            return InlineCardPalette.ToXamlColor(palette.Ink);
        return category switch
        {
            "spelling" => dark ? Windows.UI.Color.FromArgb(255, 255, 163, 176) : Windows.UI.Color.FromArgb(255, 182, 54, 70),
            "punctuation" => dark ? Windows.UI.Color.FromArgb(255, 213, 183, 255) : Windows.UI.Color.FromArgb(255, 115, 75, 184),
            _ => InlineCardPalette.ToXamlColor(palette.Suggestion),
        };
    }

    private void RefreshSampleSuggestions(AnalysisResult analysis, Suggestion? restored = null)
    {
        var visible = displayedSuggestions = VisibleSampleSuggestions(analysis);
        UpdateSampleSummary(analysis);
        UpdateSampleDecorationOverlay(analysis);
        int prior = Math.Max(0, restored is null ? SampleSuggestionPicker.SelectedIndex : Array.IndexOf(visible, restored));
        rebuildingPicker = true;
        SampleSuggestionPicker.ItemsSource = visible.Select((item, index) => $"{index + 1} · {Category(item)}").ToArray();
        SuggestionNavigation.Visibility = visible.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        SampleSuggestionPicker.SelectedIndex = Math.Min(prior, visible.Length - 1);
        rebuildingPicker = false;
        AcceptAllSampleSuggestions.Content = $"Accept all shown ({visible.Length})";
        AcceptAllSampleSuggestions.IsEnabled = CanEditDraft;
        AcceptAllSampleSuggestions.Visibility = visible.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (visible.Length == 0)
        {
            currentDraftAction = null;
            SampleSuggestions.Children.Clear();
            SampleSuggestions.Visibility = Visibility.Collapsed;
        }
        else
        {
            DisplaySampleSuggestion();
        }
    }

    private void FilterSampleSuggestions(object sender, RoutedEventArgs args)
    {
        if (sender is not ToggleButton { Tag: { } tag })
            return;
        sampleSuggestionFilter = tag.ToString()?.ToLowerInvariant() ?? "all";
        UpdateSampleFilterChips();
        if (sampleAnalysis is { } analysis)
            RefreshSampleSuggestions(analysis);
    }

    private void UpdateSampleFilterChips()
    {
        var colors = InlineCardPalette.For(DarkAppearance);
        bool contrast = System.Windows.Forms.SystemInformation.HighContrast;
        foreach (var (button, filter) in new[]
        {
            (FilterAllSuggestions, "all"), (FilterSpellingSuggestions, "spelling"),
            (FilterGrammarSuggestions, "grammar"), (FilterStyleSuggestions, "style"), (FilterPunctuationSuggestions, "punctuation"),
        })
        {
            bool selected = sampleSuggestionFilter == filter;
            button.IsChecked = selected;
            button.Background = new SolidColorBrush(InlineCardPalette.ToXamlColor(selected ? colors.Selected : colors.Surface));
            button.Foreground = new SolidColorBrush(InlineCardPalette.ToXamlColor(
                selected ? contrast ? colors.OnAccent : colors.Suggestion : colors.Ink));
            button.BorderBrush = new SolidColorBrush(InlineCardPalette.ToXamlColor(colors.Border));
            button.BorderThickness = new Thickness(1);
            button.CornerRadius = new CornerRadius(12);
            button.Padding = new Thickness(9, 4, 9, 4);
        }
    }

    private static string Category(Suggestion suggestion) => suggestion.Source == "organization" ? "Organization style" :
        suggestion.Category.Length == 0 ? "Writing" : char.ToUpperInvariant(suggestion.Category[0]) + suggestion.Category[1..];

    private bool rebuildingPicker;

    private void SelectSampleSuggestion(object sender, SelectionChangedEventArgs args)
    {
        if (!rebuildingPicker)
            DisplaySampleSuggestion(announce: true);
    }

    private Button? currentDraftAction;

    private void FocusReviewAction()
    {
        if (currentDraftAction is { IsEnabled: true } button && SampleSuggestions.Visibility == Visibility.Visible)
            button.Focus(FocusState.Keyboard);
        else if (DismissalActions.Visibility == Visibility.Visible)
            UndoDismissed.Focus(FocusState.Keyboard);
    }

    private void DisplaySampleSuggestion(bool announce = false)
    {
        currentDraftAction = null;
        if (SampleSuggestions is null)
            return;
        SampleSuggestions.Children.Clear();
        SampleSuggestions.Visibility = Visibility.Collapsed;
        if (sampleAnalysis is not { } analysis || SampleSuggestionPicker.SelectedIndex is not (>= 0 and var index))
            return;

        var visible = displayedSuggestions;
        if (index >= visible.Length || revision != analysis.Revision || Sample.Text != observedDraft ||
            writingSnapshot.Version != analysis.PreferencesVersion)
            return;
        var suggestion = visible[index];
        SuggestionPosition.Text = $"{index + 1} of {visible.Length}";
        var content = new StackPanel { Spacing = 10 };
        content.Children.Add(new TextBlock { Text = Category(suggestion).ToUpperInvariant(), Style = WorkspaceLayout.Style("EyebrowStyle") });
        var context = new TextBlock { TextWrapping = TextWrapping.Wrap, Style = WorkspaceLayout.Style("SupportingTextStyle") };
        string text = Sample.Text;
        if (suggestion.Start >= 0 && suggestion.End <= text.Length && suggestion.Original.Length < 60)
        {
            int start = Math.Max(0, suggestion.Start - 34);
            int end = Math.Min(text.Length, suggestion.End + 34);
            if (start > 0 && char.IsLowSurrogate(text[start])) start--;
            if (end < text.Length && char.IsLowSurrogate(text[end])) end++;
            context.Inlines.Add(new Run { Text = (start > 0 ? "…" : "") + text[start..suggestion.Start] });
            context.Inlines.Add(new Bold { Inlines = { new Run { Text = suggestion.Original } } });
            context.Inlines.Add(new Run { Text = text[suggestion.End..end] + (end < text.Length ? "…" : "") });
            content.Children.Add(context);
        }
        var change = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 18 };
        AutomationProperties.SetAutomationId(change, "DraftSuggestionPreview");
        AutomationProperties.SetLiveSetting(change, AutomationLiveSetting.Polite);
        content.Children.Add(change);
        var explanation = WorkspaceLayout.Note(suggestion.Explanation);
        content.Children.Add(explanation);

        var alternatives = new ComboBox
        {
            Header = "Replacement",
            ItemsSource = suggestion.Replacements.Select(r => r.Length == 0 ? "Remove the highlighted text" : r).ToArray(),
            SelectedIndex = draftReview.SelectedIndex(suggestion),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(alternatives, "DraftReplacement");
        AutomationProperties.SetName(alternatives, $"Replacement for {suggestion.Original}");
        if (suggestion.Replacements.Length > 1)
            content.Children.Add(alternatives);
        var apply = new Button { Content = "Accept", Style = WorkspaceLayout.Style("PagePrimaryButtonStyle") };
        var dismiss = new Button { Content = "Dismiss" };
        var locate = new Button { Content = "Show in draft" };
        AutomationProperties.SetAutomationId(apply, "AcceptDraftSuggestion");
        AutomationProperties.SetAutomationId(dismiss, "DismissDraftSuggestion");
        AutomationProperties.SetAutomationId(locate, "LocateDraftSuggestion");
        AutomationProperties.SetName(dismiss, $"Dismiss suggestion for {suggestion.Original}");
        AutomationProperties.SetName(locate, $"Show {suggestion.Original} in draft");
        currentDraftAction = CanEditDraft ? apply : dismiss;
        // Navigating cards or filters can replace these controls within the same revision.
        bool CurrentCard() => CurrentDraftReview(analysis) &&
            (currentDraftAction == apply || currentDraftAction == dismiss) &&
            draftReview.Includes(suggestion, sampleSuggestionFilter);
        apply.IsEnabled = CanEditDraft;
        content.Children.Add(WorkspaceLayout.Actions(apply, dismiss, locate));
        if (suggestion.Category == "spelling" && TypeOn.Preferences.PreferenceState.DictionaryKey(suggestion.Original) != null)
        {
            var add = new HyperlinkButton { Content = "Add to dictionary" };
            AutomationProperties.SetName(add, $"Add {suggestion.Original} to personal dictionary");
            add.Click += (_, _) =>
            {
                if (!CurrentCard())
                    return;
                if (!AddReviewWord(suggestion.Original))
                {
                    Result.Text = "Couldn’t save the word. Check your personal dictionary in Preferences.";
                    return;
                }
                DocumentStatus.Text = $"Added “{suggestion.Original}” to your dictionary.";
            };
            content.Children.Add(add);
        }
        dismiss.Click += (_, _) =>
        {
            if (!CurrentCard())
                return;
            draftReview.Dismiss(suggestion);
            RefreshSampleSuggestions(analysis);
            FocusReviewAction();
        };
        locate.Click += (_, _) =>
        {
            if (!CurrentCard())
                return;
            FocusDraftEditor();
            Sample.Select(suggestion.Start, suggestion.End - suggestion.Start);
        };
        void ShowChange(string replacement)
        {
            change.Inlines.Clear();
            change.Inlines.Add(new Run { Text = suggestion.Original, TextDecorations = TextDecorations.Strikethrough });
            change.Inlines.Add(new Run { Text = "  →  " });
            change.Inlines.Add(new Bold { Inlines = { new Run { Text = replacement.Length == 0 ? "Remove" : replacement } } });
            string wording = replacement.Length == 0 ? $"remove {suggestion.Original}" :
                $"replace {suggestion.Original} with {replacement}";
            AutomationProperties.SetName(apply, $"Accept suggestion to {wording}");
            AutomationProperties.SetName(change, $"Suggestion {index + 1} of {visible.Length}. {Category(suggestion)}. {wording}.");
        }
        void AnnounceChange()
        {
            if (AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
                FrameworkElementAutomationPeer.CreatePeerForElement(change)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
        ShowChange(draftReview.SelectedWording(suggestion));
        alternatives.SelectionChanged += (_, _) =>
        {
            int selected = alternatives.SelectedIndex;
            if (selected < 0 || selected >= suggestion.Replacements.Length || !CurrentCard())
                return;
            string replacement = suggestion.Replacements[selected];
            draftReview.Choose(suggestion, replacement);
            ShowChange(replacement);
            AnnounceChange();
        };
        apply.Click += async (_, _) =>
        {
            if (!CurrentCard() || currentDraftAction != apply || !apply.IsEnabled)
                return;
            apply.IsEnabled = false;
            try
            {
                await ApplySampleSuggestion(analysis, suggestion, draftReview.SelectedWording(suggestion), apply);
            }
            finally { apply.IsEnabled = sampleAnalysis == analysis && CanEditDraft; }
        };
        SampleSuggestions.Children.Add(new Border { Style = WorkspaceLayout.Style("SuggestionCardStyle"), Child = content });
        SampleSuggestions.Visibility = Visibility.Visible;
        // Repeated keyboard navigation should not dim the action buttons.
        if (!announce)
            WorkspaceLayout.Reveal(SampleSuggestions);
        if (announce)
            DispatcherQueue.TryEnqueue(() =>
            {
                if (change.IsLoaded && CurrentCard())
                    AnnounceChange();
            });
    }

    private async void AcceptAllSampleSuggestionsClick(object sender, RoutedEventArgs args)
    {
        if (sampleAnalysis is not { } analysis || !CanEditDraft || !CurrentDraftReview(analysis))
            return;
        var visible = displayedSuggestions;
        if (visible.Length < 2)
            return;
        var choices = visible.Select(draftReview.SelectedWording).ToArray();
        if (analysis.Guide is { } guide && (writingSnapshot.Account is not { } account || !await IsGuideCurrent(account, guide)))
        {
            if (CurrentDraftReview(analysis) && visible == displayedSuggestions)
            {
                ResetSampleAnalysis();
                Result.Text = "Check the draft again to use the current style guide.";
            }
            return;
        }
        if (!CurrentDraftReview(analysis) || !CanEditDraft || visible != displayedSuggestions ||
            !visible.SequenceEqual(VisibleSampleSuggestions(analysis)))
            return;
        // Guide validation can yield while the user changes a replacement.
        if (!visible.Select(draftReview.SelectedWording).SequenceEqual(choices))
        {
            Result.Text = "A replacement changed. Review the choices and accept again.";
            return;
        }
        string? corrected = draftReview.Apply(Sample.Text, visible);
        if (corrected is null)
        {
            Result.Text = "The draft changed. Check again before accepting these suggestions.";
            return;
        }
        preserveReview = true;
        Sample.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
        Sample.Select(0, Sample.Text.Length);
        recheckAfterEdit = true;
        Sample.SelectedText = corrected;
        await ObserveDraftChange();
    }

    private async Task ApplySampleSuggestion(AnalysisResult analysis, Suggestion suggestion, string replacement, Button source)
    {
        if (!Current())
            return;
        if (analysis.Guide is { } guide && (writingSnapshot.Account is not { } account || !await IsGuideCurrent(account, guide)))
        {
            if (Current())
            {
                ResetSampleAnalysis();
                Result.Text = "Check the draft again to use the current style guide.";
            }
            return;
        }
        if (!Current())
            return;

        Sample.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
        int length = suggestion.End - suggestion.Start;
        if (draftReview.Apply(Sample.Text, [suggestion]) is null)
            return;
        preserveReview = true;
        Sample.Select(suggestion.Start, length);
        recheckAfterEdit = true;
        Sample.SelectedText = replacement;
        await ObserveDraftChange();

        bool Current() => CurrentDraftReview(analysis) && CanEditDraft &&
            suggestion.Start >= 0 && suggestion.End <= Sample.Text.Length && suggestion.End > suggestion.Start &&
            Sample.Text.AsSpan(suggestion.Start, suggestion.End - suggestion.Start).SequenceEqual(suggestion.Original) &&
            currentDraftAction == source && draftReview.SelectedWording(suggestion) == replacement &&
            draftReview.Includes(suggestion, sampleSuggestionFilter) && replacement != suggestion.Original;
    }
}
