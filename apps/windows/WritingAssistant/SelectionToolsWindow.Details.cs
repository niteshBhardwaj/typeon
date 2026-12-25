using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Windows.System;
using Windows.UI.Text;
using WritingAssistant.Engine;
using static WritingAssistant.FloatingSurface;

namespace WritingAssistant;

internal sealed partial class SelectionToolsWindow
{
    private static readonly SelectionTab askTab = new(SelectionAction.Ask, "Ask");
    private bool IsAsk => !showingFixes && selectedAction == SelectionAction.Ask;
    private readonly TextBox question = Identify(new TextBox
    {
        PlaceholderText = "Ask about this selection…", TextWrapping = TextWrapping.Wrap,
        AcceptsReturn = true, MinHeight = 40, MaxHeight = 90, MaxLength = 1024,
        VerticalContentAlignment = VerticalAlignment.Top, Padding = new Thickness(11, 8, 11, 8)
    }, "SelectionQuestion", "Ask about this selection");
    private readonly TextBlock disclosure = WorkspaceLayout.Note("");
    private Button sendQuestion = null!;
    private readonly TextBlock tracked = new() { TextWrapping = TextWrapping.Wrap, FontSize = 16, LineHeight = 26, IsTextSelectionEnabled = true };
    private readonly ScrollViewer changes = new() { MaxHeight = 188, Padding = new Thickness(0) };

    private readonly FontIcon shield = new() { Glyph = "\uEA18", FontSize = 15 };
    private readonly ToggleSwitch changeSwitch = Identify(new ToggleSwitch
    {
        OnContent = null, OffContent = null, Width = 42,
        MinWidth = 0, MinHeight = 28, Padding = new Thickness(0)
    }, "SelectionShowChanges", "Show changes");

