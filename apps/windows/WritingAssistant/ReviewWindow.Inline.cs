using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using WritingAssistant.Engine;
using WritingAssistant.Focus;

namespace WritingAssistant;

internal sealed partial class ReviewWindow
{
    private readonly InlinePanel inlineSurface = new();
    private readonly Label inlineCategory = CreateLabel("InlineCategory");
    private readonly Label inlineOriginalLabel = CreateLabel("InlineOriginalLabel", "Original");
    private readonly Label inlineOriginal = CreateLabel("InlineOriginal");
    private readonly Label inlineReplacementLabel = CreateLabel("InlineReplacementLabel", "Suggested wording");
    private readonly Button inlineReplacement = CreateInlineButton("InlineReplacement", "");
    private readonly Button inlineExplain = CreateInlineButton("InlineExplain", "ⓘ  Explain this fix");
    private readonly Label inlineExplanation = CreateLabel("InlineExplanation");
    private readonly Label inlineStatus = CreateLabel("InlineStatus");
    private readonly FlowLayoutPanel inlineAlternatives = new() { AutoSize = true, WrapContents = true };
    private readonly Button inlineAccept = CreateInlineButton("InlineAccept", "Accept");
    private readonly Button inlineDismiss = CreateInlineButton("InlineDismiss", "Dismiss");
    private readonly System.Windows.Forms.Timer pointerReviewTimer = new() { Interval = 40 };
    private readonly List<(Button Button, int Index)> inlineOptions = [];
    private Suggestion? inlineIssue;
    private Font? inlineHeadingFont;
    private Font? inlineOriginalFont;
    private Rectangle inlineAnchor;
    private Rectangle inlineWorkArea;
    private int inlineSelection;
    private int inlineDpi;
    private int inlinePointerX;
    private bool inlineBelow;
    private bool multilineInline;
    private bool inline;
    private bool pointerInline;
    private bool pointerDown;
    private long pointerOutsideSince;
    private nint inlineOwnerBeforeShow;
    private Action<nint, bool>? pointerWindow;
    private Func<bool>? pointerSwitchPending;
    private Action? cancelPointerSwitch;

    private static Button CreateInlineButton(string name, string label) =>
        new PassiveCardButton(form => form is ReviewWindow { pointerInline: true } card && GetForegroundWindow() != card.Handle)
    {
        Name = name, Text = label, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, UseMnemonic = false,
    };

    private void InitializeInlineControls()
    {
        var change = ButtonRow(inlineOriginalLabel, inlineOriginal, inlineReplacementLabel, inlineReplacement);
        change.Name = "InlineChange";
        var footer = ButtonRow(inlineDismiss, inlineAccept);
        footer.Name = "InlineFooter";
        inlineSurface.Paint += PaintInlineSurface;
        Controls.Add(inlineSurface);
        inlineSurface.Controls.AddRange([inlineCategory, change, inlineAlternatives, inlineExplain, inlineExplanation, inlineStatus, footer]);
        inlineAlternatives.AccessibleName = "Alternative replacements";
        ReviewStatus.TextChanged += (_, _) => UpdateInlineStatus();
        inlineAccept.Click += (_, _) => ApplyInlineChoice(inlineSelection);
        inlineAccept.SizeChanged += (_, _) => RoundInlineAccept();
        inlineReplacement.Click += (_, _) => ApplyInlineChoice(inlineSelection);
        inlineDismiss.Click += (_, _) => DismissReview();
        inlineExplain.Click += (_, _) =>
        {
            inlineExplanation.Visible = !inlineExplanation.Visible;
            inlineExplain.Text = inlineExplanation.Visible ? "ⓘ  Hide explanation" : "ⓘ  Explain this fix";
            LayoutInline();
            trace?.Invoke(inlineExplanation.Visible ? "ReviewExplanationOpened" : "ReviewExplanationClosed");
        };
        pointerReviewTimer.Tick += (_, _) => CheckPointerReview();
        inlineCategory.AccessibleRole = AccessibleRole.StaticText;
    }

    private sealed class InlinePanel : FlowLayoutPanel
    {
        public InlinePanel()
        {
            Dock = DockStyle.Fill;
            AutoScroll = true;
            FlowDirection = FlowDirection.TopDown;
            WrapContents = false;
            AccessibleName = "Inline replacement options";
            TabStop = false;
            Visible = false;
            DoubleBuffered = true;
        }
    }

