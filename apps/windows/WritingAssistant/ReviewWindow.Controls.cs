using System.Drawing;
using System.Windows.Forms;
using System.Windows.Forms.Automation;
using WritingAssistant.Engine;

namespace WritingAssistant;

internal sealed partial class ReviewWindow : Form
{
    private readonly FlowLayoutPanel ReviewSurface = new()
    {
        Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown, WrapContents = false,
        AccessibleName = "Suggestion review", TabStop = false,
    };
    private readonly ComboBox Occurrences = CreateCombo("Occurrences", "Suggestion");
    private readonly ListBox DocumentOccurrences = new()
    {
        Name = "DocumentOccurrences", AccessibleName = "Document suggestions", IntegralHeight = false,
        HorizontalScrollbar = true, Visible = false,
    };
    private readonly Label DocumentScope = CreateLabel("DocumentScope");
    private readonly FlowLayoutPanel DocumentFilterGroup = VerticalGroup();
    private readonly Label DocumentFilterLabel = CreateLabel("DocumentFilterLabel", "Filter by category");
    private readonly ComboBox DocumentFilter = CreateCombo("DocumentFilter", "Filter suggestions by category");
    private readonly ComboBox Alternatives = CreateCombo("Alternatives", "Replacement");
    private readonly Label CategoryLabel = CreateLabel("CategoryLabel");
    private readonly Label Change = CreateLabel("Change");
    private readonly FlowLayoutPanel Preview = VerticalGroup();
    private readonly FlowLayoutPanel ExtraActions = VerticalGroup();
    private readonly Label Explanation = CreateLabel("Explanation");
    private readonly Label ToneDetails = CreateLabel("ToneDetails");
    private readonly Label ImpactDetails = CreateLabel("ImpactDetails");
    private readonly Label ReviewStatus = CreateLabel("ReviewStatus");
    private readonly Button Primary = CreateButton("Primary", "Accept");
    private readonly Button AcceptAll = CreateButton("AcceptAll", "Accept all");
    private readonly Button Dismiss = CreateButton("Dismiss", "Dismiss");
    private readonly Button DismissAll = CreateButton("DismissAll", "Dismiss all");
    private readonly Button UndoDismissAll = CreateButton("UndoDismissAll", "Undo dismiss");
    private readonly Button MoreActions = CreateButton("MoreActions", "More actions");
    private readonly Button ExplainFix = CreateButton("ExplainFix", "Explain this fix");
    private readonly Button Improve = CreateButton("ImproveWriting", "Improve writing");
    private readonly Button ReviewDocument = CreateButton("ReviewDocument", "Review document");
    private readonly Button JumpToText = CreateButton("JumpToText", "Go to text");
    private readonly Button AddWord = CreateButton("AddWord", "Add to personal dictionary");
    private readonly Button Rewrite = CreateButton("Rewrite", "Rewrite paragraph…");
    private readonly Button Chat = CreateButton("Chat", "Open chat…");
    private readonly Button Pause = CreateButton("Pause", "Pause for one hour");
    private readonly Button ExcludeApp = CreateButton("ExcludeApp", "Exclude this app");
    private readonly Label occurrencesLabel = CreateLabel("SuggestionLabel", "Suggestion");
    private readonly Label alternativesLabel = CreateLabel("ReplacementLabel", "Replacement");
    private readonly Label keyboardHint = CreateLabel("KeyboardHint");
    private Font? headingFont;
    private Font? previewFont;
    private FormBorderStyle reviewBorderStyle;
    private (int Width, uint Dpi, bool Launcher) fitted;
    private bool explanationExpanded;

    protected override bool ShowWithoutActivation => showWithoutActivating || pointerInline;

