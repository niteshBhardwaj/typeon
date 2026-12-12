using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace WritingAssistant;

internal static class WorkspaceLayout
{
    internal static Style Style(string key) => (Style)Application.Current.Resources[key];

    internal static Thickness PageGutter => (Thickness)Application.Current.Resources["PageGutter"];

    internal static StackPanel ToolPage() => new() { Style = Style("ToolPageStyle") };

    internal static TextBlock Heading(string title, AutomationHeadingLevel level = AutomationHeadingLevel.Level1)
    {
        var heading = new TextBlock
        {
            Text = title,
            Style = Style(level == AutomationHeadingLevel.Level1 ? "PageHeadingStyle" : "SectionHeadingStyle"),
            TextWrapping = TextWrapping.Wrap,
        };
        AutomationProperties.SetHeadingLevel(heading, level);
        return heading;
    }

    internal static TextBlock Note(string text) => new() { Text = text, Style = Style("SupportingTextStyle") };

    internal static void CollapseWhenEmpty(TextBlock status)
    {
        static void Update(TextBlock text) =>
            text.Visibility = string.IsNullOrWhiteSpace(text.Text) ? Visibility.Collapsed : Visibility.Visible;
        status.RegisterPropertyChangedCallback(TextBlock.TextProperty, (sender, _) => Update((TextBlock)sender));
        Update(status);
    }

    internal static Border Card(string? title, params UIElement[] controls)
    {
        var section = new StackPanel { Spacing = 10 };
        if (title is not null)
            section.Children.Add(Heading(title, AutomationHeadingLevel.Level2));
        foreach (var control in controls)
            section.Children.Add(control);
        return new Border { Style = Style("WorkspaceCardStyle"), Child = section };
    }

    internal static ActionRow Actions(params UIElement[] controls)
    {
        var row = new ActionRow();
        foreach (var control in controls)
            row.Children.Add(control);
        return row;
    }

    internal static ScrollViewer Scroll(UIElement content) => new()
    {
        Content = content,
        HorizontalScrollMode = ScrollMode.Disabled,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };

    internal static ContentDialog ThemeDialog(FrameworkElement owner, ContentDialog dialog)
    {
        dialog.Style = Style("WorkspaceDialogStyle");
        dialog.RequestedTheme = owner.ActualTheme;
        dialog.XamlRoot = owner.XamlRoot;
        return dialog;
    }
}
