using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using TypeOn.Preferences;
using WritingAssistant.Engine;

namespace WritingAssistant;

internal sealed partial class ReviewWindow
{
    private readonly FlowLayoutPanel suggestionHeading = ButtonRow();
    private readonly Label suggestionTitle = CreateLabel("SuggestionsTitle", "Suggestions");
    private readonly Label suggestionCount = CreateLabel("SuggestionsCount");
    private readonly FlowLayoutPanel suggestionChips = ButtonRow();
    private readonly Panel suggestionList = new() { TabStop = false };
    private readonly TableLayoutPanel suggestionDetailHeading = new() { ColumnCount = 2, TabStop = false };
    private readonly Label suggestionPosition = CreateLabel("SuggestionPosition");
    private readonly Label suggestionContext = CreateLabel("SuggestionContext");
    private readonly Dictionary<string, Button> categoryChips = new(StringComparer.Ordinal);
    private string launcherCategory = "";
    private string? launcherContextSource;
    private int suggestionDpi = 96;
    private Font suggestionSmallFont = null!;
    private Font suggestionStrongFont = null!;
    private Font suggestionStrikeFont = null!;
    private Font suggestionTitleFont = null!;

    private int SuggestionPixels(int dip) => (dip * suggestionDpi + 48) / 96;

