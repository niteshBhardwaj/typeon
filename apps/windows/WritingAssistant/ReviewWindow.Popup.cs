using Visibility = Microsoft.UI.Xaml.Visibility;
using System.Drawing;
using System.Windows.Forms;
using WritingAssistant.Badge;
using WritingAssistant.Focus;

namespace WritingAssistant;

internal sealed partial class ReviewWindow
{
    private Rectangle? launcherDock;
    private bool launcherLayout => launcherDock is not null;
    private bool UsesSuggestionList => document is not null || launcherLayout;
    private LauncherChrome? chrome;
    private string popupNotice = "";
    private bool expandedDesk;
    private LauncherPopup? popup;
    private LauncherDestination popupPage;
    private bool popupRefreshing;
    private bool popupNeedsActivation;
    private Action? launcherAfterEntrance;

    private void EnsureChrome(LauncherPopup initial)
    {
        if (chrome is not null) return;
        chrome = new LauncherChrome(
            page => { if (!popupNeedsActivation) SelectLauncherPage(page); },
            () =>
            {
                if (launcherDock is null || popupNeedsActivation) return;
                expandedDesk = !expandedDesk;
                RefreshLauncherPlacement();
            },
            () => CloseCard(restoreEditor: true),
            mode => popup?.SelectAppearance(mode), initial.GetSettingsTitles(),
            section =>
            {
                if (popupNeedsActivation || accepting || popup is null) return;
                SelectLauncherPage(LauncherDestination.Preferences, focus: false);
                if (popupPage == LauncherDestination.Preferences) popup?.SelectSettings(section);
            });
        surface.Root.Children.Remove(ReviewSurface);
        chrome.Review.Children.Add(ReviewSurface);
        surface.Root.Children.Add(chrome.Root);
    }

    internal void UpdateThemeHint(AppearanceMode mode) => chrome?.Appearance(reviewDark, mode);

    private void BeginLauncherPopup(LauncherPopup next)
    {
        if (ReferenceEquals(popup, next))
            return;
        if (open || popup is not null)
            CloseCard(restoreEditor: false);
        popup = next;
        launcherCategory = "";
        popupPage = LauncherDestination.Suggestions;
        launcherDock = next.Anchor;
        popupNotice = "No suggestions in the current draft.";
        Text = "TypeOn Floating Popup";
        EnsureChrome(next);
    }

    public nint LauncherHandle => Handle;
    public bool HasLauncherPopup => popup is not null;
    public bool HasOpenReview => open;
    public bool OwnsLauncherFocus => popup is not null && NativeEditHost.IsReviewForeground(Handle);
    public LauncherDestination Destination => popupPage;

    public void ShowLauncherShell(LauncherPopup next, Action afterEntrance)
    {
        BeginLauncherPopup(next);
        popupNeedsActivation = true;
        launcherAfterEntrance = afterEntrance;
        ReviewSurface.Visibility = Visibility.Collapsed;
        PlaceLauncherPopup(next.Anchor);
        StylePopup();

        // Keep the editor active until its review has been captured.
        showWithoutActivating = true;
        try { Show(); }
        finally { showWithoutActivating = false; }
        const uint keepBoundsWithoutActivation = 0x0001 | 0x0002 | 0x0010;
        SetWindowPos(Handle, -1, 0, 0, 0, 0, keepBoundsWithoutActivation);
        FinishLauncherEntrance();
    }

    public bool DeferUntilLauncherEntranceEnds(Action action)
    {
        if (launcherAfterEntrance is null)
            return false;
        launcherAfterEntrance += action;
        return true;
    }

    private void FinishLauncherEntrance()
    {
        if (popup is not { } opening || launcherAfterEntrance is null)
            return;
        // Let WinUI present the shell without blocking on page initialization.
        surface.Root.DispatcherQueue.TryEnqueue(() =>
        {
            if (!ReferenceEquals(popup, opening))
                return;
            var afterEntrance = launcherAfterEntrance;
            launcherAfterEntrance = null;
            afterEntrance?.Invoke();
        });
    }

    public void ShowLauncherNotice(LauncherPopup expected, string notice)
    {
        if (!ReferenceEquals(popup, expected) || !popupNeedsActivation)
            return;
        popupNotice = notice;
        chrome?.Show(LauncherDestination.Suggestions, false, notice);
    }

