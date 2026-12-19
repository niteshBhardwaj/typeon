using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using WritingAssistant.Engine;
using static WritingAssistant.FloatingSurface;

namespace WritingAssistant;

public sealed class ReviewRow : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    private string category = "";
    private string wording = "";
    public string Category { get => category; internal set => SetProperty(ref category, value); }
    public string Wording { get => wording; internal set => SetProperty(ref wording, value); }
    public override string ToString() => $"{Category} · {Wording}";
}

internal sealed partial class ReviewWindow
{
    private ReviewRow[] reviewRows = [];

    private void UpdateReviewRows(Suggestion[] items)
    {
        // Keep realized containers for repeated reviews of short paragraphs.
        // Replacing ItemsSource on every open forces a full measure and rebind.
        bool resize = reviewRows.Length != items.Length;
        if (resize) reviewRows = new ReviewRow[items.Length];
        for (int i = 0; i < items.Length; i++)
        {
            var item = items[i];
            var row = reviewRows[i] ??= new ReviewRow();
            string location = SuggestionLocation(item, showLine: false);
            string category = SuggestionCategoryLabel(SuggestionCategory(item));
            row.Category = location.Length == 0 ? category : $"{location} · {category}";
            row.Wording = $"{item.Original} → {item.Replacements[0]}";
        }
        if (resize) DocumentOccurrences.ItemsSource = reviewRows;
    }

    private void ClearReviewRows()
    {
        if (reviewRows.Length > 8)
        {
            DocumentOccurrences.ItemsSource = null;
            reviewRows = [];
            return;
        }
        // Retain only the layout. Never keep a previous editor's text in a hidden row.
        foreach (var row in reviewRows)
            row.Category = row.Wording = "";
    }

    private readonly Dictionary<string, Button> categoryChips = new(StringComparer.Ordinal);
    private string launcherCategory = "";
    private string? launcherContextSource;

    private static string SuggestionCategory(Suggestion suggestion) =>
        suggestion.Source == "organization" ? "organization" : suggestion.Category;

    private static string SuggestionCategoryLabel(string category) => category switch
    {
        "" => "All",
        "clarity" => "Conciseness",
        "organization" => "Organization style",
        _ => char.ToUpperInvariant(category[0]) + category[1..],
    };

    private Suggestion[] FilterLauncherSuggestions()
    {
        UpdateLauncherFilters();
        return launcherCategory.Length == 0 ? suggestions :
            suggestions.Where(item => SuggestionCategory(item) == launcherCategory).ToArray();
    }

    private void UpdateLauncherFilters()
    {
        var counts = suggestions.GroupBy(SuggestionCategory).ToDictionary(group => group.Key, group => group.Count());
        if (!counts.ContainsKey(launcherCategory)) launcherCategory = "";
        counts[""] = suggestions.Length;
        string[] keys = counts.Keys.OrderBy(key => key switch
        {
            "" => 0, "grammar" => 1, "spelling" => 2, "punctuation" => 3, "clarity" => 4, _ => 5,
        }).ThenBy(SuggestionCategoryLabel, StringComparer.OrdinalIgnoreCase).ToArray();
        if (!keys.SequenceEqual(categoryChips.Keys))
        {
            categoryChips.Clear();
            suggestionChips.Children.Clear();
            foreach (string key in keys)
            {
                var chip = ActionButton("SuggestionCategory" + SuggestionCategoryLabel(key).Replace(" ", ""), "");
                chip.CornerRadius = new CornerRadius(18);
                chip.Click += (_, _) => SelectLauncherCategory(key);
                categoryChips.Add(key, chip);
                suggestionChips.Children.Add(chip);
            }
        }
        foreach (string key in keys)
        {
            var chip = categoryChips[key];
            string label = $"{SuggestionCategoryLabel(key)} ({counts[key]})";
            if (chip.Content as string != label)
                chip.Content = label;
            bool active = key == launcherCategory;
            string status = active ? "Selected category" : "";
            if (AutomationProperties.GetItemStatus(chip) == status) continue;
            chip.Style = active ? WorkspaceLayout.Style("PagePrimaryButtonStyle") : null;
            AutomationProperties.SetItemStatus(chip, status);
        }
        suggestionChips.Visibility = Display(suggestions.Length > 0);
    }

