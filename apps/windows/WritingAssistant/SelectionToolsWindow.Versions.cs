using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using WritingAssistant.Engine;

namespace WritingAssistant;

internal sealed partial class SelectionToolsWindow
{
    private string localCheckMessage = "Checking the selection…";
    private bool RewriteAction => !showingFixes && selectedAction is SelectionAction.Improve or SelectionAction.Rephrase;
    private readonly Button retryRewrite;
    private sealed record RetryPreview(string Text, string Model, bool ShowChanges);
    private RetryPreview? retryPreview;

    private bool RestoreRetry(RetryPreview? previous, string reason)
    {
        if (previous is null || !RewriteAction || context?.Permitted() != true || awaitingManualCheck)
            return false;

        // Only restore validated content. The streaming TextBox may already
        // contain part of the failed reply. Replacement rechecks the selection.
        SetResult(previous.Text, $"{reason} Showing the previous version.", model: previous.Model);
        changeSwitch.IsOn = previous.ShowChanges;
        return true;
    }

    private readonly Grid summaryRow = new()
    {
        ColumnSpacing = 8,
        ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition() }
    };
    private readonly TextBlock changeSummary = WorkspaceLayout.Note("");
    private readonly StackPanel versions = new() { Spacing = 8 };
    private readonly ScrollViewer versionList = new()
    {
        MaxHeight = 235, HorizontalContentAlignment = HorizontalAlignment.Stretch,
        IsVerticalScrollChainingEnabled = false
    };

    // A WinUI TextBox can report a single line until the next island layout.
    // Reserve the wrapped text height on the first frame as well.
    private readonly TextBlock previewMeasure = new() { TextWrapping = TextWrapping.Wrap, MaxHeight = 188 };
    private void MeasurePreview(double width)
    {
        if (preview.Visibility != Visibility.Visible) return;
        previewMeasure.FontSize = preview.FontSize;
        previewMeasure.Text = preview.Text;
        previewMeasure.Measure(new Windows.Foundation.Size(Math.Max(1, width - body.Padding.Left - body.Padding.Right - 8), preview.MaxHeight));
        preview.MinHeight = Math.Clamp(Math.Ceiling(previewMeasure.DesiredSize.Height) + 4, 25, preview.MaxHeight);
    }

    private static void StyleChoice(RadioButton option)
    {
        var themes = Microsoft.UI.Xaml.Application.Current.Resources.ThemeDictionaries;
        foreach (string key in new[] { "Light", "Default" })
        {
            if (themes[key] is not ResourceDictionary theme) continue;
            var colors = new ResourceDictionary();
            foreach (var state in new[] { "", "PointerOver", "Pressed" })
            {
                colors["RadioButtonOuterEllipseCheckedFill" + state] = theme["TypeOnBrand"];
                colors["RadioButtonOuterEllipseCheckedStroke" + state] = theme["TypeOnBrand"];
                colors["RadioButtonCheckGlyphStrokeChecked" + state] = theme["TypeOnOnBrand"];
            }
            option.Resources.ThemeDictionaries[key] = colors;
        }
        option.Resources.ThemeDictionaries["HighContrast"] = new ResourceDictionary();
    }

    private void CreateOptions(string first, string second)
    {
        versions.Children.Clear();
        foreach (string version in new[] { first, second })
        {
            bool initial = versions.Children.Count == 0;
            var option = new RadioButton
            {
                GroupName = "SelectionRephrasing", IsChecked = initial,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = new TextBlock { Text = version, FontSize = 16, TextWrapping = TextWrapping.Wrap }
            };
            StyleChoice(option);
            AutomationProperties.SetAutomationId(option, initial ? "SelectionVersion1" : "SelectionVersion2");
            AutomationProperties.SetName(option, version);
            var row = new Border { Child = option, Style = WorkspaceLayout.Style(initial ? "SelectionOptionChecked" : "SelectionOption") };
            versions.Children.Add(row);
            option.Checked += (_, _) =>
            {
                if (!versions.Children.Contains(row) || applying || !RewriteAction || request is not null) return;
                foreach (Border item in versions.Children)
                    item.Style = WorkspaceLayout.Style(item == row ? "SelectionOptionChecked" : "SelectionOption");
                // Choosing a version only changes the preview. Copy and Replace
                // use this exact text, keeping the original selection intact.
                replacement = version;
                preview.Text = version.ReplaceLineEndings(Environment.NewLine);
                status.Text = "";
                LayoutCard();
            };
            row.Tapped += (_, _) =>
            {
                if (!applying && request is null) option.IsChecked = true;
            };
        }
        versionList.ChangeView(null, 0, null, true);
    }
}
