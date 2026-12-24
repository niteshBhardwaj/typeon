using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace WritingAssistant;

public sealed partial class MainWindow
{
    private sealed record HostedTool(UIElement View, Action Unsubscribe);

    private readonly Dictionary<LauncherToolWindow, HostedTool> hostedTools = [];
    private readonly HashSet<LauncherToolWindow> detachedTools = [];

    private void ThemeDetachedTool(LauncherToolWindow window)
    {
        if (window.Content is FrameworkElement view) view.RequestedTheme = appearanceTheme;
        if (window.Content is ScrollViewer scroll) scroll.Background = appearanceCanvas;
    }

    private void ForgetDetachedTool(object sender, WindowEventArgs args)
    {
        if (sender is LauncherToolWindow window)
        {
            detachedTools.Remove(window);
            window.Closed -= ForgetDetachedTool;
        }
    }
    private readonly List<LauncherToolWindow> toolHistory = [];
    private Grid? launcherToolPage;
    private ContentControl? launcherToolContent;
    private Button? launcherToolBack;
    private LauncherToolWindow? currentLauncherTool;

    private void PresentTool(LauncherToolWindow window)
    {
        if (activeLauncherPopup is null)
            OpenLauncherHome(LauncherDestination.WritingTools);
        if (launcherReview is not { HasLauncherPopup: true } popup)
        {
            if (detachedTools.Add(window)) window.Closed += ForgetDetachedTool;
            ThemeDetachedTool(window);
            window.Activate();
            SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(window));
            return;
        }
        if (popup.DeferUntilLauncherEntranceEnds(() =>
        {
            if (window is not DraftWindow || ReferenceEquals(window, draftWindow)) PresentTool(window);
        }))
            return;

        if (popup.Destination != LauncherDestination.WritingTools || launcherWorkspaceRoot is null)
            popup.SelectLauncherPage(LauncherDestination.WritingTools, focus: false);
        if (!hostedTools.TryGetValue(window, out var hosted))
        {
            if (detachedTools.Remove(window)) window.Closed -= ForgetDetachedTool;
            var view = window.Content;
            if (view is FrameworkElement element)
                element.RequestedTheme = ElementTheme.Default;
            window.Content = null;
            if (window.AppWindow.IsVisible)
                window.AppWindow.Hide();
            window.LauncherHost = popup.LauncherHandle;
            window.Closed += OnClosed;
            hosted = new HostedTool(view, () => window.Closed -= OnClosed);
            hostedTools.Add(window, hosted);
        }
        if (currentLauncherTool is { } previous && previous != window)
        {
            toolHistory.Remove(previous);
            toolHistory.Add(previous);
        }
        toolHistory.Remove(window);
        ShowHostedTool(window, hosted.View);
        popup.RaiseLauncherPopup();