    private void PrepareInline(Suggestion issue, Rectangle anchor, FocusedTarget target, bool mouse)
    {
        bool alreadyInline = inline;
        inline = true;
        pointerInline = mouse;
        inlineDpi = (int)Math.Max(96, GetDpiForWindow(target.Field.Window.Handle));
        if (!alreadyInline)
        {
            Text = "TypeOn";
            FormBorderStyle = FormBorderStyle.None;
            UpdateStyles();
            if (pointerInline)
                inlineOwnerBeforeShow = GetWindow(Handle, 4); // GW_OWNER
        }
        ReviewSurface.Visible = false;
        SetInlineSuggestion(issue, anchor);
    }

    public bool TryRetargetParagraphPointer(FocusedParagraph next, Action prepare)
    {
        if (!open || !Visible || !pointerInline || document is not null || accepting || targetChanged ||
            !MainWindow.SameReviewedField(snapshot, next) || snapshot.Text != next.Text)
            return false;

        UpdatePaintedCard(() =>
        {
            open = false;
            edit?.Revoke();
            watch?.Dispose();
            watch = null;
            prepare();
            pointerDown = false; // The click that chose this suggestion has finished.
        });
        return true;
    }

    public void CloseChangedParagraph(FocusedParagraph expected)
    {
        // A native Accept can publish the corrected text before it reports completion.
        if (!accepting)
            CloseCard(restoreEditor: false, expected);
    }

    public bool TryRetargetNotepadPointer(NotepadDocument source, UnderlineSpan mark, Rectangle anchor)
    {
        if (!open || !pointerInline || targetChanged || !currentRequest() || document?.Source?.Matches(source) != true)
            return false;
        // A hover captured outside the card can finish after the pointer enters it.
        if (accepting || Visible && Bounds.Contains(Cursor.Position))
            return true;
        if (!NativeEditHost.IsActive(snapshot))
            return false;

        var issue = suggestions.FirstOrDefault(item => item.Start == mark.Start && item.End == mark.End &&
            item.Original == mark.Original && item.Category == mark.Category);
        if (issue is null)
            return false;

        UpdatePaintedCard(() =>
        {
            ShowReplacement(issue, 0);
            SetInlineSuggestion(issue, anchor);
        });
        trace?.Invoke("ReviewPointerRetargeted");
        return true;
    }

    private void UpdatePaintedCard(Action update)
    {
        // Keep the painted card on screen while its controls and bounds change together.
        const uint setRedraw = 0x000b;
        nint window = Handle;
        SendMessage(window, setRedraw, 0, 0);
        try
        {
            update();
            SetWindowPos(window, -1, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0008 | 0x0010 | 0x0200);
        }
        finally
        {
            SendMessage(window, setRedraw, 1, 0);
            RedrawWindow(window, 0, 0, 0x0001 | 0x0004 | 0x0080 | 0x0100 | 0x0400);
        }
    }

    private void SetInlineSuggestion(Suggestion issue, Rectangle anchor)
    {
        inlineIssue = issue;
        inlineAnchor = anchor;
        inlineWorkArea = Screen.FromPoint(new Point(anchor.X + anchor.Width / 2, anchor.Top)).WorkingArea;
        inlineSurface.SuspendLayout();
        ClearInlineAlternatives();
        inlineSurface.AutoScrollPosition = Point.Empty;
        inlineSurface.Visible = true;
        inlineStatus.Text = ReviewStatus.Text;
        inlineStatus.Visible = inlineStatus.Text.Length > 0;
        inlineExplanation.Visible = false;
        inlineExplain.Text = "ⓘ  Explain this fix";
        inlineExplain.Visible = !string.IsNullOrWhiteSpace(issue.Explanation);
        inlineExplanation.Text = issue.Explanation;
        inlineCategory.Text = CategoryLabel.Text;
        inlineOriginal.Text = issue.Original;
        multilineInline = new UnderlineSpan(issue.Start, issue.End, issue.Original, issue.Category).IsWritingSuggestion ||
            issue.Original.Length > 40 || issue.Replacements.Any(replacement => replacement.Length > 40);
        var change = (FlowLayoutPanel)inlineOriginal.Parent!;
        change.FlowDirection = multilineInline ? FlowDirection.TopDown : FlowDirection.LeftToRight;
        change.WrapContents = false;
        inlineOriginalLabel.Visible = inlineReplacementLabel.Visible = multilineInline;
        inlineHeadingFont ??= new(Font.FontFamily, 14f, FontStyle.Bold);
        inlineOriginalFont ??= new(Font.FontFamily, 14f, FontStyle.Strikeout);
        inlineOriginal.Font = multilineInline ? Font : inlineOriginalFont;
        inlineReplacement.Font = multilineInline ? Font : inlineHeadingFont;
        inlineReplacement.AutoSize = !multilineInline;
        inlineReplacement.TextAlign = multilineInline ? ContentAlignment.MiddleLeft : ContentAlignment.MiddleCenter;
        inlineDismiss.Text = pointerInline ? "Dismiss" : "Dismiss   Esc";
        inlineSurface.BringToFront();
        EnableInlineChoices(true);

        for (int index = 1; index < issue.Replacements.Length; index++)
        {
            int replacementIndex = index;
            string replacement = issue.Replacements[index];
            var option = CreateInlineButton($"InlineOption{index + 1}", replacement);
            option.AccessibleName = InlineChoiceName(replacement);
            option.Click += (_, _) => ApplyInlineChoice(replacementIndex);
            inlineOptions.Add((option, index));
            inlineAlternatives.Controls.Add(option);
        }
        inlineAlternatives.Visible = inlineOptions.Count != 0;
        ApplyInlinePalette();
        RoundInlineAccept();
        SelectInlineChoice(0);
        LayoutInline();
        inlineSurface.ResumeLayout(true);
    }

