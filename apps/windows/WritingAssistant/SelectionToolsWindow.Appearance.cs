using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using WritingAssistant.Engine;

namespace WritingAssistant;

internal sealed partial class SelectionToolsWindow
{
    private int scaleDpi = 96;
    private Rectangle card;
    private Point[] pointer = [];
    private Color stroke;
    private readonly Panel headerRule = new();
    private readonly Panel footerRule = new();
    private readonly Panel closeRule = new();
    private int Px(int dip) => (dip * scaleDpi + 48) / 96;

    internal void SetTheme(bool isDark)
    {
        dark = isDark;
        bool contrast = SystemInformation.HighContrast;
        var colors = InlineCardPalette.For(dark);
        Color paper = colors.Surface;
        Color ink = colors.Ink;
        stroke = colors.Border;

        BackColor = surface.BackColor = actions.BackColor = extras.BackColor = footer.BackColor = tonePanel.BackColor = paper;
        headerRule.BackColor = footerRule.BackColor = closeRule.BackColor = stroke;
        language.BackColor = paper;
        preview.BackColor = contrast ? paper : colors.Inset;
        preview.ForeColor = language.ForeColor = ink;
        previewModel.ForeColor = colors.Muted;
        previewModel.BackColor = paper;
        status.ForeColor = replacement is not null ? colors.Muted : ink;
        toneSummary.ForeColor = colors.Muted;
        toneTip.BackColor = contrast ? paper : colors.Inset;
        toneTip.ForeColor = ink;
        status.BackColor = paper;
        status.Style(scaleDpi, positive,
            contrast ? ink : dark ? Color.FromArgb(187, 244, 207) : Color.FromArgb(16, 69, 41),
            contrast ? paper : dark ? Color.FromArgb(33, 74, 53) : Color.FromArgb(220, 245, 228),
            contrast ? SystemColors.Highlight : Color.FromArgb(28, 132, 68));

        var selectedButton = tabButtons[selectedTab];
        var activeTab = more || selectedButton.Parent == extras ? moreButton : selectedButton;
        var activeTone = selectedTone is { } preset ? toneChoices[preset] : null;
        foreach (var button in buttons)
        {
            bool tone = button == ToneButton || button.Parent == tonePanel;
            bool selected = tone && (button == activeTab || button == activeTone);
            bool primary = button == activeTab && !tone || button == accept || button == connect || button == launcher;
            bool highlight = primary || (selected && contrast);
            button.ForeColor = highlight ? colors.OnAccent : selected ? colors.Suggestion : ink;
            button.BackColor = paper;
            button.Style(scaleDpi, button == launcher, highlight ? colors.Accent : selected ? colors.Selected : paper,
                highlight ? colors.AccentHover : colors.Hover,
                button == actionButtons[SelectionAction.Proofread] ? stroke : Color.Empty,
                tone ? selected ? colors.Accent : stroke : Color.Empty,
                alignLeft: button.Parent == extras);
        }
        Invalidate(true);
    }

