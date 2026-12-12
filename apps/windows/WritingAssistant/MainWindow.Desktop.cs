using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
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
    private string sampleSuggestionFilter = "all";
    private readonly HashSet<(int Start, int End, string Original, string Category)> dismissedSampleSuggestions = [];
    private void InitializeDesktop(bool showFirstUse)
    {
        foreach (var status in new[] { GuidedWritingStatus, WorkspaceStatus, ManagedStatus, KnowledgeStatus, ProgressStatus,
            ProgressSummary, ExclusionsStatus, SyncStatus, ShortcutStatus, WritingStatus })
            WorkspaceLayout.CollapseWhenEmpty(status);
        Sample.GotFocus += (_, _) =>
        {
            Sample.ClearValue(Control.ForegroundProperty);
            SampleDecorationOverlay.Visibility = Visibility.Collapsed;
        };
        Sample.LostFocus += (_, _) => UpdateSampleDecorationOverlay(sampleAnalysis);
        DesktopNav.SelectedItem = showFirstUse ? FirstUseDestination : ProofreadDestination;
    }

    private void NavigateDesktop(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is not NavigationViewItem item || ConnectionsPage is null)
            return;
        ShowDesktopPage(item);
        SyncLauncherPage(item);
    }

    private void ShowDesktopPage(NavigationViewItem item)
    {
        bool openingPreferences = item == PreferencesDestination && PreferencesPage.Visibility != Visibility.Visible;
        if (!ReferenceEquals(DesktopNav.SelectedItem, item))
            DesktopNav.SelectedItem = item;
        FirstUsePage.Visibility = item == FirstUseDestination ? Visibility.Visible : Visibility.Collapsed;
        ProofreadPage.Visibility = item == ProofreadDestination ? Visibility.Visible : Visibility.Collapsed;
        ToolsPage.Visibility = item == ToolsDestination ? Visibility.Visible : Visibility.Collapsed;
        PreferencesPage.Visibility = item == PreferencesDestination ? Visibility.Visible : Visibility.Collapsed;
        PrivacyPage.Visibility = item == PrivacyDestination ? Visibility.Visible : Visibility.Collapsed;
        ConnectionsPage.Visibility = item == ConnectionsDestination ? Visibility.Visible : Visibility.Collapsed;
        ChatPageHost.Visibility = Visibility.Collapsed;
        if (openingPreferences)
            _ = RefreshWritingModels();
    }

    private void ShowChatPage()
    {
        FirstUsePage.Visibility = ProofreadPage.Visibility = ToolsPage.Visibility = PreferencesPage.Visibility =
            PrivacyPage.Visibility = ConnectionsPage.Visibility = Visibility.Collapsed;
        ChatPageHost.Visibility = Visibility.Visible;
    }

    private void ReturnToWritingTools()
    {
        ShowDesktopPage(ToolsDestination);
        SyncLauncherPage(ToolsDestination);
    }

    private void OpenConnections(object sender, RoutedEventArgs args)
    {
        ShowDesktopPage(ConnectionsDestination);
        SyncLauncherPage(ConnectionsDestination);
    }

    private void LayoutProofreading(object sender, SizeChangedEventArgs args)
    {
        bool sideBySide = args.NewSize.Width >= 770;
        SuggestionsColumn.Width = new GridLength(sideBySide ? 336 : 0);
        ProofreadLayout.ColumnSpacing = sideBySide ? 18 : 0;
        Grid.SetColumn(SuggestionsPane, sideBySide ? 1 : 0);
        Grid.SetRow(SuggestionsPane, sideBySide ? 0 : 1);
        Sample.MinHeight = sideBySide ? 306 : 190;
    }

    private bool DraftReady => CanCheck && !checking && !draftCommandRunning && !string.IsNullOrWhiteSpace(Sample.Text);
    private bool CanLoadPracticeDraft => savedDraft is null && sharedDraft is null && importedDraftName is null &&
        string.IsNullOrWhiteSpace(Sample.Text);

    private void RefreshDraftControls()
    {
        bool empty = string.IsNullOrWhiteSpace(Sample.Text);
        CheckButton.IsEnabled = DraftReady;
        CheckButton.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        LoadSampleButton.Visibility = CanLoadPracticeDraft ? Visibility.Visible : Visibility.Collapsed;
        LoadSampleButton.IsEnabled = !checking && !draftCommandRunning && CanCheck;
        FirstUseSampleButton.Content = CanLoadPracticeDraft ? "Try a sample" : "Open your draft";
        FirstUseSampleButton.IsEnabled = !CanLoadPracticeDraft || LoadSampleButton.IsEnabled;
        RefreshDraftLibraryControls();
    }

    private void ResetSampleAnalysis()
    {
        sampleAnalysis = null;
        dismissedSampleSuggestions.Clear();
        SampleSuggestionPicker.ItemsSource = null;
        SampleSuggestionPicker.Visibility = Visibility.Collapsed;
        SampleSuggestions.Children.Clear();
        SampleSuggestions.Visibility = Visibility.Collapsed;
        SuggestionFilters.Visibility = Visibility.Collapsed;
        AcceptAllSampleSuggestions.Visibility = Visibility.Collapsed;
        SampleDecorationOverlay.Blocks.Clear();
        SampleDecorationOverlay.Visibility = Visibility.Collapsed;
        Sample.ClearValue(Control.ForegroundProperty);
        sampleSuggestionFilter = "all";
        UpdateSampleFilterChips();
        Result.Text = string.IsNullOrWhiteSpace(Sample.Text)
            ? "Write a draft or try the sample to see suggestions here."
            : "Check locally for spelling, grammar, and writing suggestions.";
        RefreshDraftControls();
    }

    private async void OnDraftChanged(object sender, TextChangedEventArgs args) => await ObserveDraftChange();

    private async Task ObserveDraftChange()
    {
        if (observedDraft == Sample.Text)
            return;
        observedDraft = Sample.Text;
        revision++;
        ResetSampleAnalysis();
        InvalidateInference();
        if (!recheckAfterEdit)
            return;
        recheckAfterEdit = false;
        await CheckDraft();
    }

    private async void LoadSample(object sender, RoutedEventArgs args) => await LoadPracticeDraft();

    private async Task<bool> LoadPracticeDraft()
    {
        if (checking || draftCommandRunning || !CanCheck || !CanLoadPracticeDraft)
            return false;
        recheckAfterEdit = true;
        Sample.Text = PracticeDraft;
        Sample.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
        // The welcome page can load the draft before its editor raises TextChanged.
        await ObserveDraftChange();
        return true;
    }

    private async void CheckSample(object sender, RoutedEventArgs args) => await CheckDraft();

    private async Task CheckDraft()
    {
        if (!DraftReady)
            return;
        checking = true;
        ResetSampleAnalysis();
        Result.Text = "Checking your draft…";
        var request = CaptureSample();
        var account = writingSnapshot.Account;
        try
        {
            var analysis = await Task.Run(() => AnalyzeWithGuide(request, account));
            if (revision == analysis.Revision && CanCheck)
                ShowSampleAnalysis(analysis);
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException or InvalidOperationException or
            DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            if (revision == request.Revision)
                Result.Text = "TypeOn couldn’t check this draft. Try again.";
        }
        finally
        {
            checking = false;
            RefreshDraftControls();
        }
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
        sampleAnalysis = analysis;
        UpdateSampleDecorationOverlay(analysis);
        sampleSuggestionFilter = "all";
        UpdateSampleFilterChips();
        SuggestionFilters.Visibility = analysis.Suggestions.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateSampleSummary(analysis);
        RefreshSampleSuggestions(analysis);
    }

    private void UpdateSampleSummary(AnalysisResult analysis)
    {
        var lines = new List<string>
        {
            VisibleSampleSuggestions(analysis).Length switch { 0 => "No suggestions in this filter", 1 => "1 suggestion", var count => $"{count} suggestions" },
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
        Result.Text = string.Join(Environment.NewLine, lines);
    }

    private Suggestion[] VisibleSampleSuggestions(AnalysisResult analysis) => analysis.Suggestions
        .Where(item => (sampleSuggestionFilter == "all" || item.Category.Equals(sampleSuggestionFilter, StringComparison.OrdinalIgnoreCase)) &&
            !dismissedSampleSuggestions.Contains((item.Start, item.End, item.Original, item.Category)))
        .ToArray();

    private void UpdateSampleDecorationOverlay(AnalysisResult? analysis)
    {
        SampleDecorationOverlay.Blocks.Clear();
        if (Sample.FocusState != FocusState.Unfocused || analysis is null || revision != analysis.Revision ||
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
        foreach (var suggestion in analysis.Suggestions.OrderBy(item => item.Start))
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

    private void RefreshSampleSuggestions(AnalysisResult analysis)
    {
        var visible = VisibleSampleSuggestions(analysis);
        SampleSuggestionPicker.ItemsSource = visible.Select((item, index) => $"{index + 1} · {Category(item)}").ToArray();
        SampleSuggestionPicker.Visibility = visible.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        SampleSuggestionPicker.SelectedIndex = visible.Length == 0 ? -1 : 0;
        AcceptAllSampleSuggestions.Visibility = visible.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (visible.Length == 0)
        {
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
        {
            UpdateSampleSummary(analysis);
            RefreshSampleSuggestions(analysis);
        }
    }

    private void UpdateSampleFilterChips()
    {
        var colors = InlineCardPalette.For(DarkAppearance);
        bool contrast = System.Windows.Forms.SystemInformation.HighContrast;
        foreach (var (button, filter) in new[]
        {
            (FilterAllSuggestions, "all"), (FilterSpellingSuggestions, "spelling"),
            (FilterGrammarSuggestions, "grammar"), (FilterPunctuationSuggestions, "punctuation"),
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

    private void SelectSampleSuggestion(object sender, SelectionChangedEventArgs args) => DisplaySampleSuggestion();

    private void DisplaySampleSuggestion()
    {
        if (SampleSuggestions is null)
            return;
        SampleSuggestions.Children.Clear();
        SampleSuggestions.Visibility = Visibility.Collapsed;
        if (sampleAnalysis is not { } analysis || SampleSuggestionPicker.SelectedIndex is not (>= 0 and var index))
            return;

        var visible = VisibleSampleSuggestions(analysis);
        if (index >= visible.Length)
            return;
        var suggestion = visible[index];
        var content = new StackPanel { Spacing = 10 };
        content.Children.Add(new TextBlock { Text = Category(suggestion), FontSize = 13 });
        var change = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 18 };
        content.Children.Add(change);
        var explanation = new TextBlock { Text = suggestion.Explanation, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        content.Children.Add(explanation);

        var alternatives = new ComboBox { Header = "Replacement", ItemsSource = suggestion.Replacements, SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch };
        if (suggestion.Replacements.Length > 1)
            content.Children.Add(alternatives);
        var apply = new Button { Content = "Accept", Style = WorkspaceLayout.Style("PagePrimaryButtonStyle") };
        var dismiss = new Button { Content = "Dismiss" };
        var explain = new Button { Content = "Explain this fix" };
        apply.IsEnabled = CanEditDraft;
        content.Children.Add(WorkspaceLayout.Actions(apply, dismiss, explain));
        dismiss.Click += (_, _) => DismissSampleSuggestion(analysis, suggestion);
        explain.Click += (_, _) =>
        {
            explanation.Visibility = explanation.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            explain.Content = explanation.Visibility == Visibility.Visible ? "Hide explanation" : "Explain this fix";
        };
        void ShowChange()
        {
            string replacement = (string)alternatives.SelectedItem;
            change.Text = $"{suggestion.Original} → {replacement}";
            AutomationProperties.SetName(apply, $"Accept suggestion: replace {suggestion.Original} with {replacement}");
        }
        ShowChange();
        alternatives.SelectionChanged += (_, _) => ShowChange();
        apply.Click += async (_, _) =>
        {
            apply.IsEnabled = false;
            await ApplySampleSuggestion(analysis, suggestion, (string)alternatives.SelectedItem);
            apply.IsEnabled = sampleAnalysis == analysis && CanEditDraft;
        };
        SampleSuggestions.Children.Add(new Border { Style = WorkspaceLayout.Style("SuggestionCardStyle"), Child = content });
        SampleSuggestions.Visibility = Visibility.Visible;
    }

    private void DismissSampleSuggestion(AnalysisResult analysis, Suggestion suggestion)
    {
        if (sampleAnalysis != analysis || revision != analysis.Revision || !CanEditDraft)
            return;
        dismissedSampleSuggestions.Add((suggestion.Start, suggestion.End, suggestion.Original, suggestion.Category));
        UpdateSampleSummary(analysis);
        RefreshSampleSuggestions(analysis);
    }

    private async void AcceptAllSampleSuggestionsClick(object sender, RoutedEventArgs args)
    {
        if (sampleAnalysis is not { } analysis || !CanEditDraft || CanCheck == false || checking || draftCommandRunning ||
            revision != analysis.Revision)
            return;
        var visible = VisibleSampleSuggestions(analysis).OrderByDescending(item => item.Start).ToArray();
        if (visible.Length < 2)
            return;
        if (analysis.Guide is { } guide && (writingSnapshot.Account is not { } account || !await IsGuideCurrent(account, guide)))
        {
            if (sampleAnalysis == analysis && revision == analysis.Revision)
            {
                ResetSampleAnalysis();
                Result.Text = "Check the draft again to use the current style guide.";
            }
            return;
        }
        if (sampleAnalysis != analysis || revision != analysis.Revision || !CanEditDraft || !CanCheck)
            return;

        string corrected = Sample.Text;
        int previousStart = int.MaxValue;
        foreach (var suggestion in visible)
        {
            int length = suggestion.End - suggestion.Start;
            if (suggestion.Start < 0 || suggestion.End > corrected.Length || suggestion.End > previousStart || length <= 0 ||
                !corrected.AsSpan(suggestion.Start, length).SequenceEqual(suggestion.Original))
                continue;
            corrected = string.Concat(corrected.AsSpan(0, suggestion.Start), suggestion.Replacements[0], corrected.AsSpan(suggestion.End));
            previousStart = suggestion.Start;
        }
        if (corrected == Sample.Text)
            return;
        Sample.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
        Sample.Select(0, Sample.Text.Length);
        recheckAfterEdit = true;
        Sample.SelectedText = corrected;
        await ObserveDraftChange();
    }

    private async Task ApplySampleSuggestion(AnalysisResult analysis, Suggestion suggestion, string replacement)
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
        Sample.Select(suggestion.Start, length);
        recheckAfterEdit = true;
        Sample.SelectedText = replacement;
        await ObserveDraftChange();

        bool Current() => CanCheck && CanEditDraft && !draftCommandRunning && !checking && sampleAnalysis == analysis && revision == analysis.Revision &&
            suggestion.Start >= 0 && suggestion.End <= Sample.Text.Length && suggestion.End > suggestion.Start &&
            Sample.Text.AsSpan(suggestion.Start, suggestion.End - suggestion.Start).SequenceEqual(suggestion.Original) &&
            replacement != suggestion.Original;
    }
}