    private void InitializeSuggestionLayout()
    {
        suggestionSmallFont = new Font(Font.FontFamily, 9F);
        suggestionStrongFont = new Font(Font.FontFamily, 10F, FontStyle.Bold);
        suggestionStrikeFont = new Font(Font.FontFamily, 10F, FontStyle.Strikeout);
        suggestionTitleFont = new Font(Font.FontFamily, 20F, FontStyle.Bold);
        suggestionTitle.Font = suggestionTitleFont;
        suggestionCount.Font = suggestionDetailHeading.Font = suggestionSmallFont;
        suggestionPosition.Font = popupOriginalLabel.Font = popupReplacementLabel.Font = suggestionSmallFont;
        suggestionContext.Font = suggestionSmallFont;
        suggestionHeading.Controls.AddRange([suggestionTitle, suggestionCount]);
        suggestionChips.AccessibleName = "Suggestion categories";
        suggestionDetailHeading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 49));
        suggestionDetailHeading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 51));
        suggestionDetailHeading.Controls.Add(suggestionPosition, 1, 0);
        suggestionPosition.Anchor = AnchorStyles.Right;
        suggestionPosition.AutoEllipsis = true;
        suggestionList.Paint += PaintSuggestionBorder;
        Preview.Paint += PaintSuggestionBorder;
        DocumentOccurrences.HandleCreated += (_, _) => UpdateSuggestionListTheme();
        foreach (Control card in new Control[] { suggestionList, Preview, ReviewStatus, suggestionCount, CategoryLabel, popupOriginal, Change })
            card.SizeChanged += (_, _) => RoundSuggestionSurface(card, SuggestionPixels(card == Preview || card == suggestionList ? 8 : 6));
        foreach (Button button in new[] { Primary, AcceptAll, Dismiss, MoreActions, ExplainFix })
            button.SizeChanged += (_, _) =>
            {
                if (launcherLayout)
                    SetRoundedAction(button);
            };
    }

    private void ConfigureSuggestionLayout(bool docked)
    {
        ReviewSurface.Controls.Clear();
        Preview.Controls.Clear();
        if (docked)
        {
            suggestionList.Controls.Add(DocumentOccurrences);
            DocumentOccurrences.Dock = DockStyle.Fill;
            DocumentOccurrences.BorderStyle = BorderStyle.None;
            suggestionDetailHeading.Controls.Add(CategoryLabel, 0, 0);
            CategoryLabel.Anchor = AnchorStyles.Left;
            Preview.Controls.AddRange([suggestionDetailHeading, popupOriginalLabel, popupOriginal,
                popupReplacementLabel, Change, suggestionContext, ReviewStatus]);
            suggestionActions.Controls.AddRange([ExplainFix, MoreActions]);
            ReviewSurface.Controls.AddRange([suggestionHeading, DocumentScope, suggestionChips, suggestionList, Occurrences,
                Preview, alternativesLabel, Alternatives, UndoDismissAll, suggestionActions, Improve,
                Explanation, ToneDetails, ImpactDetails, ExtraActions, keyboardHint]);
        }
        else
        {
            DocumentOccurrences.Dock = DockStyle.None;
            DocumentOccurrences.BorderStyle = BorderStyle.Fixed3D;
            Preview.Controls.Add(Change);
            ClearSuggestionRounding(Preview);
            ClearSuggestionRounding(ReviewStatus);
            ClearSuggestionRounding(Change);
            ClearSuggestionRounding(CategoryLabel);
            ReviewStatus.Padding = Change.Padding = CategoryLabel.Padding = Padding.Empty;
            ReviewStatus.MinimumSize = Size.Empty;
            ReviewStatus.BackColor = Change.BackColor = CategoryLabel.BackColor = Color.Empty;
            keyboardHint.Padding = Padding.Empty;
            CategoryLabel.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            Change.Margin = Padding.Empty;
            suggestionActions.Controls.Add(MoreActions);
            ReviewSurface.Controls.AddRange([occurrencesLabel, DocumentScope, DocumentFilterGroup, DocumentOccurrences, Occurrences,
                CategoryLabel, Preview, alternativesLabel, Alternatives, ReviewStatus, UndoDismissAll,
                suggestionActions, Improve, ExplainFix, Explanation, ToneDetails, ImpactDetails, ExtraActions, keyboardHint]);
        }
        foreach (Button button in new[] { MoreActions, ExplainFix })
        {
            button.AutoSize = !docked;
            button.Margin = new Padding(3);
        }
        suggestionChips.TabIndex = DocumentFilterGroup.TabIndex;
        suggestionList.TabIndex = DocumentOccurrences.TabIndex;
    }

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
        if (!counts.ContainsKey(launcherCategory))
            launcherCategory = "";
        counts[""] = suggestions.Length;
        foreach (string key in categoryChips.Keys.Where(key => !counts.ContainsKey(key)).ToArray())
        {
            categoryChips[key].Dispose();
            categoryChips.Remove(key);
        }
        var keys = counts.Keys.OrderBy(key => key switch
        {
            "" => 0, "grammar" => 1, "spelling" => 2, "punctuation" => 3, "clarity" => 4, _ => 5,
        }).ThenBy(SuggestionCategoryLabel, StringComparer.OrdinalIgnoreCase);
        foreach (string key in keys)
        {
            if (!categoryChips.TryGetValue(key, out var chip))
            {
                chip = CreateButton("SuggestionCategory" + SuggestionCategoryLabel(key).Replace(" ", ""), "");
                chip.SizeChanged += (_, _) => RoundSuggestionSurface(chip, chip.Height / 2);
                chip.Click += (_, _) => SelectLauncherCategory(key);
                categoryChips.Add(key, chip);
                suggestionChips.Controls.Add(chip);
                FitSuggestionChip(chip);
            }
            chip.Text = $"{SuggestionCategoryLabel(key)} ({counts[key]})";
            chip.AccessibleName = chip.Text;
            chip.AccessibleDescription = key == launcherCategory ? "Selected category" : "Filter to this category";
        }
        int position = 0;
        foreach (string key in keys)
            suggestionChips.Controls.SetChildIndex(categoryChips[key], position++);
        suggestionCount.Text = suggestions.Length.ToString();
        suggestionCount.AccessibleName = suggestions.Length == 1 ? "1 suggestion" : $"{suggestions.Length} suggestions";
        suggestionChips.Visible = suggestions.Length > 0;
        ApplySuggestionPalette(InlineCardPalette.For(reviewDark));
    }

    private void SelectLauncherCategory(string key)
    {
        if (!open || accepting || targetChanged || !currentRequest() || key == launcherCategory)
            return;
        launcherCategory = key;
        RefreshDocumentSuggestions(selected?.OccurrenceId, 0);
        trace?.Invoke($"ReviewDocumentFilter{SuggestionCategoryLabel(key)}");
    }

    private void SetReviewFiltersEnabled(bool enabled) =>
        DocumentFilter.Enabled = suggestionChips.Enabled = enabled;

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

    private void SetSuggestionContext(Suggestion suggestion, string replacement)
    {
        suggestionPosition.Text = SuggestionLocation(suggestion, showLine: true);
        suggestionContext.Text = "";
        suggestionContext.Visible = false;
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
        string before = text[start..suggestion.Start];
        string after = text[suggestion.End..end];
        if (start > 0 && !IsSuggestionLineBreak(text[start - 1]))
            before = "…" + before;
        if (end < text.Length && !IsSuggestionLineBreak(text[end]))
            after += "…";
        suggestionContext.Text = $"{before}{suggestion.Original}{after}  →  {before}{replacement}{after}";
        suggestionContext.Visible = true;
    }

    private Color SuggestionRemovedInk => reviewDark ? Color.FromArgb(255, 177, 175) : Color.FromArgb(169, 38, 43);
    private Color SuggestionAddedInk => reviewDark ? Color.FromArgb(149, 231, 187) : Color.FromArgb(9, 114, 72);

    private void ApplySuggestionPalette(InlineCardPalette colors)
    {
        if (!launcherLayout)
            return;
        bool contrast = SystemInformation.HighContrast;
        ReviewSurface.BackColor = colors.Canvas;
        suggestionList.BackColor = Preview.BackColor = DocumentOccurrences.BackColor = colors.Surface;
        suggestionTitle.ForeColor = colors.Ink;
        suggestionCount.BackColor = CategoryLabel.BackColor = colors.Selected;
        suggestionCount.ForeColor = CategoryLabel.ForeColor = contrast ? SystemColors.HighlightText : colors.Suggestion;
        suggestionPosition.ForeColor = suggestionContext.ForeColor = colors.Muted;
        popupOriginal.BackColor = contrast ? colors.Surface : reviewDark ? Color.FromArgb(70, 39, 49) : Color.FromArgb(253, 237, 236);
        Change.BackColor = contrast ? colors.Surface : reviewDark ? Color.FromArgb(25, 59, 50) : Color.FromArgb(232, 249, 239);
        popupOriginal.ForeColor = contrast ? colors.Ink : SuggestionRemovedInk;
        Change.ForeColor = contrast ? colors.Ink : SuggestionAddedInk;
        ReviewStatus.BackColor = contrast ? colors.Surface : colors.Hover;
        ReviewStatus.ForeColor = colors.Ink;
        foreach (var (key, chip) in categoryChips)
        {
            bool selected = key == launcherCategory;
            StyleInlineButton(chip, selected, !selected, colors);
            if (selected && !contrast && !reviewDark)
                StyleSuggestionPrimary(chip);
        }
        if (!contrast && !reviewDark)
            StyleSuggestionPrimary(Primary);
        DocumentOccurrences.Invalidate();
        Preview.Invalidate();
    }

    private void UpdateSuggestionListTheme()
    {
        if (DocumentOccurrences.IsHandleCreated)
        {
            string? theme = launcherLayout && reviewDark && !SystemInformation.HighContrast ? "DarkMode_Explorer" : null;
            SetWindowTheme(DocumentOccurrences.Handle, theme, null);
        }
    }

    private static void StyleSuggestionPrimary(Button button)
    {
        button.BackColor = Color.FromArgb(21, 29, 47);
        button.ForeColor = Color.White;
        button.FlatAppearance.MouseOverBackColor = Color.FromArgb(38, 52, 79);
        button.FlatAppearance.MouseDownBackColor = button.FlatAppearance.MouseOverBackColor;
    }

    private void PaintSuggestionBorder(object? sender, PaintEventArgs args)
    {
        if (!launcherLayout || sender is not Control surface || surface.Width < 16 || surface.Height < 16)
            return;
        args.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var path = RoundedRectangle(Rectangle.Inflate(surface.ClientRectangle, -1, -1), SuggestionPixels(7));
        using var stroke = new Pen(InlineCardPalette.For(reviewDark).Border);
        args.Graphics.DrawPath(stroke, path);
    }

    private static void ClearSuggestionRounding(Control control)
    {
        var region = control.Region;
        control.Region = null;
        region?.Dispose();
    }

    private void RoundSuggestionSurface(Control control, int radius)
    {
        if (!launcherLayout)
            return;
        ClearSuggestionRounding(control);
        if (!SystemInformation.HighContrast && control.Width > 2 * radius && control.Height >= 2 * radius && radius > 0)
        {
            using var path = RoundedRectangle(control.ClientRectangle, radius);
            control.Region = new Region(path);
        }
    }

    private void FitSuggestionChip(Button chip)
    {
        int S(int dip) => SuggestionPixels(dip);
        chip.Padding = new Padding(S(6), S(1), S(6), S(1));
        chip.Margin = new Padding(0, 0, S(6), S(4));
    }

    private void FitSuggestionContents(int width, uint dpi)
    {
        suggestionDpi = (int)dpi;
        int S(int dip) => SuggestionPixels(dip);
        int margin = S(24);
        int content = Math.Max(S(75), width - 2 * margin - S(16));
        ReviewSurface.Padding = new Padding(margin, S(20), margin, S(12));
        foreach (Control item in ReviewSurface.Controls)
        {
            item.Margin = new Padding(0, 0, 0, S(9));
            item.MaximumSize = new Size(content, 0);
        }
        suggestionHeading.Margin = new Padding(0, 0, 0, S(3));
        suggestionCount.Margin = new Padding(S(6), S(1), 0, 0);
        suggestionCount.Padding = new Padding(S(6), S(1), S(6), S(1));
        DocumentScope.Margin = new Padding(0, 0, 0, S(15));
        foreach (Button chip in categoryChips.Values)
            FitSuggestionChip(chip);
        suggestionList.Width = content;
        suggestionList.Padding = new Padding(S(1));
        DocumentOccurrences.ItemHeight = S(43);
        SetSuggestionListHeight(visibleDocumentSuggestions.Length);
        int detailInset = S(12);
        int detailWidth = Math.Max(S(44), content - 2 * detailInset);
        Preview.Padding = new Padding(detailInset);
        Preview.MinimumSize = new Size(content, 0);
        suggestionDetailHeading.Size = new Size(detailWidth, S(24));
        CategoryLabel.Padding = new Padding(S(5), 0, S(5), 0);
        CategoryLabel.Margin = Padding.Empty;
        CategoryLabel.MaximumSize = new Size(Math.Max(S(40), detailWidth / 2), 0);
        suggestionPosition.MaximumSize = new Size(Math.Max(S(42), detailWidth / 2), S(21));
        foreach (var label in new[] { popupOriginal, Change, suggestionContext, ReviewStatus })
            label.MaximumSize = new Size(detailWidth, 0);
        popupOriginalLabel.Margin = popupReplacementLabel.Margin = new Padding(0, S(2), 0, S(3));
        popupOriginal.Padding = Change.Padding = new Padding(S(5), S(2), S(5), S(2));
        popupOriginal.Margin = Change.Margin = new Padding(0, 0, 0, S(6));
        popupOriginal.Font = suggestionStrikeFont;
        Change.Font = suggestionStrongFont;
        suggestionContext.Margin = new Padding(0, S(3), 0, 0);
        ReviewStatus.Padding = new Padding(S(7), S(5), S(7), S(5));
        ReviewStatus.MinimumSize = new Size(detailWidth, 0);
        ReviewStatus.Margin = new Padding(0, S(7), 0, 0);
        Alternatives.Width = content;
        keyboardHint.Padding = new Padding(0, S(5), 0, 0);
        foreach (Button button in new[] { Primary, AcceptAll, Dismiss, UndoDismissAll })
        {
            button.Padding = new Padding(S(6), S(4), S(6), S(4));
            button.Margin = new Padding(0, 0, S(6), S(5));
        }
        foreach (Button button in new[] { MoreActions, ExplainFix })
        {
            button.Size = new Size(S(31), S(30));
            button.Margin = new Padding(0, 0, S(5), S(4));
        }
        foreach (var button in new[] { Primary, AcceptAll, Dismiss, MoreActions, ExplainFix })
            SetRoundedAction(button);
    }

    private void SetSuggestionListHeight(int count)
    {
        suggestionList.Visible = count > 0;
        int maxItems = ClientSize.Height < SuggestionPixels(660) ? 3 : 4;
        suggestionList.Height = Math.Max(1, Math.Min(count, maxItems) * DocumentOccurrences.ItemHeight + suggestionList.Padding.Vertical);
    }

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SetWindowTheme(nint window, string? subAppName, string? subIdList);
}

