using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using System.Numerics;

namespace WritingAssistant;

// Widths are effective pixels. Only the additional text scale affects
// how much space is needed for each label and its control.
internal static class WorkspaceSizing
{
    internal static bool PairTools(double available, double scale) =>
        available >= 2 * Math.Ceiling(360 * scale) + 16;

    internal static double ReviewColumn(double available, double scale)
    {
        double width = Math.Ceiling(336 * scale);
        return available >= Math.Ceiling(416 * scale) + 18 + width ? width : 0;
    }

    internal static double ShortcutColumn(double available, double scale)
    {
        double width = Math.Ceiling(120 * scale);
        return available >= Math.Ceiling(220 * scale) + 12 + width ? width : 0;
    }

    // Two arrow buttons and two gaps leave the rest for the category picker.
    internal static bool StackNavigation(double available, double scale) =>
        available < 2 * (36 + 6) + Math.Ceiling(196 * scale);
}

internal static class WorkspaceLayout
{
    private static readonly Windows.UI.ViewManagement.UISettings Settings = new();
    internal static bool HighContrast => System.Windows.Forms.SystemInformation.HighContrast;
    internal static bool MotionEnabled => Settings.AnimationsEnabled && !HighContrast;

    // Only compositor properties change. Never animate layout, the caret or hit targets.
    internal static void Reveal(FrameworkElement element)
    {
        if (!element.IsLoaded || !MotionEnabled) return;
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, 0.76f);
        fade.InsertKeyFrame(1, 1);
        fade.Duration = TimeSpan.FromMilliseconds(150);
        visual.StartAnimation("Opacity", fade);
        var rise = visual.Compositor.CreateVector3KeyFrameAnimation();
        rise.InsertKeyFrame(0, new Vector3(0, 6, 0));
        rise.InsertKeyFrame(1, Vector3.Zero, visual.Compositor.CreateCubicBezierEasingFunction(
            new Vector2(.16f, 1), new Vector2(.3f, 1)));
        rise.Duration = TimeSpan.FromMilliseconds(185);
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        visual.StartAnimation("Translation", rise);
    }

    internal static void AttachFeedback(Button button)
    {
        button.PointerEntered += (_, _) => Scale(1.025f);
        button.PointerExited += (_, _) => Scale(1);
        button.PointerCanceled += (_, _) => Scale(1);
        button.LostFocus += (_, _) => Scale(1);
        void Scale(float value)
        {
            if (!button.IsLoaded || button.Content is not FrameworkElement child) return;
            var visual = ElementCompositionPreview.GetElementVisual(child);
            if (!MotionEnabled)
            {
                visual.StopAnimation("Scale");
                visual.Scale = Vector3.One;
                return;
            }
            visual.CenterPoint = new Vector3(child.ActualSize / 2, 0);
            var animation = visual.Compositor.CreateVector3KeyFrameAnimation();
            animation.InsertKeyFrame(1, new Vector3(value, value, 1));
            animation.Duration = TimeSpan.FromMilliseconds(110);
            visual.StartAnimation("Scale", animation);
        }
    }

    internal static Style Style(string key) => (Style)Application.Current.Resources[key];

    // Collapsing the previous page moves focus to the first control in the
    // island. Wait until this layout pass finishes before focusing its editor.
    internal static void FocusAfterLayout(Control target, Func<bool> stillCurrent)
    {
        target.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (target.IsLoaded && target.IsEnabled && stillCurrent())
                target.Focus(FocusState.Programmatic);
        });
    }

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
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        HorizontalScrollMode = ScrollMode.Disabled,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };

    internal static ContentDialog ThemeDialog(FrameworkElement owner, ContentDialog dialog)
    {
        dialog.Style = Style("WorkspaceDialogStyle");
        dialog.RequestedTheme = owner.ActualTheme;
        dialog.XamlRoot = owner.XamlRoot;
        // A dialog has its own popup root. Track the owner only while visible.
        void FollowTheme(FrameworkElement element, object args) => dialog.RequestedTheme = element.ActualTheme;
        dialog.Opened += (_, _) =>
        {
            dialog.RequestedTheme = owner.ActualTheme;
            owner.ActualThemeChanged += FollowTheme;
        };
        dialog.Closed += (_, _) => owner.ActualThemeChanged -= FollowTheme;
        return dialog;
    }
}
