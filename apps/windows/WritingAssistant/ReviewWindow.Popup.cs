using System.Drawing;
using System.Windows.Forms;
using WritingAssistant.Badge;
using WritingAssistant.Focus;

namespace WritingAssistant;

internal sealed partial class ReviewWindow
{
    private readonly Panel popupSurface = new() { Visible = false };
    private readonly Panel popupBody = new() { Dock = DockStyle.Fill };
    private readonly Panel popupSuggestions = new() { Dock = DockStyle.Fill };
    private readonly Panel popupPageHost = new() { Dock = DockStyle.Fill };
    private readonly Panel popupHeader = new() { Dock = DockStyle.Top };
    private readonly FlowLayoutPanel popupRail = new()
    {
        Dock = DockStyle.Right, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true,
        AccessibleName = "TypeOn navigation",
    };
    private readonly Label popupTitle = CreateLabel("PopupTitle", "TypeOn");
    private readonly Label popupMark = CreateLabel("PopupMark", "\uE70F");
    private readonly Button popupWidth = CreateButton("PopupWidth", "\uE8A7");
    private bool expandedDesk;
    private readonly Button popupTheme = CreateButton("PopupTheme", "\uE706");
    private readonly Button popupClose = CreateButton("PopupClose", "×");
    private ContextMenuStrip? popupThemeMenu;
    private readonly Panel popupEmptyView = new() { Dock = DockStyle.Fill };
    private readonly Panel popupEmptyCard = new();
    private readonly Label popupEmptyTitle = CreateLabel("EmptySuggestionsTitle", "Suggestions");
    private readonly Label popupEmpty = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Panel popupRailDivider = new() { TabStop = false };
    private readonly ToolTip popupHints = new();
    private readonly Dictionary<LauncherDestination, Button> popupIcons = [];
    private LauncherPopup? popup;
    private LauncherDestination popupPage;
    private bool popupRefreshing;
    private bool popupNeedsActivation;
    private Action? launcherAfterEntrance;
    private Font? popupTitleFont;
    private Font? popupIconFont;