    private void LayoutCard()
    {
        if (anchor is not { } selection || IsDisposed)
            return;
        scaleDpi = (int)Math.Max(96, GetDpiForWindow(selection.Field.Window.Handle));
        Rectangle work = Screen.FromRectangle(selection.FirstLine).WorkingArea;
        int gap = Px(8), arrowGap = Px(6), arrowSize = Px(22);
        var arrow = new Rectangle(selection.FirstLine.Left - arrowSize - arrowGap,
            selection.FirstLine.Top + (selection.FirstLine.Height - arrowSize) / 2, arrowSize, arrowSize);
        if (arrow.Left < work.Left)
        {
            arrow.X = selection.FirstLine.Left;
            arrow.Y = selection.FirstLine.Top - arrowSize - arrowGap;
            if (arrow.Top < work.Top)
                arrow.Y = selection.FirstLine.Bottom + arrowGap;
        }
        arrow.X = Math.Clamp(arrow.X, work.Left, Math.Max(work.Left, work.Right - arrow.Width));
        arrow.Y = Math.Clamp(arrow.Y, work.Top, Math.Max(work.Top, work.Bottom - arrow.Height));

        SuspendLayout();
        try
        {
            surface.Visible = expanded;
            if (!expanded)
            {
                card = Rectangle.Empty;
                pointer = [];
                Bounds = arrow;
                launcher.Bounds = ClientRectangle;
                SetShape(launcher.Bounds);
                SetTheme(dark);
                return;
            }

            CardButton[] header = [.. tabs.Take(SelectionTabs.VisibleCount).Select(tab => tabButtons[tab]), moreButton];
            int[] preferredWidths = header.Select(button => TextRenderer.MeasureText(button.Text, button.Font,
                Size.Empty, TextFormatFlags.NoPadding).Width + Px(button == ToneButton ? 34 :
                    button == actionButtons[SelectionAction.Proofread] || button == actionButtons[SelectionAction.Shorten] ? 46 : 16)).ToArray();
            int width = Math.Min(Math.Clamp(preferredWidths.Sum() + Px(66 + 3 * header.Length), Px(408), Px(570)), work.Width);
            int height = LayoutSurface(width, work.Height, header, preferredWidths);
            int nib = Px(8);
            int left = Math.Clamp(selection.FirstLine.Left, work.Left, Math.Max(work.Left, work.Right - width));
            int down = selection.Bounds.Bottom + gap + nib;
            int up = selection.Bounds.Top - gap - nib - height;
            bool below = down + height <= work.Bottom || up < work.Top &&
                work.Bottom - selection.Bounds.Bottom >= selection.Bounds.Top - work.Top;
            int top = Math.Clamp(below ? down : up, work.Top + (below ? nib : 0),
                Math.Max(work.Top + (below ? nib : 0), work.Bottom - height - (below ? 0 : nib)));
            var body = new Rectangle(left, top, width, height);
            int tipX = Math.Clamp(selection.FirstLine.Left + Px(32), left + Px(22), body.Right - Px(22));
            int edge = below ? body.Top : body.Bottom;
            var tip = new Rectangle(tipX - nib, below ? edge - nib : edge - 1, nib * 2 + 1, nib + 1);
            Rectangle frame = Rectangle.Union(Rectangle.Union(arrow, body), tip);
            Bounds = frame;
            card = Relative(body, frame.Location);
            pointer = [new(tipX - nib - frame.X, edge - frame.Y),
                new(tipX - frame.X, edge + (below ? -nib : nib) - frame.Y),
                new(tipX + nib - frame.X, edge - frame.Y)];
            launcher.Bounds = Relative(arrow, frame.Location);
            surface.Bounds = card;
            if (toneTip.Visible)
                LayoutToneTip();
            // Keep the launcher available while the popup opens so a hover never moves the hit target.
            launcher.BringToFront();
            SetShape(launcher.Bounds);
            SetTheme(dark);
        }
        finally { ResumeLayout(); }
    }