    private void SelectLauncherCategory(string key)
    {
        if (!open || accepting || targetChanged || !currentRequest() || key == launcherCategory)
            return;
        launcherCategory = key;
        RefreshDocumentSuggestions(selected?.OccurrenceId, 0);
        trace?.Invoke($"ReviewDocumentFilter{SuggestionCategoryLabel(key)}");
    }

    private void SetReviewFiltersEnabled(bool enabled)
    {
        DocumentFilter.IsEnabled = enabled;
        foreach (var chip in categoryChips.Values) chip.IsEnabled = enabled;
    }

    private string SuggestionLocation(Suggestion suggestion, bool showLine)
    {
        if (document?.Paragraphs.TryGetValue(suggestion.OccurrenceId, out int paragraph) != true)
            return "";
        if (!showLine || launcherContextSource is not { } text || (uint)suggestion.Start > text.Length)
            return $"Paragraph {paragraph}";
        int line = 1;
        for (int index = 0; index < suggestion.Start; index++)
            if (IsSuggestionLineBreak(text[index]) && (text[index] != '\n' || index == 0 || text[index - 1] != '\r'))
                line++;
        return $"Paragraph {paragraph} · Line {line}";
    }

    private static bool IsSuggestionLineBreak(char value) => value is '\r' or '\n' or '\u2028' or '\u2029';

    private void ClearSuggestionContext()
    {
        compactContext = null;
        contextIssue = null;
        contextReplacement = suggestionContext.Text = "";
        expandContext.Visibility = Visibility.Collapsed;
        expandContext.Content = "Show full context";
    }

    private void ToggleSuggestionContext()
    {
        if (compactContext is not null)
        {
            suggestionContext.Text = compactContext;
            compactContext = null;
            expandContext.Content = "Show full context";
            return;
        }
        if (contextIssue is not { } issue || launcherContextSource is not { } text ||
            issue.End > text.Length || !text.AsSpan(issue.Start, issue.End - issue.Start).SequenceEqual(issue.Original)) return;
        compactContext = suggestionContext.Text;
        suggestionContext.Text = $"Before\n{text}\n\nAfter\n{text[..issue.Start]}{contextReplacement}{text[issue.End..]}";
        expandContext.Content = "Show less";
    }

    private void SetSuggestionContext(Suggestion suggestion, string replacement)
    {
        suggestionPosition.Text = SuggestionLocation(suggestion, showLine: true);
        ClearSuggestionContext();
        if (launcherContextSource is not { } text || suggestion.Start < 0 || suggestion.End <= suggestion.Start ||
            suggestion.End > text.Length || !text.AsSpan(suggestion.Start, suggestion.End - suggestion.Start).SequenceEqual(suggestion.Original))
            return;

        int start = suggestion.Start;
        int end = suggestion.End;
        while (start > 0 && suggestion.Start - start < 20 && !IsSuggestionLineBreak(text[start - 1]))
            start--;
        while (end < text.Length && end - suggestion.End < 20 && !IsSuggestionLineBreak(text[end]))
            end++;
        if (start < text.Length && char.IsLowSurrogate(text[start]))
            start++;
        if (end > 0 && char.IsHighSurrogate(text[end - 1]))
            end--;
        if (start == suggestion.Start && end == suggestion.End)
            return;
        if (start > 0 || end < text.Length)
        {
            contextIssue = suggestion;
            contextReplacement = replacement;
            expandContext.Visibility = Visibility.Visible;
        }
        string before = text[start..suggestion.Start];
        string after = text[suggestion.End..end];
        if (start > 0 && !IsSuggestionLineBreak(text[start - 1]))
            before = "…" + before;
        if (end < text.Length && !IsSuggestionLineBreak(text[end]))
            after += "…";
        suggestionContext.Text = $"{before}{suggestion.Original}{after}  →  {before}{replacement}{after}";
    }

    private void RemoveLauncherSuggestion(Suggestion suggestion)
    {
        int index = DocumentOccurrences.SelectedIndex;
        suggestions = suggestions.Where(item => item.OccurrenceId != suggestion.OccurrenceId).ToArray();
        RefreshDocumentSuggestions(null, Math.Max(0, index));
        if (visibleDocumentSuggestions.Length == 0)
            FloatingSurface.Focus(MoreActions);
        else
            FloatingSurface.Focus(DocumentOccurrences);
        ReviewStatus.Text = "Suggestion dismissed.";
    }
}