    private void InitializePopup()
    {
        Controls.Add(popupSurface);
        popupSurface.Controls.AddRange([popupBody, popupRail, popupHeader]);
        popupHeader.Controls.AddRange([popupMark, popupTitle, popupWidth, popupTheme, popupClose]);
        popupBody.Controls.AddRange([popupSuggestions, popupPageHost]);
        popupSuggestions.Controls.Add(popupEmptyView);
        popupEmptyView.Controls.AddRange([popupEmptyTitle, popupEmptyCard]);
        popupEmptyCard.Controls.Add(popupEmpty);
        popupEmptyTitle.Font = suggestionTitleFont;
        popupEmptyCard.Paint += (_, args) =>
        {
            if (popupEmptyCard.Width < 16 || popupEmptyCard.Height < 16)
                return;
            using var outline = RoundedRectangle(Rectangle.Inflate(popupEmptyCard.ClientRectangle, -1, -1),
                Math.Max(1, 9 * popupEmptyCard.DeviceDpi / 96));
            using var stroke = new Pen(InlineCardPalette.For(reviewDark).Border);
            args.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            args.Graphics.DrawPath(stroke, outline);
        };
        popupWidth.Click += (_, _) =>
        {
            if (launcherDock is null || popupNeedsActivation || revealingLauncher)
                return;
            expandedDesk = !expandedDesk;
            RefreshLauncherPlacement();
        };
        popupWidth.Paint += PaintHeaderButton;
        popupClose.AccessibleName = "Close TypeOn popup";
        popupTheme.AccessibleName = "Change theme";
        popupHints.SetToolTip(popupClose, popupClose.AccessibleName);
        popupClose.Click += (_, _) => CloseCard(restoreEditor: true);
        popupTheme.Click += (_, _) => ShowThemeMenu();
        popupTheme.Paint += PaintHeaderButton;
        popupClose.Paint += PaintHeaderButton;
        popupTitleFont = new Font(Font.FontFamily, 12, FontStyle.Bold);
        popupIconFont = new Font("Segoe MDL2 Assets", 13);
        popupTitle.Font = popupTitleFont;
        popupMark.Font = popupWidth.Font = popupTheme.Font = popupIconFont;
        popupHeader.Paint += (_, args) =>
        {
            using var line = new Pen(InlineCardPalette.For(reviewDark).Border);
            int y = popupHeader.ClientSize.Height - 1;
            args.Graphics.DrawLine(line, 0, y, popupHeader.ClientSize.Width, y);
        };
        popupRail.Paint += (_, args) =>
        {
            using var line = new Pen(InlineCardPalette.For(reviewDark).Border);
            args.Graphics.DrawLine(line, 0, 0, 0, popupRail.ClientSize.Height);
        };

        Add(LauncherDestination.Proofread, "Proofread", '\uE70F');
        Add(LauncherDestination.Suggestions, "Suggestions", '\uE9D5');
        Add(LauncherDestination.Chat, "Chat", '\uE8BD');
        Add(LauncherDestination.WritingTools, "Writing tools", '\uE8A5');
        popupRail.Controls.Add(popupRailDivider);
        Add(LauncherDestination.Preferences, "Preferences", '\uE713');
        Add(LauncherDestination.Privacy, "Privacy and apps", '\uE72E');
        Add(LauncherDestination.Connections, "Connections", '\uE71B');
        Add(LauncherDestination.GetStarted, "Get started", '\uE82D');

        void Add(LauncherDestination page, string label, char glyph)
        {
            var button = CreateButton($"Open{page}", glyph.ToString());
            button.AutoSize = false;
            button.Font = popupIconFont;
            button.AccessibleName = label;
            button.Click += (_, _) =>
            {
                if (!popupNeedsActivation)
                    SelectLauncherPage(page);
            };
            popupHints.SetToolTip(button, label);
            popupIcons.Add(page, button);
            popupRail.Controls.Add(button);
        }
    }

    private void PaintHeaderButton(object? sender, PaintEventArgs args)
    {
        if (SystemInformation.HighContrast || sender is not Button { Width: >= 16, Height: >= 16 } button)
            return;
        var bounds = Rectangle.Inflate(button.ClientRectangle, -1, -1);
        int radius = Math.Max(1, Math.Min(bounds.Height / 2, 7 * button.DeviceDpi / 96));
        args.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var outline = RoundedRectangle(bounds, radius);
        using var line = new Pen(InlineCardPalette.For(reviewDark).Border);
        args.Graphics.DrawPath(line, outline);
    }

    internal void UpdateThemeHint(AppearanceMode mode)
    {
        string hint = $"Current theme: {mode}";
        if (popupTheme.AccessibleDescription == hint)
            return;
        popupTheme.AccessibleDescription = hint;
        popupHints.SetToolTip(popupTheme, popupTheme.AccessibleDescription);
    }

    private void ShowThemeMenu()
    {
        if (popup is not { } current || popupNeedsActivation)
            return;
        var menu = popupThemeMenu ??= CreateThemeMenu();
        var colors = InlineCardPalette.For(reviewDark);
        menu.Renderer = SystemInformation.HighContrast ? new ToolStripSystemRenderer() :
            new ToolStripProfessionalRenderer(new ThemeMenuColors(colors)) { RoundedEdges = false };
        menu.BackColor = colors.Surface;
        AppearanceMode selected = current.GetAppearance();
        foreach (ToolStripMenuItem item in menu.Items)
        {
            item.ForeColor = colors.Ink;
            item.Checked = Equals(item.Tag, selected);
        }
        menu.Show(popupTheme, new Point(popupTheme.Width, popupTheme.Height), ToolStripDropDownDirection.BelowLeft);
    }