    private void InitializeControls(bool taskbarForQa)
    {
        Text = "TypeOn Review";
        // Keep a selectable caption in desktop QA. The normal card is a clean, borderless surface.
        FormBorderStyle = reviewBorderStyle = taskbarForQa ? FormBorderStyle.FixedSingle : FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = taskbarForQa;
        TopMost = true;
        MinimizeBox = MaximizeBox = false;
        Font = SystemFonts.MessageBoxFont!;
        ReviewSurface.Paint += PaintReviewSurface;
        Controls.Add(ReviewSurface);
        InitializeInlineControls();
        var actions = suggestionActions = ButtonRow(Primary, AcceptAll, Dismiss, MoreActions);
        actions.AccessibleName = "Suggestion actions";
        var writing = ButtonRow(Rewrite, Chat);
        var settings = ButtonRow(Pause, ExcludeApp);
        DocumentFilterGroup.AccessibleName = "Suggestion filter";
        DocumentFilterGroup.Controls.AddRange([DocumentFilterLabel, DocumentFilter]);
        DocumentFilterGroup.Visible = false;
        Preview.Controls.AddRange([popupOriginalLabel, popupOriginal, popupReplacementLabel, Change]);
        InitializeSuggestionLayout();
        popupOriginalLabel.Visible = popupOriginal.Visible = popupReplacementLabel.Visible = false;
        ExtraActions.Controls.AddRange([JumpToText, ReviewDocument, DismissAll, AddWord, writing, settings]);
        ReviewSurface.Controls.AddRange([occurrencesLabel, DocumentScope, DocumentFilterGroup, DocumentOccurrences, Occurrences, CategoryLabel, Preview,
            alternativesLabel, Alternatives, ReviewStatus, UndoDismissAll, actions, Improve, ExplainFix,
            Explanation, ToneDetails, ImpactDetails, ExtraActions, keyboardHint]);
        DocumentFilterGroup.TabIndex = 0;
        Occurrences.TabIndex = DocumentOccurrences.TabIndex = 1;
        Alternatives.TabIndex = 2;
        UndoDismissAll.TabIndex = 3;
        actions.TabIndex = 4;
        Improve.TabIndex = 5;
        ExplainFix.TabIndex = 6;
        ExtraActions.TabIndex = 7;
        JumpToText.TabIndex = ReviewDocument.TabIndex = 2;
        DismissAll.TabIndex = 3;
        AddWord.TabIndex = 4;
        writing.TabIndex = 5;
        settings.TabIndex = 6;
        Occurrences.SelectedIndexChanged += (_, _) => SelectSuggestion();
        DocumentOccurrences.SelectedIndexChanged += (_, _) => SelectSuggestion();
        DocumentOccurrences.DrawItem += DrawLauncherSuggestion;
        DocumentFilter.Items.AddRange(Enum.GetValues<DocumentSuggestionFilter>()
            .Select(filter => filter == DocumentSuggestionFilter.All ? "All suggestions" : filter.ToString()).ToArray());
        DocumentFilter.SelectedIndexChanged += (_, _) => ChangeDocumentFilter();
        Alternatives.SelectedIndexChanged += (_, _) => SelectReplacement();
        Alternatives.DropDown += (_, _) => trace?.Invoke("ReviewAlternativesOpened");
        Alternatives.DropDownClosed += (_, _) => trace?.Invoke("ReviewAlternativesClosed");
        Primary.Click += (_, _) => AcceptReview();
        AcceptAll.Click += (_, _) => AcceptDocumentSuggestions();
        Dismiss.Click += (_, _) => DismissReview();
        DismissAll.Click += (_, _) => DismissDocumentSuggestions(visibleDocumentSuggestions, allVisible: true);
        UndoDismissAll.Click += (_, _) => UndoDocumentDismissAll();
        MoreActions.Click += (_, _) => SetExtraActions(!ExtraActions.Visible);
        ExplainFix.Click += (_, _) => ToggleExplanation();
        Improve.Click += (_, _) => OpenDraftTool(improve);
        ReviewDocument.Click += (_, _) => OpenDraftTool(reviewDocument);
        JumpToText.Click += (_, _) => RevealDocumentSuggestion();
        AddWord.Click += (_, _) => AddToDictionary();
        Rewrite.Click += (_, _) => OpenDraftTool(rewrite);
        Chat.Click += (_, _) => OpenDraftTool(chat);
        Pause.Click += (_, _) => PauseReview();
        ExcludeApp.Click += (_, _) => ExcludeCurrentApp();
        Improve.AccessibleDescription = "Preview improvements to the selection or current paragraph.";
        UndoDismissAll.AccessibleDescription = "Restore the suggestions from the last Dismiss all action.";
        foreach (Control control in new Control[] { Occurrences, DocumentOccurrences, DocumentFilter, Alternatives, Primary, AcceptAll,
            Dismiss, DismissAll, UndoDismissAll, MoreActions,
            JumpToText, ReviewDocument, ExplainFix, Improve, AddWord, Rewrite, Chat, Pause, ExcludeApp })
            control.GotFocus += (_, _) => trace?.Invoke($"ReviewFocus{control.Name}");
        ReviewStatus.TextChanged += (_, _) => ReviewStatus.Visible = ReviewStatus.Text.Length > 0;
        ReviewStatus.Visible = false;
        InitializePopup();
        // Launcher controls run on the WinUI dispatcher. Unlike the separate
        // WinForms review thread it doesn't preprocess dialog keys for us.
        KeyPreview = true;
        KeyDown += (_, args) =>
        {
            if (popup is null || !ContainsFocus)
                return;
            if (OpenReviewList(args.KeyData))
                args.SuppressKeyPress = true;
            else if (args.KeyData == Keys.Escape)
            {
                HandleReviewEscape();
                args.SuppressKeyPress = true;
            }
            else if (args.KeyData is Keys.Tab or (Keys.Shift | Keys.Tab))
            {
                args.SuppressKeyPress = ProcessDialogKey(args.KeyData);
            }
            else if (args.KeyData == Keys.Enter && ActiveControl is Button { Enabled: true } button)
            {
                args.SuppressKeyPress = true;
                button.PerformClick();
            }
        };
        SetExtraActions(false);
        SetExplanationExpanded(false);
        ApplyPalette();
    }

