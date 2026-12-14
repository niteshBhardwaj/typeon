using System.Drawing;
using System.Windows.Forms;
using WritingAssistant.Badge;
using WritingAssistant.Focus;

namespace WritingAssistant;

internal sealed partial class ReviewWindow
{
    // Keep a native host for ownership, DPI and the no-activate editor
    // contract. Only the primary STA creates the WinUI navigation island.
    private readonly Panel popupSurface = new() { Visible = false };
    private readonly Panel popupSuggestions = new();
    private readonly Panel popupPageHost = new() { Dock = DockStyle.Fill };
    private LauncherChrome? chrome;
    private Microsoft.UI.Xaml.Hosting.DesktopWindowXamlSource? shellIsland;
    private string popupNotice = "";
    private bool expandedDesk;
    private LauncherPopup? popup;
    private LauncherDestination popupPage;
    private bool popupRefreshing;
    private bool popupNeedsActivation;
    private Action? launcherAfterEntrance;

    private void InitializePopup()
    {
        Controls.Add(popupSurface);
        popupSurface.Controls.AddRange([popupSuggestions, popupPageHost]);
    }

    private void EnsureChrome(LauncherPopup initial)
    {
        if (chrome is not null) return;
        chrome = new LauncherChrome(
            page => { if (!popupNeedsActivation) SelectLauncherPage(page); },
            () =>
            {
                if (launcherDock is null || popupNeedsActivation || revealingLauncher) return;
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
        shellIsland = new();
        // Create parents first. A child created under the WinForms parking
        // window is not a valid XAML island host on a cold tray launch.
        _ = popupSurface.Handle;
        shellIsland.Initialize(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(popupPageHost.Handle));
        shellIsland.Content = chrome.Root;
        popupPageHost.SizeChanged += (_, _) => SizeChrome();
        SizeChrome();
        shellIsland.SiteBridge.Show();
    }

    private void SizeChrome()
    {
        if (shellIsland is not null && popupPageHost is { Width: > 0, Height: > 0 })
            shellIsland.SiteBridge.MoveAndResize(new Windows.Graphics.RectInt32(0, 0, popupPageHost.Width, popupPageHost.Height));
    }

    internal void UpdateThemeHint(AppearanceMode mode) => chrome?.Appearance(reviewDark, mode);

    private void DisposeChrome()
    {
        if (shellIsland is null) return;
        shellIsland.Content = null;
        shellIsland.Dispose();
        shellIsland = null;
        chrome = null;
    }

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
        popupSurface.Visible = true;
        EnsureChrome(next);
        UpdateThemeHint(next.GetAppearance());
    }

    public nint LauncherHandle => Handle;
    public bool HasLauncherPopup => popup is not null;
    public bool OwnsLauncherFocus => popup is not null && NativeEditHost.IsReviewForeground(Handle);
    public LauncherDestination Destination => popupPage;

    public void ShowLauncherShell(LauncherPopup next, Action afterEntrance)
    {
        BeginLauncherPopup(next);
        popupNeedsActivation = true;
        launcherAfterEntrance = afterEntrance;
        ReviewSurface.Visible = popupSuggestions.Visible = false;
        PlaceLauncherPopup(next.Anchor);
        StylePopup();

        bool animate = systemSettings.AnimationsEnabled && !SystemInformation.HighContrast;
        if (animate)
        {
            revealingLauncher = true;
            SetLauncherEntrance(0);
        }
        // Keep the editor active until the animation ends and its review can be captured.
        showWithoutActivating = true;
        try { Show(); }
        finally { showWithoutActivating = false; }
        const uint keepBoundsWithoutActivation = 0x0001 | 0x0002 | 0x0010;
        SetWindowPos(Handle, -1, 0, 0, 0, 0, keepBoundsWithoutActivation);
        if (animate && revealingLauncher)
            StartCardEntrance();
        else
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
        StopCardEntrance();
        if (popup is not { } opening || launcherAfterEntrance is null)
            return;
        // Paint the completed shell before scheduling page initialization on the UI thread.
        RedrawWindow(Handle, 0, 0, 0x0001 | 0x0080 | 0x0100);
        BeginInvoke(() =>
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
        // Reuse the prepared native list on a warm open, as for inline cards.
        // The first show and page transitions still initialize via WinForms.
        if (open && !Visible && !wasOpening && DocumentOccurrences.IsHandleCreated)
        {
            // Showing the form changes effective visibility for each child.
            // Measure the nested flows once after all children have appeared.
            ReviewSurface.SuspendLayout();
            Preview.SuspendLayout();
            try { ShowWindow(Handle, 5); } // SW_SHOW
            finally
            {
                Preview.ResumeLayout();
                ReviewSurface.ResumeLayout();
            }
        }
        if (!Visible)
            Show();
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
        popupSurface.Visible = false;
        launcherDock = null;
        // Prepare selects the next layout. Avoid reparenting every child
        // control twice between consecutive launcher reviews.
        current.Closed();
    }

    public void SelectLauncherPage(LauncherDestination page, bool focus = true, bool navigate = true)
    {
        if (popup is not { } current || accepting)
            return;
        if (DeferUntilLauncherEntranceEnds(() => SelectLauncherPage(page, focus, navigate)))
            return;
        popupPage = page;
        popupSuggestions.Visible = ReviewSurface.Visible = open && page == LauncherDestination.Suggestions;
        StylePopup();
        if (navigate)
            current.Navigate(page, chrome!.Workspace);
        if (focus)
            FocusPopupPage();
    }

    private void FocusPopupPage()
    {
        if (popupPage == LauncherDestination.Suggestions && open && DocumentOccurrences.Visible)
        {
            if (!DocumentOccurrences.Focused)
                DocumentOccurrences.Focus();
        }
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
        if (open)
            FitContents(Math.Max(1, popupSuggestions.Width), Math.Max(96, GetDpiForWindow(Handle)));
    }

    private (Rectangle Work, uint Dpi, bool Expanded, bool Contrast, Size Client) popupPlacement;

    private void PlaceLauncherPopup(Rectangle anchor)
    {
        var display = Screen.FromRectangle(anchor);
        var work = display.WorkingArea;
        if (!display.Bounds.Contains(Location))
            Location = work.Location;
        uint dpi = Math.Max(96, GetDpiForWindow(Handle));
        int Scale(int dip) => (int)((dip * dpi + 48) / 96);
        var bounds = FloatingPlacement.DockedPanel(work, Scale(expandedDesk ? 1080 : 585));
        if (popupPlacement == (work, dpi, expandedDesk, SystemInformation.HighContrast, ClientSize) &&
            Bounds == bounds && popupSurface.Bounds == ClientRectangle)
            return;
        bool canExpand = work.Width > Scale(585);
        bool labels = expandedDesk && bounds.Width >= Scale(968);
        Bounds = bounds;
        popupSurface.Bounds = ClientRectangle;
        int left = Scale(labels ? LauncherChrome.ExpandedWidth : LauncherChrome.CompactWidth);
        int top = Scale(LauncherChrome.HeaderHeight);
        popupSuggestions.SetBounds(left, top, Math.Max(1, ClientSize.Width - left), Math.Max(1, ClientSize.Height - top));
        chrome!.Resize(expandedDesk, canExpand, labels);
        SizeChrome();
        popupPlacement = (work, dpi, expandedDesk, SystemInformation.HighContrast, ClientSize);
    }

    private void StylePopup()
    {
        var colors = InlineCardPalette.For(reviewDark);
        popupSurface.BackColor = popupSuggestions.BackColor = colors.Surface;
        popupPageHost.BackColor = colors.Canvas;
        if (chrome is null || popup is null) return;
        chrome.Appearance(reviewDark, popup.GetAppearance());
        chrome.Show(popupNeedsActivation && !open ? null : popupPage, open, popupNotice);
    }

    private static void SetRoundedAction(Button button)
    {
        var previous = button.Region;
        if (!SystemInformation.HighContrast && button.Width > 16 && button.Height > 16)
        {
            using var outline = RoundedRectangle(button.ClientRectangle, Math.Min(button.Height / 2, 8 * button.DeviceDpi / 96));
            button.Region = new Region(outline);
        }
        else
            button.Region = null;
        previous?.Dispose();
    }
}