    private ContextMenuStrip CreateThemeMenu()
    {
        var menu = new ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = true, AccessibleName = "Theme" };
        foreach (AppearanceMode mode in Enum.GetValues<AppearanceMode>())
        {
            var item = new ToolStripMenuItem(mode.ToString()) { Tag = mode };
            item.Click += (_, _) => popup?.SelectAppearance(mode);
            menu.Items.Add(item);
        }
        return menu;
    }

    private sealed class ThemeMenuColors(InlineCardPalette colors) : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => colors.Surface;
        public override Color ImageMarginGradientBegin => colors.Surface;
        public override Color ImageMarginGradientMiddle => colors.Surface;
        public override Color ImageMarginGradientEnd => colors.Surface;
        public override Color MenuBorder => colors.Border;
        public override Color MenuItemBorder => colors.Border;
        public override Color MenuItemSelected => colors.Hover;
        public override Color CheckBackground => colors.Selected;
        public override Color CheckSelectedBackground => colors.Selected;
    }

    private void BeginLauncherPopup(LauncherPopup next)
    {
        if (ReferenceEquals(popup, next))
            return;
        if (open || popup is not null)
            CloseCard(restoreEditor: false);
        popup = next;
        launcherCategory = "";
        UpdateThemeHint(next.GetAppearance());
        popupPage = LauncherDestination.Suggestions;
        launcherDock = next.Anchor;
        popupEmpty.Text = "No suggestions in the current draft.";
        Text = "TypeOn Floating Popup";
        popupSurface.Visible = true;
    }

    public nint LauncherHandle => Handle;
    public bool HasLauncherPopup => popup is not null;
    public bool OwnsLauncherFocus => popup is not null && FloatingLauncher.IsForeground(Handle);
    public LauncherDestination Destination => popupPage;

    public void ShowLauncherShell(LauncherPopup next, Action afterEntrance)
    {
        BeginLauncherPopup(next);
        popupTitle.Text = "TypeOn";
        popupNeedsActivation = true;
        launcherAfterEntrance = afterEntrance;
        ReviewSurface.Visible = popupPageHost.Visible = popupEmptyView.Visible = false;
        popupSuggestions.Visible = true;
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
        popupEmpty.Text = notice;
        popupEmptyView.Visible = true;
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
        popupEmpty.Text = notice ?? "No suggestions in the current draft.";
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
            popupEmpty.Text = "Return to the draft to check it again.";
        }
        else
            CloseCard(restoreEditor, expected);
    }

    private void EndLauncherPopup()
    {
        if (popup is not { } current)
            return;
        popup = null;
        popupThemeMenu?.Close();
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
        popupTitle.Text = "TypeOn   /   " + popupIcons[page].AccessibleName;
        foreach (var (destination, button) in popupIcons)
            button.AccessibleDescription = page == destination ? "Current page" : null;
        bool suggestionsPage = page == LauncherDestination.Suggestions;
        popupSuggestions.Visible = suggestionsPage;
        ReviewSurface.Visible = open && suggestionsPage;
        popupEmptyView.Visible = !open && suggestionsPage;
        popupPageHost.Visible = !suggestionsPage;
        StylePopup();
        if (navigate)
            current.Navigate(page, suggestionsPage ? 0 : popupPageHost.Handle);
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
            popupIcons[popupPage].Focus();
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
            FitContents(Math.Max(1, ClientSize.Width - popupRail.Width), Math.Max(96, GetDpiForWindow(Handle)));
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
        popupWidth.Visible = work.Width > Scale(585);
        popupWidth.AutoSize = false;
        popupWidth.Text = expandedDesk ? "\uE92E" : "\uE8A7";
        popupWidth.AccessibleName = expandedDesk ? "Use compact view" : "Expand workspace";
        popupHints.SetToolTip(popupWidth, popupWidth.AccessibleName);
        Bounds = bounds;
        popupSurface.Bounds = ClientRectangle;
        popupHeader.Height = Scale(42);
        popupRail.Width = Scale(54);
        popupRail.Padding = new Padding(Scale(8), Scale(8), 0, Scale(6));
        popupEmptyTitle.Location = new Point(Scale(24), Scale(20));
        popupEmptyCard.SetBounds(Scale(24), Scale(61), Math.Max(1, ClientSize.Width - popupRail.Width - Scale(48)), Scale(64));
        popupEmptyCard.Padding = new Padding(Scale(16), Scale(8), Scale(16), Scale(8));
        ClearSuggestionRounding(popupEmptyCard);
        if (!SystemInformation.HighContrast && popupEmptyCard.Width > Scale(24))
        {
            using var outline = RoundedRectangle(popupEmptyCard.ClientRectangle, Scale(10));
            popupEmptyCard.Region = new Region(outline);
        }
        popupMark.Location = new Point(Scale(15), Scale(10));
        popupTitle.Location = new Point(Scale(41), Scale(10));
        popupClose.AutoSize = false;
        popupClose.SetBounds(ClientSize.Width - Scale(41), Scale(6), Scale(31), Scale(29));
        popupTheme.AutoSize = false;
        popupTheme.SetBounds(popupClose.Left - Scale(37), popupClose.Top, popupClose.Width, popupClose.Height);
        popupWidth.SetBounds(popupTheme.Left - Scale(37), popupTheme.Top, popupTheme.Width, popupTheme.Height);
        popupTitle.AutoSize = false;
        popupTitle.AutoEllipsis = true;
        int firstControl = work.Width > Scale(585) ? popupWidth.Left : popupTheme.Left;
        popupTitle.Size = new Size(Math.Max(1, firstControl - popupTitle.Left - Scale(6)), Scale(24));
        popupRailDivider.Size = new Size(Scale(30), Scale(1));
        popupRailDivider.Margin = new Padding(Scale(3), Scale(2), 0, Scale(8));
        foreach (Button icon in popupIcons.Values)
        {
            icon.Size = new Size(Scale(37), Scale(37));
            icon.Margin = new Padding(0, 0, 0, Scale(6));
        }
        UpdatePopupShapes();
        popupPlacement = (work, dpi, expandedDesk, SystemInformation.HighContrast, ClientSize);
    }

    private void UpdatePopupShapes()
    {
        // Replacing a region forces a native repaint. The button sizes only
        // change during placement, and high contrast uses square corners.
        SetRoundedAction(popupWidth);
        SetRoundedAction(popupClose);
        SetRoundedAction(popupTheme);
        foreach (var icon in popupIcons.Values)
            SetRoundedAction(icon);
    }

    private void StylePopup()
    {
        var colors = InlineCardPalette.For(reviewDark);
        popupSurface.BackColor = popupHeader.BackColor = popupBody.BackColor = popupEmptyCard.BackColor = popupEmpty.BackColor = colors.Surface;
        popupEmptyView.BackColor = colors.Canvas;
        popupRail.BackColor = reviewDark ? colors.Inset : colors.Surface;
        popupRailDivider.BackColor = colors.Border;
        popupPageHost.BackColor = colors.Canvas;
        popupTitle.ForeColor = popupMark.ForeColor = popupEmptyTitle.ForeColor = colors.Ink;
        popupEmpty.ForeColor = colors.Muted;
        StyleInlineButton(popupClose, primary: false, outline: false, colors);
        StyleInlineButton(popupWidth, primary: false, outline: false, colors);
        StyleInlineButton(popupTheme, primary: false, outline: false, colors);
        foreach (var (page, icon) in popupIcons)
        {
            bool selected = !popupNeedsActivation && page == popupPage;
            StyleInlineButton(icon, primary: selected, outline: false, colors);
            if (!selected)
                icon.BackColor = popupRail.BackColor;
        }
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