    private void ToggleExplanation()
    {
        if (!open || accepting || targetChanged || !currentRequest() || string.IsNullOrWhiteSpace(Explanation.Text))
            return;

        SetExplanationExpanded(!explanationExpanded);
        trace?.Invoke(explanationExpanded ? "ReviewExplanationOpened" : "ReviewExplanationClosed");
        if (explanationExpanded)
        {
            ReviewSurface.ScrollControlIntoView(Explanation);
            AnnounceExplanation();
        }
    }

    private void SetExplanationExpanded(bool expanded)
    {
        explanationExpanded = Explanation.Visible = expanded;
        ExplainFix.AccessibleName = expanded ? "Hide explanation" : "Explain this fix";
        ExplainFix.Text = launcherDock is not null ? "ⓘ" : ExplainFix.AccessibleName;
        ExplainFix.AccessibleDescription = expanded ? "Hide the reason for the selected correction." : "Show the reason for the selected correction.";
    }

    private void AnnounceExplanation() => Explanation.AccessibilityObject.RaiseAutomationNotification(
        AutomationNotificationKind.Other, AutomationNotificationProcessing.MostRecent, Explanation.Text);

    private void SetExtraActions(bool expanded)
    {
        ExtraActions.Visible = expanded;
        MoreActions.AccessibleName = expanded ? "Fewer actions" : "More actions";
        MoreActions.Text = launcherDock is not null ? "⋯" : MoreActions.AccessibleName;
        if (expanded)
            ReviewSurface.ScrollControlIntoView(ExtraActions);
    }

    private bool reviewDark;

    public void SetTheme(bool dark)
    {
        reviewDark = dark;
        ApplyPalette();
        if (inline)
            ApplyInlinePalette();
        Invalidate(true);
    }

