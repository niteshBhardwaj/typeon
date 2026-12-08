using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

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
        Color paper = contrast ? SystemColors.Window : dark ? Color.FromArgb(33, 35, 47) : Color.FromArgb(249, 249, 253);
        Color ink = contrast ? SystemColors.WindowText : dark ? Color.FromArgb(243, 241, 255) : Color.FromArgb(25, 22, 44);
        Color accent = contrast ? SystemColors.Highlight : Color.FromArgb(62, 51, 199);
        Color onAccent = contrast ? SystemColors.HighlightText : Color.White;
        Color hover = contrast ? SystemColors.Control : dark ? Color.FromArgb(53, 50, 77) : Color.FromArgb(234, 231, 252);
        Color subdued = contrast ? ink : dark ? Color.FromArgb(195, 189, 224) : Color.FromArgb(84, 78, 119);
        stroke = contrast ? ink : dark ? Color.FromArgb(76, 73, 96) : Color.FromArgb(213, 210, 230);

        BackColor = surface.BackColor = actions.BackColor = extras.BackColor = footer.BackColor = paper;
        headerRule.BackColor = footerRule.BackColor = closeRule.BackColor = stroke;
        preview.BackColor = language.BackColor = paper;
        preview.ForeColor = language.ForeColor = ink;
        status.ForeColor = replacement is not null ? subdued : ink;
        status.BackColor = paper;
        status.Style(scaleDpi, positive,
            contrast ? ink : dark ? Color.FromArgb(187, 244, 207) : Color.FromArgb(16, 69, 41),
            contrast ? paper : dark ? Color.FromArgb(33, 74, 53) : Color.FromArgb(220, 245, 228),
            contrast ? SystemColors.Highlight : Color.FromArgb(28, 132, 68));

        var activeTab = more ? moreButton : actionButtons[selectedAction];
        foreach (var button in buttons)
        {
            bool primary = button == activeTab || button == accept || button == generate || button == launcher;
            button.ForeColor = primary ? onAccent : ink;
            button.BackColor = paper;
            Color fill = primary ? button == launcher && !contrast ? Color.FromArgb(65, 83, 218) : accent : paper;
            button.Style(scaleDpi, button == launcher, fill,
                primary ? contrast ? accent : Color.FromArgb(51, 43, 172) : hover,
                button.Parent == extras && button != actionButtons[SelectionAction.Tone] ? stroke : Color.Empty);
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

            int width = Math.Min(Px(408), work.Width);
            int height = LayoutSurface(width, work.Height);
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
            // Keep the launcher available while the popup opens so a hover never moves the hit target.
            launcher.BringToFront();
            SetShape(launcher.Bounds);
            SetTheme(dark);
        }
        finally { ResumeLayout(); }
    }

    private int LayoutSurface(int width, int availableHeight)
    {
        int pad = Px(16), inner = width - pad * 2;
        int rowHeight = Px(32), spacing = Px(10);
        actions.Bounds = new(pad, Px(10), inner, rowHeight);
        var tabs = new[] { actionButtons[SelectionAction.Improve], actionButtons[SelectionAction.Rephrase],
            actionButtons[SelectionAction.Translate], moreButton };
        int tabSpace = inner - Px(34);
        int x = 0;
        for (int i = 0; i < tabs.Length; i++)
        {
            int end = tabSpace * (i + 1) / tabs.Length;
            tabs[i].Bounds = new(x, 0, end - x - Px(3), rowHeight);
            x = end;
        }
        close.Bounds = new(inner - Px(27), 0, Px(27), rowHeight);
        closeRule.Bounds = new(tabSpace + Px(3), Px(6), 1, rowHeight - Px(12));
        headerRule.Bounds = new(pad, actions.Bottom + Px(7), inner, 1);

        int y = actions.Bottom + Px(18);
        extras.Visible = more;
        if (more)
        {
            extras.Bounds = new(pad, y - spacing, inner, Px(120));
            for (int i = 0; i < extras.Controls.Count; i++)
                extras.Controls[i].Bounds = new(0, i * Px(40), inner, Px(40));
        }
        language.Visible = !more && selectedAction == SelectionAction.Translate;
        status.Visible = !more;
        bool showPreview = receivingText || replacement is not null;
        preview.Visible = !more && showPreview;
        footer.Visible = !more && !positive;
        footerRule.Visible = !more && showPreview;
        if (more)
            return extras.Bottom + spacing;

        if (selectedAction == SelectionAction.Translate)
        {
            language.SetBounds(pad, y, inner, rowHeight);
            y += Math.Max(rowHeight, language.Height) + Px(8);
        }

        int statusHeight = positive ? Px(46) : Px(25);
        status.Bounds = new(pad, y, inner, statusHeight);
        y += statusHeight;
        if (positive)
            return y + pad;

        if (showPreview)
        {
            int limit = Math.Clamp(availableHeight / 4, Px(52), Px(145));
            int measured = receivingText ? limit : TextRenderer.MeasureText(preview.Text, preview.Font,
                new Size(inner - Px(7), int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.TextBoxControl).Height;
            int previewHeight = receivingText ? Math.Min(Px(100), limit) : Math.Clamp(measured + Px(9), Px(43), limit);
            preview.ScrollBars = receivingText || measured >= limit ? ScrollBars.Vertical : ScrollBars.None;
            preview.Bounds = new(pad, y + Px(2), inner, previewHeight);
            y = preview.Bottom + Px(15);
        }
        else
            y += spacing;

        bool busy = applying || request is not null;
        generate.Visible = !busy && replacement is null;
        generate.Text = generate.AccessibleName = selectedAction == SelectionAction.Translate ? "Translate" : "Generate";
        generate.Enabled = context is not null && (selectedAction != SelectionAction.Translate || language.SelectedIndex >= 0);
        accept.Visible = (replacement is not null || StreamingAction && request is not null) && context?.Source.CanApply == true;
        accept.Enabled = !busy && replacement is not null;
        copy.Visible = replacement is not null;
        copy.Enabled = !busy;
        cancel.Visible = request is not null;
        footer.Bounds = new(pad, y, inner, rowHeight);
        footerRule.Bounds = new(pad, y - Px(7), inner, 1);
        copy.Bounds = cancel.Bounds = new(0, 0, Px(80), rowHeight);
        accept.Bounds = generate.Bounds = new(inner - Px(92), 0, Px(92), rowHeight);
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

    private enum Glyph { None, Chevron, Close, Copy, Check, Shorten, Tone }

    private sealed class CardButton : Button
    {
        private readonly Glyph glyph;
        private bool hover;
        private int paintDpi = 96;
        private bool round;
        private Color accent, hoverFill, divider;

        internal void Style(int dpi, bool circular, Color fill, Color mouseFill, Color rule)
        {
            (paintDpi, round, accent, hoverFill, divider) = (dpi, circular, fill, mouseFill, rule);
            Invalidate();
        }

        internal CardButton(string label, Glyph glyph)
        {
            this.glyph = glyph;
            Text = AccessibleName = label;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            DoubleBuffered = true;
            MouseEnter += (_, _) => { hover = true; Invalidate(); };
            MouseLeave += (_, _) => { hover = false; Invalidate(); };
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg is 0x0201 or 0x0203 && // WM_LBUTTONDOWN / WM_LBUTTONDBLCLK
                FindForm() is SelectionToolsWindow { CardHasFocus: false })
            {
                // WinForms otherwise focuses the clicked button even after MA_NOACTIVATE.
                // Keep native mouse capture and Click handling, and restore keyboard selection immediately.
                SetStyle(ControlStyles.Selectable, false);
                try { base.WndProc(ref message); }
                finally { SetStyle(ControlStyles.Selectable, true); }
                return;
            }

            base.WndProc(ref message);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int Px(int dip) => (dip * paintDpi + 48) / 96;
            g.Clear(BackColor);
            using var fill = new SolidBrush(Enabled ? hover ? hoverFill : accent : BackColor);
            using var outline = Rounded(ClientRectangle, round ? Height / 2 : Px(7));
            g.FillPath(fill, outline);
            Color ink = Enabled ? ForeColor : SystemColors.GrayText;
            if (!divider.IsEmpty)
            {
                using var line = new Pen(divider);
                g.DrawLine(line, 0, Height - 1, Width, Height - 1);
            }
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -Px(3), -Px(3)), ink, BackColor);

            Rectangle label = ClientRectangle;
            if (glyph != Glyph.None)
            {
                int left = Text.Length == 0 ? Width / 2 : Px(17);
                DrawGlyph(g, glyph, ink, left, Height / 2, paintDpi / 96f);
                label = new(Px(34), 0, Math.Max(1, Width - Px(40)), Height);
            }
            if (Text.Length != 0)
                TextRenderer.DrawText(g, Text, Font, label, ink, TextFormatFlags.VerticalCenter |
                    (glyph == Glyph.None ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left) |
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
            case Glyph.Tone:
                Line(-6, -4, 6, -4);
                Line(-6, 4, 6, 4);
                Line(-2, -6, -2, -2);
                Line(2, 2, 2, 6);
                break;
        }
    }
}