    private static StackPanel Caption(string text, string? leading = null, string? trailing = null)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
        if (leading is not null) row.Children.Add(new FontIcon { Glyph = leading, FontSize = 16 });
        row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        if (trailing is not null) row.Children.Add(new FontIcon { Glyph = trailing, FontSize = trailing == "\uE70D" ? 11 : 14 });
        return row;
    }

    private readonly StackPanel comparison = new() { Orientation = Orientation.Horizontal, Spacing = 8 };

    private void InitializeSelectionDetails()
    {
        changes.Content = tracked;
        versionList.Content = versions;
        summaryRow.Children.Add(new FontIcon { Glyph = "\uE930", FontSize = 16, Style = WorkspaceLayout.Style("SelectionSummaryGlyph") });
        Grid.SetColumn(changeSummary, 1);
        summaryRow.Children.Add(changeSummary);
        // The island resolves ToggleSwitch resources from WinUI before the
        // app dictionary. Scope the brand colors to this switch only.
        var themes = Microsoft.UI.Xaml.Application.Current.Resources.ThemeDictionaries;
        foreach (string key in new[] { "Light", "Default" })
        {
            if (themes[key] is not ResourceDictionary theme) continue;
            var colors = new ResourceDictionary();
            foreach (var state in new[] { "", "PointerOver", "Pressed" })
            {
                colors["ToggleSwitchFillOn" + state] = theme["TypeOnBrand"];
                colors["ToggleSwitchStrokeOn" + state] = theme["TypeOnBrand"];
                colors["ToggleSwitchKnobFillOn" + state] = theme["TypeOnOnBrand"];
            }
            changeSwitch.Resources.ThemeDictionaries[key] = colors;
            // The system hover state otherwise masks the selected tab.
            var hover = new ResourceDictionary();
            hover["ButtonBackgroundPointerOver"] = theme["TypeOnInset"];
            hover["ButtonForegroundPointerOver"] = theme["TypeOnBrand"];
            hover["ButtonBorderBrushPointerOver"] = theme["TypeOnInset"];
            actions.Resources.ThemeDictionaries[key] = hover;
        }
        actions.Resources.ThemeDictionaries["HighContrast"] = new ResourceDictionary();
        changeSwitch.Resources.ThemeDictionaries["HighContrast"] = new ResourceDictionary();
        comparison.Children.Add(new TextBlock { Text = "Show changes", VerticalAlignment = VerticalAlignment.Center });
        comparison.Children.Add(changeSwitch);
        changeSwitch.Toggled += (_, _) =>
        {
            if (!expanded || replacement is null) return;
            LayoutCard();
        };
        AutomationProperties.SetHelpText(changeSwitch, "Show removed words struck through and additions underlined.");
        ToolTipService.SetToolTip(changeSwitch, "Compare original and corrected text");
        disclosure.FontSize = 12;
        fixes.MinHeight = 32;
        fixes.FontSize = 13;
        fixes.HorizontalAlignment = HorizontalAlignment.Left;
        fixes.Padding = new Thickness(10, 4, 10, 4);
        question.GotFocus += (_, _) => { if (IsAsk && !CardHasFocus) FocusQuestion(); };
        AutomationProperties.SetAutomationId(tracked, "SelectionChanges");
        sendQuestion = MakeButton("Send", async () => await GeneratePreview());
        question.TextChanged += (_, _) =>
        {
            if (!IsAsk || context is null) return;
            StopRequest();
            SetResult(null, "", connectRequired: !context.UsesChatGpt);
        };
        question.PreviewKeyDown += async (_, args) =>
        {
            // Read Shift for the queued Enter event, even if the keys have since been released.
            if (args.Key != VirtualKey.Enter || Microsoft.UI.Input.InputKeyboardSource
                .GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) return;
            args.Handled = true;
            if (sendQuestion.IsEnabled) await GeneratePreview();
        };
    }

    private void FocusQuestion()
    {
        SetForegroundWindow(Handle);
        if (!CardHasFocus) return;
        island.Enter();
        question.Focus(FocusState.Programmatic);
    }

    private Microsoft.UI.Xaml.Media.Brush ChangeBrush(bool addition)
    {
        if (new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast) return tracked.Foreground;
        var color = addition
            ? (dark ? (0x73, 0xE2, 0xC1) : (0x00, 0x68, 0x57))
            : (dark ? (0xFF, 0xA0, 0xA8) : (0xAB, 0x22, 0x35));
        return new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255,
            (byte)color.Item1, (byte)color.Item2, (byte)color.Item3));
    }

    private static int CountWords(string text)
    {
        int count = 0;
        bool inWord = false;
        foreach (char c in text)
        {
            if (char.IsWhiteSpace(c)) inWord = false;
            else if (!inWord && char.IsLetterOrDigit(c)) { count++; inWord = true; }
        }
        return count;
    }

    private void RenderChanges(string? result)
    {
        tracked.Inlines.Clear();
        AutomationProperties.SetName(tracked, "");
        changeSummary.Text = "";
        if (result is null || context is null || !showingFixes && selectedAction is not (SelectionAction.Proofread or SelectionAction.Improve)) return;
        string original = context.Source.Passage;
        AutomationProperties.SetName(tracked, $"Original: {original}. Corrected: {result}");
        var removedBrush = ChangeBrush(false);
        var addedBrush = ChangeBrush(true);
        bool edited = false;
        foreach (var (removed, added, common) in DraftCorrection.Track(original, result))
        {
            edited |= removed.Length > 0 || added.Length > 0;
            if (removed.Length > 0)
                tracked.Inlines.Add(new Run { Text = removed, TextDecorations = TextDecorations.Strikethrough, Foreground = removedBrush });
            if (removed.Length > 0 && added.Length > 0 && !char.IsWhiteSpace(removed[^1]) && !char.IsWhiteSpace(added[0]))
                tracked.Inlines.Add(new Run { Text = " " });
            if (added.Length > 0)
                tracked.Inlines.Add(new Run { Text = added, TextDecorations = TextDecorations.Underline,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = addedBrush });
            if (common.Length > 0) tracked.Inlines.Add(new Run { Text = common });
        }
        if (!showingFixes && selectedAction == SelectionAction.Improve && edited)
        {
            // Alignment fragments are not phrases. Report a measurable change.
            int fewer = CountWords(original) - CountWords(result);
            changeSummary.Text = fewer switch
            {
                1 => "Shortened by one word",
                > 1 => $"Shortened by {fewer} words",
                _ => "Wording revised"
            };
        }
        changes.ChangeView(null, 0, null, true);
    }
}