        void OnClosed(object sender, WindowEventArgs args)
        {
            if (hostedTools.Remove(window, out var closed))
                closed.Unsubscribe();
            FinishHostedTool(window);
        }
    }

    private void FinishHostedTool(LauncherToolWindow window, bool standalone = false)
    {
        toolHistory.Remove(window);
        if (currentLauncherTool != window)
            return;
        var completed = window is (RewriteWindow { Applied: true } or DraftWindow { Applied: true }) && toolHistory.Count == 0
            ? activeLauncherPopup : null;
        ReturnFromHostedTool(standalone);
        if (completed is null)
            return;

        // The editor has focus again. Leaving the empty Writing tools page
        // open hides the launcher and can cover the text just corrected.
        // Release the XAML island after the tool's Closed handlers finish.
        DispatcherQueue.TryEnqueue(() =>
        {
            if (ReferenceEquals(activeLauncherPopup, completed) && currentLauncherTool is null &&
                launcherReview is { Destination: LauncherDestination.WritingTools })
                CancelLauncherPopup(completed);
        });
    }

    private void ShowHostedTool(LauncherToolWindow window, UIElement view)
    {
        if (launcherToolPage is null)
        {
            var page = new Grid();
            page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var back = new Button
            {
                Style = WorkspaceLayout.Style("ToolBackButtonStyle"),
                Margin = new Thickness(WorkspaceLayout.PageGutter.Left, 14, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            back.Click += (_, _) => ReturnFromHostedTool();
            var goBack = new Microsoft.UI.Xaml.Input.KeyboardAccelerator
            {
                Key = Windows.System.VirtualKey.Left,
                Modifiers = Windows.System.VirtualKeyModifiers.Menu,
            };
            goBack.Invoked += (_, args) => { args.Handled = true; ReturnFromHostedTool(); };
            back.KeyboardAccelerators.Add(goBack);
            launcherToolBack = back;
            page.Children.Add(back);
            var body = new ContentControl
            {
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch,
            };
            Grid.SetRow(body, 1);
            page.Children.Add(body);
            launcherToolContent = body;
            launcherToolPage = page;
            launcherWorkspaceRoot!.Children.Add(page);
        }
        currentLauncherTool = window;
        string parent = toolHistory.Count > 0 ? toolHistory[^1].Title : "Writing tools";
        const string productPrefix = "TypeOn ";
        if (parent.StartsWith(productPrefix, StringComparison.Ordinal))
            parent = parent[productPrefix.Length..];
        var breadcrumb = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        breadcrumb.Children.Add(new FontIcon { Glyph = "\uE72B", FontSize = 14 });
        breadcrumb.Children.Add(new TextBlock { Text = parent });
        launcherToolBack!.Content = breadcrumb;
        AutomationProperties.SetAutomationId(launcherToolBack, "ReturnFromTool");
        AutomationProperties.SetName(launcherToolBack, $"Back to {parent}");
        launcherToolContent!.Content = view;
        WorkspaceRoot.Visibility = Visibility.Collapsed;
        launcherToolPage.Visibility = Visibility.Visible;
        WorkspaceLayout.Reveal(launcherToolPage);
        if (window is not (SnippetWindow or WritingAgentWindow))
            WorkspaceLayout.FocusAfterLayout(launcherToolBack, () => currentLauncherTool == window);
        window.FocusHostedTool();
    }

    private void ReturnFromHostedTool(bool standalone = false)
    {
        // Back ends the active draft just like Close. WriterEnded clears the
        // session before asking the host to navigate back.
        if (currentLauncherTool is DraftWindow writer && ReferenceEquals(writer, draftWindow))
        {
            writer.EndSession();
            return;
        }
        if (toolHistory.Count > 0)
        {
            var previous = toolHistory[^1];
            toolHistory.RemoveAt(toolHistory.Count - 1);
            ShowHostedTool(previous, hostedTools[previous].View);
        }
        else
        {
            var source = currentLauncherTool switch
            {
                DraftWindow when standalone => FreeDraftButton,
                SnippetWindow => SnippetTool,
                PersonalVoiceWindow => VoiceTool,
                WorkspaceWindow => WorkspaceTool,
                GuidedWritingWindow guided => guided.Recipe == GuidedWritingRecipe.Rubric ? RubricTool : LetterTool,
                _ => LauncherDraftButton,
            };
            HideHostedTool();
            WorkspaceLayout.FocusAfterLayout(source, () => currentLauncherTool is null &&
                launcherReview is { HasLauncherPopup: true, Destination: LauncherDestination.WritingTools });
        }
    }

    private void HideHostedTool()
    {
        toolHistory.Clear();
        currentLauncherTool = null;
        if (draftWindow is { LauncherHost: > 0 } writer) writer.EndSession();
        if (launcherToolContent is { } body)
            body.Content = null;
        if (launcherToolPage is { } page)
            page.Visibility = Visibility.Collapsed;
        WorkspaceRoot.Visibility = Visibility.Visible;
    }

    private void ReleaseHostedTools()
    {
        HideHostedTool();
        foreach (var (window, hosted) in hostedTools)
        {
            hosted.Unsubscribe();
            window.LauncherHost = 0;
            window.Content = hosted.View;
        }
        hostedTools.Clear();
        launcherToolContent = null;
        launcherToolBack = null;
        launcherToolPage = null;
    }
}
