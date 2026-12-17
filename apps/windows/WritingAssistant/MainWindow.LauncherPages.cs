using System.Drawing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace WritingAssistant;

public sealed partial class MainWindow
{
    private ReviewWindow? launcherReview;
    private LauncherPopup? reviewedLauncherPopup;
    private Grid? launcherWorkspaceRoot;
    private bool navigatingLauncher;
    private bool launcherShuttingDown;

    private ReviewWindow GetLauncherReview() => launcherReview ??= new ReviewWindow(reviewTaskbarForQa, DarkAppearance, launcher: true);

    private Task UseReviewWindow(LauncherPopup? popup, Action<ReviewWindow> action)
    {
        if (popup is null)
            return reviewDispatcher.Run(action);
        if (ReferenceEquals(activeLauncherPopup, popup))
            action(GetLauncherReview());
        return Task.CompletedTask;
    }

    private LauncherPopup CreateLauncherPopup(Rectangle anchor, bool writingDesk = false)
    {
        LauncherPopup popup = null!;
        popup = new(anchor,
            DisplayLauncherPage, () => appearanceMode, SelectAppearance,
            () => SettingsSection.Items.Cast<ComboBoxItem>().Select(item => (string)item.Content).ToArray(),
            section =>
            {
                SettingsSection.SelectedIndex = section;
                SettingsSection.Focus(FocusState.Keyboard);
            }, () => LauncherPopupClosed(popup), writingDesk);
        return popup;
    }

    private void DisplayLauncherPage(LauncherDestination destination, Grid host)
    {
        Interlocked.Increment(ref chatCapture);
        HideHostedTool();
        bool draftReviewPage = destination == LauncherDestination.Suggestions;
        if (draftReviewPage && (activeLauncherPopup?.WritingDesk != true || launcherReview?.HasOpenReview == true))
            return;
        if (launcherWorkspaceRoot is null)
        {
            launcherWorkspaceRoot = host;
            Content = null;
            LauncherDraftButton.Visibility = Visibility.Visible;
            host.Children.Add(WorkspaceRoot);
        }
        navigatingLauncher = true;
        try
        {
            if (destination == LauncherDestination.Chat)
                OpenChat();
            else if (draftReviewPage)
            {
                ShowDesktopPage(LauncherDestination.Proofread);
                if (sampleAnalysis is { Suggestions.Length: > 0 })
                    ShowDraftReview();
            }
            else
            {
                ShowDesktopPage(destination);
                if (destination == LauncherDestination.Proofread)
                    ProofreadPage.ChangeView(null, 0, null, disableAnimation: true);
            }
        }
        finally { navigatingLauncher = false; }
    }

    private void RestoreLauncherWorkspace()
    {
        if (launcherWorkspaceRoot is not { } host)
            return;
        ReleaseHostedTools();
        host.Children.Clear();
        launcherWorkspaceRoot = null;
        LauncherDraftButton.Visibility = Visibility.Collapsed;
        if (!launcherShuttingDown)
            Content = WorkspaceRoot;
    }

    private void ShutdownLauncherHome()
    {
        launcherShuttingDown = true;
        launcherReview?.Destroy();
    }

    private nint WritingSurfaceHandle => launcherReview is { HasLauncherPopup: true } popup
        ? popup.LauncherHandle : WinRT.Interop.WindowNative.GetWindowHandle(this);

    private void ActivateWritingSurface()
    {
        if (launcherReview is { HasLauncherPopup: true } popup)
            popup.RaiseLauncherPopup();
        else
            OpenLauncherHome(LauncherDestination.Chat);
    }
}
