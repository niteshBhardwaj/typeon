using System.Drawing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Windows.Graphics;
using Forms = System.Windows.Forms;

namespace WritingAssistant;

public sealed partial class MainWindow
{
    private ReviewWindow? launcherReview;
    private LauncherPopup? reviewedLauncherPopup;
    private DesktopWindowXamlSource? launcherIsland;
    private Forms.Control? launcherIslandHost;
    private Grid? launcherWorkspaceRoot;
    private bool navigatingLauncher;
    private bool launcherShuttingDown;

    private ReviewWindow GetLauncherReview() => launcherReview ??= new ReviewWindow(reviewTaskbarForQa, DarkAppearance);

    private Task UseReviewWindow(LauncherPopup? popup, Action<ReviewWindow> action)
    {
        if (popup is null)
            return reviewThread.Run(action);
        if (ReferenceEquals(activeLauncherPopup, popup))
            action(GetLauncherReview());
        return Task.CompletedTask;
    }

    private LauncherPopup CreateLauncherPopup(Rectangle anchor)
    {
        LauncherPopup popup = null!;
        popup = new(anchor, DesktopNav.MenuItems.Contains(FirstUseDestination),
            DisplayLauncherPage, () => appearanceMode, SelectAppearance, () => LauncherPopupClosed(popup));
        return popup;
    }

    private void DisplayLauncherPage(LauncherDestination destination, nint host)
    {
        HideHostedTool();
        if (destination == LauncherDestination.Suggestions)
        {
            launcherIsland?.SiteBridge.Hide();
            return;
        }

        if (launcherIsland is null)
        {
            launcherIsland = new DesktopWindowXamlSource();
            launcherIsland.Initialize(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(host));
            launcherIslandHost = Forms.Control.FromHandle(host);
            if (launcherIslandHost is not null)
                launcherIslandHost.SizeChanged += ResizeLauncherIsland;
            launcherWorkspaceRoot = new Grid { RequestedTheme = appearanceTheme, Background = appearanceCanvas };
            Content = null;
            LauncherDraftButton.Visibility = Visibility.Visible;
            launcherWorkspaceRoot.Children.Add(WorkspaceRoot);
            launcherIsland.Content = launcherWorkspaceRoot;
        }
        ResizeLauncherIsland(null, EventArgs.Empty);
        launcherIsland.SiteBridge.Show();
        navigatingLauncher = true;
        try
        {
            if (destination == LauncherDestination.Chat)
                OpenChat();
            else if (ItemForLauncherPage(destination) is { } item)
                ShowDesktopPage(item);
        }
        finally { navigatingLauncher = false; }
    }

    private void ResizeLauncherIsland(object? sender, EventArgs args)
    {
        if (launcherIsland is { } island && launcherIslandHost is { Width: > 0, Height: > 0 } host)
            island.SiteBridge.MoveAndResize(new RectInt32(0, 0, host.Width, host.Height));
    }

    private void RestoreLauncherWorkspace()
    {
        if (launcherIsland is not { } island)
            return;
        ReleaseHostedTools();
        if (launcherIslandHost is { } host)
            host.SizeChanged -= ResizeLauncherIsland;
        launcherIslandHost = null;
        launcherWorkspaceRoot!.Children.Remove(WorkspaceRoot);
        island.Content = null;
        island.Dispose();
        launcherIsland = null;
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

    private NavigationViewItem? ItemForLauncherPage(LauncherDestination destination) => destination switch
    {
        LauncherDestination.Proofread => ProofreadDestination,
        LauncherDestination.WritingTools => ToolsDestination,
        LauncherDestination.Preferences => PreferencesDestination,
        LauncherDestination.Privacy => PrivacyDestination,
        LauncherDestination.Connections => ConnectionsDestination,
        LauncherDestination.GetStarted => FirstUseDestination,
        _ => null,
    };

    private void SyncLauncherPage(NavigationViewItem item)
    {
        if (launcherIsland is null || navigatingLauncher)
            return;
        foreach (var destination in Enum.GetValues<LauncherDestination>())
        {
            if (ReferenceEquals(ItemForLauncherPage(destination), item))
            {
                launcherReview?.SelectLauncherPage(destination, focus: false, navigate: false);
                return;
            }
        }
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