    public void ShowLauncherPage(LauncherPopup next, LauncherDestination destination, string? notice)
    {
        if (!Visible || !ReferenceEquals(popup, next))
        {
            ShowLauncherShell(next, () => ShowLauncherPage(next, destination, notice));
            return;
        }
        if (DeferUntilLauncherEntranceEnds(() => ShowLauncherPage(next, destination, notice)))
            return;
        popupRefreshing = false;
        popupNotice = notice ?? "No suggestions in the current draft.";
        if (popupNeedsActivation)
            OpenLauncherPopup(destination);
        else
            SelectLauncherPage(popupPage, focus: false);
    }

    private void OpenLauncherPopup(LauncherDestination? destination = null)
    {
        bool wasOpening = popupNeedsActivation;
        popupNeedsActivation = false;
        if (!Visible)
        {
            // The native owner and XAML island already exist. Show both in
            // one operation, without another managed layout pass.
            ShowWindow(Handle, 5); // SW_SHOW
        }
        if (destination is { } page)
            SelectLauncherPage(page, focus: false);
        else if (wasOpening)
            StylePopup();
        if (!OwnsLauncherFocus)
            RaiseLauncherPopup();
        FocusPopupPage();
    }

    public void CloseLauncherPopup(LauncherPopup expected)
    {
        if (ReferenceEquals(popup, expected))
            CloseCard(restoreEditor: true);
    }

    public void CloseReviewFromWorkspace(bool restoreEditor, FocusedParagraph expected)
    {
        if (popup is not null)
        {
            CloseCard(restoreEditor: false, expected, preserveLauncher: true);
            popupRefreshing = false;
            popupNotice = "Return to the draft to check it again.";
        }
        else
            CloseCard(restoreEditor, expected);
    }

    private void EndLauncherPopup()
    {
        if (popup is not { } current)
            return;
        popup = null;
        chrome?.CloseMenu();
        popupRefreshing = false;
        popupNeedsActivation = false;
        launcherAfterEntrance = null;
        launcherDock = null;
        current.Closed();
    }

    public void SelectLauncherPage(LauncherDestination page, bool focus = true, bool navigate = true)
    {
        if (popup is not { } current || accepting)
            return;
        if (DeferUntilLauncherEntranceEnds(() => SelectLauncherPage(page, focus, navigate)))
            return;
        popupPage = page;
        ReviewSurface.Visibility = FloatingSurface.Display(open && page == LauncherDestination.Suggestions);
        StylePopup();
        if (navigate)
            current.Navigate(page, chrome!.Workspace);
        if (focus)
            FocusPopupPage();
    }

    private void FocusPopupPage()
    {
        if (popupPage == LauncherDestination.Suggestions && open)
            FocusReviewControl();
        else
            chrome?.FocusCurrent();
    }

    public void RaiseLauncherPopup()
    {
        if (popupNeedsActivation)
            return;
        const uint keepBounds = 0x0001 | 0x0002;
        SetWindowPos(Handle, -1, 0, 0, 0, 0, keepBounds);
        SetForegroundWindow(Handle);
    }

    internal void RefreshLauncherPlacement()
    {
        if (IsDisposed || popup is null || launcherDock is not { } anchor)
            return;
        PlaceLauncherPopup(anchor);
    }

    private (Rectangle Work, uint Dpi, bool Expanded, bool Contrast, Size Client) popupPlacement;

    private void PlaceLauncherPopup(Rectangle anchor)
    {
        var display = Screen.FromRectangle(anchor);
        var work = display.WorkingArea;
        if (!display.Bounds.Contains(Location))
            Location = work.Location;
        uint dpi = (uint)FloatingSurface.DisplayDpi(display, Handle);
        int Scale(int dip) => (int)((dip * dpi + 48) / 96);
        var bounds = FloatingPlacement.DockedPanel(work, Scale(expandedDesk ? 1080 : 585));
        if (popupPlacement == (work, dpi, expandedDesk, WorkspaceLayout.HighContrast, ClientSize) &&
            Bounds == bounds)
            return;
        bool canExpand = work.Width > Scale(585);
        bool labels = expandedDesk && bounds.Width >= Scale(968);
        Bounds = bounds;
        chrome!.Resize(expandedDesk, canExpand, labels);
        popupPlacement = (work, dpi, expandedDesk, WorkspaceLayout.HighContrast, ClientSize);
    }

    private void StylePopup()
    {
        if (chrome is null || popup is null) return;
        chrome.Appearance(reviewDark, popup.GetAppearance());
        chrome.Show(popupNeedsActivation && !open ? null : popupPage, open, popupNotice, popup.WritingDesk);
    }

}