    private void ApplyPalette()
    {
        bool contrast = SystemInformation.HighContrast;
        var colors = InlineCardPalette.For(reviewDark);
        BackColor = ReviewSurface.BackColor = colors.Surface;
        ForeColor = ReviewSurface.ForeColor = Preview.ForeColor = colors.Ink;
        foreach (Control selector in new Control[] { Occurrences, DocumentOccurrences, DocumentFilter, Alternatives })
        {
            selector.BackColor = colors.Inset;
            selector.ForeColor = colors.Ink;
        }
        foreach (Button button in new[] { Primary, AcceptAll, Dismiss, DismissAll, UndoDismissAll, MoreActions, ExplainFix, Improve,
            JumpToText, ReviewDocument, AddWord, Rewrite, Chat, Pause, ExcludeApp })
        {
            button.BackColor = colors.Surface;
            button.ForeColor = colors.Ink;
            button.FlatStyle = contrast ? FlatStyle.System : FlatStyle.Flat;
            button.UseVisualStyleBackColor = contrast;
            if (!contrast)
            {
                button.FlatAppearance.BorderColor = colors.Border;
                button.FlatAppearance.BorderSize = 1;
                button.FlatAppearance.MouseOverBackColor = colors.Hover;
                button.FlatAppearance.MouseDownBackColor = colors.Selected;
            }
        }
        foreach (Label label in new[] { occurrencesLabel, DocumentScope, DocumentFilterLabel, alternativesLabel, Change,
            Explanation, ToneDetails, ImpactDetails, ReviewStatus, keyboardHint })
            label.ForeColor = colors.Muted;
        if (revealingLauncher)
            FinishLauncherEntrance();
        else
            StopCardEntrance();
        CategoryLabel.ForeColor = colors.Suggestion;
        Change.ForeColor = colors.Ink;
        Primary.UseVisualStyleBackColor = contrast;
        Primary.FlatStyle = contrast ? FlatStyle.System : FlatStyle.Flat;
        if (!contrast)
        {
            Primary.BackColor = colors.Accent;
            Primary.ForeColor = colors.OnAccent;
            Primary.FlatAppearance.BorderSize = 0;
            Primary.FlatAppearance.MouseOverBackColor = colors.AccentHover;
            Primary.FlatAppearance.MouseDownBackColor = colors.AccentHover;
        }
        popupOriginalLabel.ForeColor = popupOriginal.ForeColor = popupReplacementLabel.ForeColor = colors.Muted;
        UpdateSuggestionListTheme();
        ApplySuggestionPalette(colors);
        StylePopup();
    }

    private void PaintReviewSurface(object? sender, PaintEventArgs args)
    {
        if (launcherLayout || SystemInformation.HighContrast)
            return;
        args.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var bounds = new Rectangle(0, 0, ReviewSurface.ClientSize.Width - 1, ReviewSurface.ClientSize.Height - 1);
        using var pen = new Pen(InlineCardPalette.For(reviewDark).Border);
        using var path = RoundedRectangle(bounds, 14);
        args.Graphics.DrawPath(pen, path);
    }