    private int InlineScale(int dip) => (dip * inlineDpi + 48) / 96;

    private void LayoutInline()
    {
        int width = Math.Min(inlineWorkArea.Width, InlineScale(multilineInline ? 388 : 320));
        int padding = InlineScale(16);
        int pointer = InlineScale(9);
        int lineWidth = Math.Max(1, width - 2 * padding - InlineScale(5));
        inlineCategory.MaximumSize = inlineExplanation.MaximumSize = inlineStatus.MaximumSize = new(lineWidth, 0);
        inlineAlternatives.MaximumSize = new(lineWidth, 0);
        inlineOriginal.MaximumSize = new(multilineInline ? lineWidth : Math.Max(1, lineWidth * 2 / 5), 0);
        inlineReplacement.MaximumSize = new(multilineInline ? lineWidth : Math.Max(1, lineWidth * 3 / 5 - InlineScale(4)), 0);
        if (multilineInline)
        {
            int textWidth = Math.Max(1, lineWidth - InlineScale(10));
            int textHeight = TextRenderer.MeasureText(inlineReplacement.Text, inlineReplacement.Font,
                new(textWidth, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
            inlineReplacement.Size = new(lineWidth, textHeight + InlineScale(12));
        }
        foreach (var (option, _) in inlineOptions)
            option.MaximumSize = new(lineWidth, 0);
        inlineCategory.Margin = new(0, 0, 0, InlineScale(6));
        inlineExplain.Margin = new(0, InlineScale(3), 0, InlineScale(4));
        inlineExplanation.Margin = new(0, 0, 0, InlineScale(7));
        inlineAccept.MinimumSize = new(InlineScale(92), InlineScale(36));
        inlineDismiss.MinimumSize = new(InlineScale(80), InlineScale(36));
        var footer = (FlowLayoutPanel)inlineAccept.Parent!;
        footer.Width = lineWidth;
        footer.AutoSize = false;
        // Keep both actions reachable when the copy-and-replace label or
        // larger system fonts exceed the available width.
        int gapBetween = InlineScale(6);
        inlineAccept.MaximumSize = inlineDismiss.MaximumSize = new(lineWidth, 0);
        var acceptSize = inlineAccept.GetPreferredSize(Size.Empty);
        var dismissSize = inlineDismiss.GetPreferredSize(Size.Empty);
        int remaining = lineWidth - dismissSize.Width - acceptSize.Width;
        bool stacked = remaining < gapBetween;
        footer.FlowDirection = stacked ? FlowDirection.TopDown : FlowDirection.LeftToRight;
        footer.WrapContents = false;
        footer.Height = InlineScale(10) + (stacked ? dismissSize.Height + gapBetween + acceptSize.Height
            : Math.Max(dismissSize.Height, acceptSize.Height));
        footer.Margin = new(0, InlineScale(6), 0, 0);
        footer.Padding = new(0, InlineScale(6), 0, 0);
        footer.Paint -= PaintInlineDivider;
        footer.Paint += PaintInlineDivider;
        inlineAccept.Margin = stacked ? new(0, gapBetween, 0, 0) : new(remaining, 0, 0, 0);
        inlineDismiss.Margin = new(0);
        inlineSurface.Padding = new(padding, padding + pointer, padding, padding);
        int height = Math.Min(InlineScale(430), inlineSurface.GetPreferredSize(new(width, 0)).Height);
        int gap = InlineScale(4);
        int below = Math.Max(0, inlineWorkArea.Bottom - inlineAnchor.Bottom - gap);
        int above = Math.Max(0, inlineAnchor.Top - gap - inlineWorkArea.Top);
        inlineBelow = height <= below || below >= above;
        height = Math.Min(height, inlineBelow ? below : above);
        int x = Math.Clamp(inlineAnchor.Left - InlineScale(20), inlineWorkArea.Left, inlineWorkArea.Right - width);
        int y = inlineBelow ? inlineAnchor.Bottom + gap : inlineAnchor.Top - gap - height;
        int pointerInset = InlineScale(18);
        inlinePointerX = Math.Clamp(inlineAnchor.Left + Math.Min(inlineAnchor.Width / 2, InlineScale(24)) - x,
            Math.Min(pointerInset, width / 2), Math.Max(width - pointerInset, width / 2));
        inlineSurface.Padding = new(padding, padding + (inlineBelow ? pointer : 0), padding, padding + (inlineBelow ? 0 : pointer));
        Bounds = new(x, y, width, Math.Max(1, height));
        var region = Region;
        using var shape = InlineShape(ClientSize);
        Region = new Region(shape);
        region?.Dispose();
        inlineSurface.Invalidate();
    }

    private GraphicsPath InlineShape(Size size)
    {
        int pointer = InlineScale(9);
        int rectTop = inlineBelow ? pointer : 0;
        int rectBottom = Math.Max(rectTop + 1, size.Height - (inlineBelow ? 0 : pointer));
        var path = RoundedRectangle(Rectangle.FromLTRB(0, rectTop, Math.Max(1, size.Width - 1), rectBottom - 1), InlineScale(13));
        path.FillMode = FillMode.Winding;
        int edge = inlineBelow ? rectTop : rectBottom - 1;
        int tip = inlineBelow ? 0 : size.Height - 1;
        path.AddPolygon([new(inlinePointerX - pointer, edge), new(inlinePointerX, tip), new(inlinePointerX + pointer, edge)]);
        return path;
    }

    private void PaintInlineSurface(object? sender, PaintEventArgs args)
    {
        args.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var shape = InlineShape(inlineSurface.ClientSize);
        using var border = new Pen(InlineCardPalette.For(reviewDark).Border);
        args.Graphics.DrawPath(border, shape);
        int edge = inlineBelow ? InlineScale(9) : Height - InlineScale(9) - 1;
        using var seam = new Pen(inlineSurface.BackColor, 2);
        args.Graphics.DrawLine(seam, inlinePointerX - InlineScale(8), edge, inlinePointerX + InlineScale(8), edge);
    }

    private void PaintInlineDivider(object? sender, PaintEventArgs args)
    {
        if (sender is Control footer)
        {
            using var line = new Pen(InlineCardPalette.For(reviewDark).Border);
            args.Graphics.DrawLine(line, 0, 0, footer.Width, 0);
        }
    }

    private void ApplyInlinePalette()
    {
        var colors = InlineCardPalette.For(reviewDark);
        inlineSurface.BackColor = colors.Surface;
        inlineCategory.ForeColor = colors.Accent;
        inlineOriginal.ForeColor = SystemInformation.HighContrast ? colors.Ink : SuggestionRemovedInk;
        inlineExplanation.ForeColor = inlineStatus.ForeColor = colors.Ink;
        inlineOriginalLabel.ForeColor = inlineReplacementLabel.ForeColor = colors.Muted;
        StyleInlineButton(inlineReplacement, primary: false, outline: false, colors);
        inlineReplacement.BackColor = colors.Inset;
        inlineReplacement.ForeColor = colors.Suggestion;
        StyleInlineButton(inlineExplain, primary: false, outline: false, colors);
        StyleInlineButton(inlineDismiss, primary: false, outline: false, colors);
        StyleInlineButton(inlineAccept, primary: true, outline: false, colors);
        foreach (var (option, index) in inlineOptions)
        {
            StyleInlineButton(option, primary: false, outline: true, colors);
            if (index == inlineSelection && !SystemInformation.HighContrast)
                option.BackColor = colors.Selected;
        }
        inlineSurface.Invalidate(true);
    }

    private static void StyleInlineButton(Button button, bool primary, bool outline, InlineCardPalette colors)
    {
        bool contrast = SystemInformation.HighContrast;
        button.FlatStyle = contrast ? FlatStyle.System : FlatStyle.Flat;
        button.FlatAppearance.BorderSize = outline ? 1 : 0;
        button.FlatAppearance.BorderColor = colors.Border;
        button.UseVisualStyleBackColor = contrast;
        button.BackColor = contrast ? SystemColors.Window : primary ? colors.Accent : colors.Surface;
        button.ForeColor = contrast ? SystemColors.WindowText : primary ? colors.OnAccent : colors.Ink;
        button.FlatAppearance.MouseOverBackColor = primary ? colors.AccentHover : colors.Hover;
        button.FlatAppearance.MouseDownBackColor = primary ? colors.AccentHover : colors.Selected;
        button.Cursor = Cursors.Hand;
    }

    private void RoundInlineAccept()
    {
        if (inlineDpi == 0)
            return;
        var previous = inlineAccept.Region;
        int radius = InlineScale(7);
        if (SystemInformation.HighContrast || inlineAccept.Width < radius * 2 || inlineAccept.Height < radius * 2)
            inlineAccept.Region = null;
        else
        {
            using var shape = RoundedRectangle(inlineAccept.ClientRectangle, radius);
            inlineAccept.Region = new Region(shape);
        }
        previous?.Dispose();
    }

    private void SelectInlineChoice(int index)
    {
        if (inlineIssue is not { } issue)
            return;
        inlineSelection = index;
        string replacement = issue.Replacements[index];
        bool copy = InlineCopyOnly(issue, replacement);
        inlineAccept.Text = copy ? "Copy" : snapshot.UsesComposerPaste ? "Copy and replace" : pointerInline ? "Accept" : "Accept   ↵";
        inlineAccept.AccessibleName = copy ? "Copy replacement" : snapshot.UsesComposerPaste ? "Copy and replace" : "Accept replacement";
        inlineReplacement.Text = multilineInline ? replacement : $"→  {replacement}";
        inlineReplacement.AccessibleName = InlineChoiceName(replacement);
        var colors = InlineCardPalette.For(reviewDark);
        foreach (var (option, position) in inlineOptions)
            option.BackColor = !SystemInformation.HighContrast && index == position ? colors.Selected : colors.Surface;
    }

    private bool InlineCopyOnly(Suggestion issue, string replacement) => watch is null ||
        ReviewEdit.NeedsCopy(snapshot, issue.Start, issue.End, replacement);

    private string InlineChoiceName(string replacement) => inlineIssue is not { } issue || InlineCopyOnly(issue, replacement)
        ? $"Copy {replacement}" :
        snapshot.UsesComposerPaste ? $"Copy and replace with {replacement}" : $"Replace with {replacement}";

    private void ApplyInlineChoice(int index)
    {
        if (!open || accepting || targetChanged || !currentRequest() || inlineIssue is not { } issue)
            return;
        // The user chose the replacement on screen. Discard any hover that is still being resolved.
        cancelPointerSwitch?.Invoke();
        SelectInlineChoice(index);
        ShowReplacement(issue, index);
        AcceptReview();
    }

    private bool ProcessInlineKey(Keys key)
    {
        if (!inline || inlineIssue is not { } issue || key is not (Keys.Up or Keys.Down or Keys.Enter))
            return false;
        if (accepting || targetChanged || !currentRequest())
            return true;

        if (key == Keys.Enter)
        {
            if (inlineDismiss.Focused || inlineExplain.Focused || inlineOptions.Any(item => item.Button.Focused))
                return false;
            ApplyInlineChoice(inlineSelection);
        }
        else
        {
            int step = key == Keys.Down ? 1 : -1;
            int count = issue.Replacements.Length;
            SelectInlineChoice((inlineSelection + step + count) % count);
            if (multilineInline)
                LayoutInline();
            inlineAccept.Focus();
        }
        return true;
    }

    protected override void WndProc(ref Message message)
    {
        if ((pointerInline || popupNeedsActivation) && message.Msg == 0x0021) // WM_MOUSEACTIVATE
        {
            message.Result = 3; // MA_NOACTIVATE, deliver the click to the button
            return;
        }
        if ((pointerInline || popupNeedsActivation) && message.Msg == 0x0046 && message.LParam != 0) // WM_WINDOWPOSCHANGING
        {
            var position = Marshal.PtrToStructure<WindowPosition>(message.LParam);
            position.Flags |= 0x0010 | 0x0200; // SWP_NOACTIVATE | SWP_NOOWNERZORDER
            Marshal.StructureToPtr(position, message.LParam, fDeleteOld: false);
        }
        base.WndProc(ref message);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            if (pointerInline)
                parameters.ExStyle |= 0x08000080; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
            return parameters;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPosition
    {
        public nint Window, InsertAfter;
        public int X, Y, Width, Height;
        public uint Flags;
    }

    private void StartPointerReview()
    {
        pointerDown = (Control.MouseButtons & MouseButtons.Left) != 0;
        pointerOutsideSince = 0;
        pointerReviewTimer.Start();
        trace?.Invoke("ReviewPointerOpened");
    }

    private void TracePointerForeground(string stage)
    {
        if (trace is not { } report)
            return;
        nint active = GetForegroundWindow();
        string location = active == snapshot.Field.Window.Handle ? "Editor" : active == Handle ? "Card" : "Other";
        report($"ReviewPointer{stage}{location}");
    }

    private void CheckPointerReview()
    {
        if (accepting)
            return;
        bool pressed = (Control.MouseButtons & MouseButtons.Left) != 0;
        bool switching = pointerSwitchPending?.Invoke() == true;
        if (targetChanged || (!switching &&
            (!currentRequest() || (!NativeEditHost.IsActive(snapshot) && GetForegroundWindow() != Handle) ||
            (pressed && !pointerDown && !Bounds.Contains(Cursor.Position)))))
        {
            CloseCard(restoreEditor: false);
            return;
        }
        if (!switching)
        {
            pointerDown = pressed;
            Point cursor = Cursor.Position;
            // Give the pointer time to cross the gap between the marked text and the card.
            if (Bounds.Contains(cursor) || Rectangle.Inflate(inlineAnchor, InlineScale(8), InlineScale(8)).Contains(cursor))
                pointerOutsideSince = 0;
            else if (pointerOutsideSince == 0)
                pointerOutsideSince = Stopwatch.GetTimestamp();
            else if (Stopwatch.GetElapsedTime(pointerOutsideSince) >= TimeSpan.FromMilliseconds(400))
                CloseCard(restoreEditor: false);
        }
    }

    private void UpdateInlineStatus()
    {
        string status = inline ? ReviewStatus.Text : "";
        if (inlineStatus.Text == status)
            return;
        inlineStatus.Text = status;
        inlineStatus.Visible = status.Length > 0;
        if (inline && open)
            LayoutInline();
    }

    private void EnableInlineChoices(bool enabled)
    {
        inlineAccept.Enabled = inlineReplacement.Enabled = inlineExplain.Enabled = inlineDismiss.Enabled = enabled;
        foreach (var (option, _) in inlineOptions)
            option.Enabled = enabled;
    }

    private void ClearInline()
    {
        if (!inline)
            return;
        pointerReviewTimer.Stop();
        if (pointerInline)
        {
            pointerWindow?.Invoke(Handle, false);
            SetWindowLongPtr(Handle, -8, inlineOwnerBeforeShow); // GWLP_HWNDPARENT
            TopMost = true;
        }
        pointerWindow = null;
        pointerSwitchPending = null;
        cancelPointerSwitch = null;
        pointerInline = inline = false;
        inlineIssue = null;
        inlineSurface.Visible = false;
        ClearInlineAlternatives();
        var region = Region;
        Region = null;
        region?.Dispose();
        UpdateInlineStatus();
        Text = document is null ? "TypeOn Review" : "TypeOn Document Review";
        FormBorderStyle = reviewBorderStyle;
        UpdateStyles();
        ReviewSurface.Visible = true;
    }

    private void ClearInlineAlternatives()
    {
        foreach (var (option, _) in inlineOptions)
            option.Dispose();
        inlineOptions.Clear();
    }

    public bool TryReturnFromInline(FocusedParagraph expected)
    {
        if (!inline || !open || accepting || !ReferenceEquals(snapshot, expected) ||
            !(pointerInline && NativeEditHost.IsActive(snapshot)) && !NativeEditHost.TryRestore(snapshot, Handle))
            return false;

        trace?.Invoke("ReviewFocusRestored");
        CloseCard(restoreEditor: false);
        return true;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true)]
    private static extern nint SendMessage(nint window, uint message, nint wparam, nint lparam);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint GetWindow(nint window, uint command);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint window, int index, nint value);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool ShowWindow(nint window, int command);
}