    private int LayoutSurface(int width, int availableHeight, CardButton[] header, int[] preferredWidths)
    {
        int pad = Px(16), inner = width - pad * 2;
        int rowHeight = Px(32), spacing = Px(10);
        actions.Bounds = new(pad, Px(10), inner, rowHeight);
        int totalPreferred = preferredWidths.Sum();
        int tabSpace = inner - Px(34), available = Math.Max(1, tabSpace - Px(3) * header.Length);
        int start = 0, preferred = 0;
        for (int i = 0; i < header.Length; i++)
        {
            preferred += preferredWidths[i];
            int end = available * preferred / totalPreferred;
            header[i].Bounds = new(start + Px(3) * i, 0, Math.Max(1, end - start), rowHeight);
            start = end;
        }
        close.Bounds = new(inner - Px(27), 0, Px(27), rowHeight);
        closeRule.Bounds = new(tabSpace + Px(3), Px(6), 1, rowHeight - Px(12));
        headerRule.Bounds = new(pad, actions.Bottom + Px(7), inner, 1);

        int y = actions.Bottom + Px(18);
        extras.Visible = more;
        bool adjustingTone = !more && selectedAction == SelectionAction.Tone;
        tonePanel.Visible = adjustingTone;
        if (more)
        {
            int contentHeight = extras.Controls.Count * Px(40);
            int height = Math.Min(contentHeight, Math.Max(Px(40), availableHeight / 2));
            int scrollWidth = contentHeight > height ? SystemInformation.VerticalScrollBarWidth : 0;
            extras.SuspendLayout();
            extras.Bounds = new(pad, y - spacing, inner, height);
            foreach (Control button in extras.Controls)
                button.Size = new(Math.Max(1, inner - scrollWidth), Px(40));
            extras.ResumeLayout();
        }
        bool chooseLanguage = !more && !needsConnection && selectedAction == SelectionAction.Translate;
        language.Visible = chooseLanguage;
        status.Visible = !more;
        bool showPreview = receivingText || replacement is not null;
        preview.Visible = !more && showPreview;
        bool showFooter = request is not null || replacement is not null || needsConnection;
        footer.Visible = !more && showFooter;
        footerRule.Visible = !more && showPreview;
        bool showModel = !more && previewModel.Text.Length > 0;
        previewModel.Visible = showModel;
        if (more)
            return extras.Bottom + spacing;

        if (adjustingTone)
            y = LayoutTonePanel(pad, y, inner, rowHeight);

        if (chooseLanguage)
        {
            language.SetBounds(pad, y, inner, rowHeight);
            y += Math.Max(rowHeight, language.Height) + Px(8);
        }

        int statusHeight = positive ? Px(46) : Px(25);
        status.Bounds = new(pad, y, inner, statusHeight);
        y += statusHeight;
        if (showPreview)
        {
            int limit = Math.Clamp(availableHeight / 4, Px(52), Px(145));
            int measured = receivingText ? limit : TextRenderer.MeasureText(preview.Text, preview.Font,
                new Size(inner - Px(7), int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.TextBoxControl).Height;
            int previewHeight = receivingText ? Math.Min(Px(100), limit) : Math.Clamp(measured + Px(9), Px(43), limit);
            preview.ScrollBars = receivingText || measured >= limit ? ScrollBars.Vertical : ScrollBars.None;
            preview.Bounds = new(pad, y + Px(2), inner, previewHeight);
            y = preview.Bottom + Px(8);
        }

        if (showModel)
        {
            previewModel.Bounds = new(pad, y, inner, Px(18));
            y = previewModel.Bottom + Px(4);
        }
        if (!showFooter)
            return y + pad;
        y += Px(7);

        bool busy = applying || request is not null;
        connect.Visible = needsConnection;
        accept.Visible = replacement is not null && context?.Source.CanReplace(replacement) == true;
        bool paste = context?.Source.Snapshot.UsesComposerPaste == true;
        accept.Text = paste ? "Copy and replace" : "Accept";
        accept.AccessibleName = accept.Text;
        accept.Enabled = !busy && replacement is not null;
        preview.Cursor = !paste && accept.Visible && accept.Enabled ? Cursors.Hand : Cursors.IBeam;
        preview.AccessibleDescription = accept.Visible && accept.Enabled ?
            paste ? "Choose Copy and replace to paste the suggestion over the selection." : "Click to apply this suggestion to the selected text." : "";
        copy.Visible = replacement is not null;
        copy.Enabled = !busy;
        cancel.Visible = request is not null;
        footer.Bounds = new(pad, y, inner, rowHeight);
        footerRule.Bounds = new(pad, y - Px(7), inner, 1);
        copy.Bounds = cancel.Bounds = new(0, 0, Px(80), rowHeight);
        int acceptWidth = Px(paste ? 152 : 92);
        accept.Bounds = new(inner - acceptWidth, 0, acceptWidth, rowHeight);
        connect.Bounds = new(inner - Px(144), 0, Px(144), rowHeight);
        return footer.Bottom + pad;
    }

    private static Rectangle Relative(Rectangle bounds, Point origin) =>
        new(bounds.X - origin.X, bounds.Y - origin.Y, bounds.Width, bounds.Height);

    private void SetShape(Rectangle arrow)
    {
        using var shape = new GraphicsPath(FillMode.Winding);
        shape.AddEllipse(arrow);
        if (!card.IsEmpty)
        {
            using var body = Rounded(card, Px(13));
            shape.AddPath(body, connect: false);
            shape.AddPolygon(pointer);
        }
        var previous = Region;
        Region = new Region(shape);
        previous?.Dispose();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (card.IsEmpty)
            return;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var ink = new Pen(stroke);
        g.DrawLines(ink, pointer);
    }

    private static GraphicsPath Rounded(Rectangle bounds, int radius)
    {
        var path = new GraphicsPath();
        int diameter = Math.Max(1, Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height)));
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    private enum Glyph { None, Chevron, Close, Copy, Check, Shorten }

    private sealed class CardButton : PassiveCardButton
    {
        private readonly Glyph glyph;
        private bool hover;
        private bool pressed;
        private int paintDpi = 96;
        private bool round;
        private bool alignLeft;
        private Color accent, hoverFill, divider, border;
        private Image? emojiArtwork;

        internal void SetEmoji(Image? emoji)
        {
            emojiArtwork = emoji;
            Invalidate();
        }

        internal void Style(int dpi, bool circular, Color fill, Color mouseFill, Color rule, Color outline, bool alignLeft)
        {
            (paintDpi, round, accent, hoverFill, divider, border) = (dpi, circular, fill, mouseFill, rule, outline);
            this.alignLeft = alignLeft;
            Invalidate();
        }