    private static System.Drawing.Drawing2D.GraphicsPath RoundedRectangle(Rectangle bounds, int radius)
    {
        int diameter = radius * 2;
        var path = new System.Drawing.Drawing2D.GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Y, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    protected override void OnSystemColorsChanged(EventArgs e)
    {
        base.OnSystemColorsChanged(e);
        ApplyPalette();
        popupPlacement = default;
        if (launcherDock is not null)
            RefreshLauncherPlacement();
        if (inline)
            ApplyInlinePalette();
    }

    private void FitContents(int width, uint dpi)
    {
        bool docked = launcherDock is not null;
        if (fitted == (width, dpi, docked))
            return;
        fitted = (width, dpi, docked);
        int Scale(int dip) => (int)((dip * dpi + 48) / 96);
        if (docked)
        {
            FitSuggestionContents(width, dpi);
            return;
        }
        int margin = Scale(18);
        ReviewSurface.Padding = new Padding(margin, Scale(12), margin, Scale(10));
        int contentWidth = Math.Max(80, width - margin * 2 - Scale(22));
        foreach (Control control in ReviewSurface.Controls)
        {
            control.Margin = new Padding(0, 0, 0, Scale(control is ComboBox or FlowLayoutPanel ? 9 : 6));
            if (control is ComboBox)
                control.Width = contentWidth;
            else if (control is ListBox)
            {
                control.Size = new Size(contentWidth, Scale(115));
            }
            else if (control is Label)
                control.MaximumSize = new Size(contentWidth, 0);
            else if (control is FlowLayoutPanel row)
                row.MaximumSize = new Size(contentWidth, 0);
        }
        foreach (var row in ExtraActions.Controls.OfType<FlowLayoutPanel>())
            row.MaximumSize = new Size(contentWidth, 0);
        DocumentFilterLabel.Margin = new Padding(0, 0, 0, Scale(4));
        DocumentFilterLabel.MaximumSize = new Size(contentWidth, 0);
        DocumentFilter.Margin = Padding.Empty;
        DocumentFilter.Width = contentWidth;
        int inset = Scale(10);
        Preview.Padding = new Padding(inset);
        Preview.MinimumSize = new Size(contentWidth, 0);
        Change.Margin = Padding.Empty;
        popupOriginal.MaximumSize = Change.MaximumSize = new Size(Math.Max(40, contentWidth - 2 * inset), 0);
        foreach (Button button in new[] { Primary, AcceptAll, Dismiss, DismissAll, UndoDismissAll, MoreActions, ExplainFix, Improve,
            JumpToText, ReviewDocument, AddWord, Rewrite, Chat, Pause, ExcludeApp })
            button.Padding = new Padding(Scale(4), Scale(2), Scale(4), Scale(2));
        if (headingFont is null)
        {
            headingFont = new Font(Font.FontFamily, 10.5F, FontStyle.Bold);
            occurrencesLabel.Font = headingFont;
        }
        if (previewFont is null)
            previewFont = new Font(Font.FontFamily, 13F, FontStyle.Bold);
        Change.Font = previewFont;
    }

    protected override bool ProcessCmdKey(ref Message message, Keys keyData)
    {
        if (keyData == Keys.Escape && (popup is not null || open))
            return HandleReviewEscape();
        if (!open)
            return base.ProcessCmdKey(ref message, keyData);
        if (OpenReviewList(keyData))
            return true;
        if (keyData == (Keys.Alt | Keys.D) && dismissAndContinue is not null)
        {
            if ((message.LParam.ToInt64() & (1L << 30)) == 0)
                DismissAndContinue();
            return true;
        }
        if (ProcessInlineKey(keyData))
            return true;
        return base.ProcessCmdKey(ref message, keyData);
    }

    private bool OpenReviewList(Keys keyData)
    {
        if (!open || accepting || keyData != (Keys.Alt | Keys.Down) ||
            ActiveControl is not ComboBox { Enabled: true, Visible: true } combo ||
            (combo != Alternatives && combo != Occurrences && combo != DocumentFilter))
            return false;
        if (!combo.DroppedDown)
            combo.DroppedDown = true;
        return true;
    }

    private bool HandleReviewEscape()
    {
        if (popup is not null && chrome?.DismissSearch() == true)
            return true;
        if (popup is not null && (!open || popupPage != LauncherDestination.Suggestions))
        {
            CloseCard(restoreEditor: true);
            return true;
        }
        if (Occurrences.DroppedDown || Alternatives.DroppedDown || DocumentFilter.DroppedDown)
        {
            Occurrences.DroppedDown = Alternatives.DroppedDown = DocumentFilter.DroppedDown = false;
            return true;
        }
        if (ExtraActions.Visible)
        {
            SetExtraActions(false);
            MoreActions.Focus();
            return true;
        }
        if (!accepting && explanationExpanded)
        {
            SetExplanationExpanded(false);
            ExplainFix.Focus();
            trace?.Invoke("ReviewExplanationClosed");
            return true;
        }
        trace?.Invoke("ReviewEscape");
        CloseCard(restoreEditor: true);
        return true;
    }

    private static ComboBox CreateCombo(string name, string label) => new()
    {
        Name = name, AccessibleName = label, DropDownStyle = ComboBoxStyle.DropDownList, IntegralHeight = true,
    };

    private static Label CreateLabel(string name, string label = "") => new()
    {
        Name = name, Text = label, AutoSize = true, UseMnemonic = false, TabStop = false,
    };

    private static Button CreateButton(string name, string label) => new()
    {
        Name = name, Text = label, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, UseMnemonic = false,
    };

    private static FlowLayoutPanel ButtonRow(params Control[] buttons)
    {
        var row = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, TabStop = false };
        row.Controls.AddRange(buttons);
        return row;
    }

    private static FlowLayoutPanel VerticalGroup() => new()
    {
        AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, TabStop = false,
        FlowDirection = FlowDirection.TopDown, WrapContents = false,
    };
}