        internal CardButton(string label, Glyph glyph) : base(form => form is SelectionToolsWindow { CardHasFocus: false })
        {
            this.glyph = glyph;
            Text = AccessibleName = label;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            DoubleBuffered = true;
            MouseEnter += (_, _) => { hover = true; Invalidate(); };
            MouseLeave += (_, _) => { hover = false; Invalidate(); };
            MouseDown += (_, args) => { pressed = args.Button == MouseButtons.Left; Invalidate(); };
            MouseUp += (_, _) => { pressed = false; Invalidate(); };
            MouseCaptureChanged += (_, _) => { pressed = false; Invalidate(); };
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int Px(int dip) => (dip * paintDpi + 48) / 96;
            g.Clear(BackColor);
            using var fill = new SolidBrush(Enabled ? hover ? hoverFill : accent : BackColor);
            var bounds = pressed && hover && Enabled && Width > 6 && Height > 6
                ? Rectangle.Inflate(ClientRectangle, -1, -1) : ClientRectangle;
            using var outline = Rounded(bounds, round ? bounds.Height / 2 : Px(9));
            g.FillPath(fill, outline);
            Color ink = Enabled ? ForeColor : SystemColors.GrayText;
            if (!border.IsEmpty && Width > 2 && Height > 2)
            {
                using var edge = Rounded(Rectangle.Inflate(bounds, -1, -1), Px(8));
                using var stroke = new Pen(border);
                g.DrawPath(stroke, edge);
            }
            if (!divider.IsEmpty)
            {
                using var line = new Pen(divider);
                g.DrawLine(line, 0, Height - 1, Width, Height - 1);
            }
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -Px(3), -Px(3)), ink, fill.Color);

            Rectangle label = ClientRectangle;
            var horizontal = TextFormatFlags.HorizontalCenter;
            if (emojiArtwork is { } emoji)
            {
                const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
                int iconWidth = Math.Max(1, Math.Min(Px(18), Math.Min(Width, Height) - Px(4)));
                int textWidth = Text.Length == 0 ? 0 : TextRenderer.MeasureText(g, Text, Font, Size.Empty, flags).Width + Px(4);
                int start = Math.Max(0, (Width - iconWidth - textWidth) / 2);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(emoji, new Rectangle(start, (Height - iconWidth) / 2, iconWidth, iconWidth));
                int textLeft = start + iconWidth + Px(4);
                label = new(textLeft, 0, Math.Max(1, Width - textLeft), Height);
                horizontal = TextFormatFlags.Left | TextFormatFlags.NoPadding;
            }
            else if (glyph != Glyph.None)
            {
                int left = Text.Length == 0 ? Width / 2 : Px(17);
                DrawGlyph(g, glyph, ink, left, Height / 2, paintDpi / 96f);
                label = new(Px(34), 0, Math.Max(1, Width - Px(40)), Height);
                horizontal = TextFormatFlags.Left;
            }
            else if (alignLeft)
            {
                label = new(Px(34), 0, Math.Max(1, Width - Px(40)), Height);
                horizontal = TextFormatFlags.Left;
            }
            if (Text.Length != 0)
                TextRenderer.DrawText(g, Text, Font, label, ink, TextFormatFlags.VerticalCenter | horizontal |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

    }

    private sealed class SuccessLabel : Label
    {
        private int paintDpi = 96;
        private bool success;
        private Color successInk, successFill, successIcon;

        internal void Style(int dpi, bool showSuccess, Color ink, Color fill, Color icon)
        {
            (paintDpi, success, successInk, successFill, successIcon) = (dpi, showSuccess, ink, fill, icon);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (!success)
            {
                base.OnPaint(e);
                return;
            }
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int Px(int dip) => (dip * paintDpi + 48) / 96;
            using var field = Rounded(ClientRectangle, Px(9));
            using var fill = new SolidBrush(successFill);
            g.FillPath(fill, field);
            using var icon = new SolidBrush(successIcon);
            int middle = Height / 2;
            g.FillEllipse(icon, Px(11), middle - Px(9), Px(18), Px(18));
            DrawGlyph(g, Glyph.Check, Color.White, Px(20), middle, paintDpi / 120f);
            TextRenderer.DrawText(g, Text, Font, new Rectangle(Px(39), 0, Width - Px(46), Height),
                successInk, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
    }

    private static void DrawGlyph(Graphics g, Glyph glyph, Color color, int x, int y, float scale)
    {
        PointF Pt(float a, float b) => new(x + a * scale, y + b * scale);
        using var pen = new Pen(color, 1.6f * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        void Line(float a, float b, float c, float d) => g.DrawLine(pen, Pt(a, b), Pt(c, d));
        switch (glyph)
        {
            case Glyph.Chevron:
                g.DrawLines(pen, [Pt(-5, -2), Pt(0, 3), Pt(5, -2)]);
                break;
            case Glyph.Close:
                Line(-4, -4, 4, 4);
                Line(4, -4, -4, 4);
                break;
            case Glyph.Copy:
                g.DrawRectangle(pen, x - 3 * scale, y - 6 * scale, 8 * scale, 10 * scale);
                g.DrawLines(pen, [Pt(-6, -3), Pt(-6, 7), Pt(2, 7)]);
                break;
            case Glyph.Check:
                g.DrawLines(pen, [Pt(-5, 0), Pt(-1, 4), Pt(6, -4)]);
                break;
            case Glyph.Shorten:
                Line(-6, -4, 6, -4);
                Line(-6, 0, 3, 0);
                Line(-6, 4, 0, 4);
                break;
        }
    }
}
