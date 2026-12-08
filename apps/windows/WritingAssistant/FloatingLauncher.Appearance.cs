using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace WritingAssistant;

internal sealed partial class FloatingLauncher
{
    private sealed record Palette(Color Surface, Color Line, Color Ink, Color Muted, Color Hover, Color Accent,
        Color AccentHover, Color OnAccent, Color MarkTop, Color MarkBottom)
    {
        internal static Palette For(bool dark) => SystemInformation.HighContrast
            ? new(SystemColors.Window, SystemColors.WindowText, SystemColors.WindowText, SystemColors.GrayText,
                SystemColors.ControlLight, SystemColors.Highlight, SystemColors.Highlight, SystemColors.HighlightText,
                SystemColors.Highlight, SystemColors.Highlight)
            : dark ? new(Color.FromArgb(27, 33, 46), Color.FromArgb(65, 75, 95), Color.FromArgb(241, 245, 252),
                Color.FromArgb(170, 183, 204), Color.FromArgb(41, 51, 69), Color.FromArgb(105, 151, 255),
                Color.FromArgb(131, 170, 255), Color.FromArgb(14, 24, 45), Color.FromArgb(78, 126, 247), Color.FromArgb(43, 78, 200))
            : new(Color.FromArgb(250, 252, 255), Color.FromArgb(213, 223, 238), Color.FromArgb(24, 34, 53),
                Color.FromArgb(77, 93, 119), Color.FromArgb(234, 240, 251), Color.FromArgb(35, 90, 212),
                Color.FromArgb(27, 74, 185), Color.White, Color.FromArgb(76, 127, 252), Color.FromArgb(38, 76, 200));
    }

    private abstract class LauncherSurface : Form
    {
        protected const int NoActivate = 0x08000000;
        protected const int ToolWindow = 0x00000080;
        protected Palette Colors = Palette.For(dark: false);
        private readonly int radius;
        private readonly bool taskbarForQa;

        protected LauncherSurface(string title, int radius, bool taskbarForQa)
        {
            this.radius = radius;
            this.taskbarForQa = taskbarForQa;
            Text = title;
            AccessibleName = title;
            StartPosition = FormStartPosition.Manual;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = taskbarForQa;
            TopMost = true;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Colors.Surface;
            DoubleBuffered = true;
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                parameters.ExStyle |= NoActivate | (taskbarForQa ? 0 : ToolWindow);
                parameters.ClassStyle |= 0x00020000; // CS_DROPSHADOW
                return parameters;
            }
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x0021) // WM_MOUSEACTIVATE
                message.Result = 3; // MA_NOACTIVATE
            else
                base.WndProc(ref message);
        }

        internal int ScaleDip(int dip) => (dip * DeviceDpi + 48) / 96;

        internal virtual void SetPalette(Palette palette)
        {
            Colors = palette;
            BackColor = Colors.Surface;
            Invalidate();
        }

        protected override void OnSizeChanged(EventArgs args)
        {
            base.OnSizeChanged(args);
            if (ClientSize.Width < 2 || ClientSize.Height < 2)
                return;
            using var path = Rounded(ClientRectangle, ScaleDip(radius));
            var previous = Region;
            Region = new Region(path);
            previous?.Dispose();
        }

        protected void DrawFrame(Graphics graphics)
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var outline = Rounded(new Rectangle(0, 0, Width - 1, Height - 1), ScaleDip(radius));
            using var border = new Pen(Colors.Line, Math.Max(1, ScaleDip(1)));
            graphics.DrawPath(border, outline);
        }
    }

    private sealed class LauncherIcon : LauncherSurface
    {
        internal const int WidthDip = 150;
        internal const int HeightDip = 42;
        private readonly Font countFont = new("Segoe UI", 8, FontStyle.Bold);
        private readonly Font nameFont = new("Segoe UI Semibold", 10);
        private readonly System.Windows.Forms.Timer motion = new() { Interval = 15 };
        private readonly Windows.UI.ViewManagement.UISettings system = new();
        private bool pressed;
        private bool hover;
        private int? count;
        private long motionStarted;
        private float inset = 6;
        private float fromInset = 6;

        internal LauncherIcon(bool taskbarForQa) : base("TypeOn Floating Launcher", 17, taskbarForQa)
        {
            ClientSize = new(WidthDip, HeightDip);
            AccessibleRole = AccessibleRole.PushButton;
            AccessibleDescription = "Click for TypeOn controls. Drag to move.";
            Cursor = Cursors.Hand;
            motion.Tick += (_, _) => AnimateMark();
        }

        internal void SetPressed(bool value)
        {
            if (pressed == value)
                return;
            pressed = value;
            StartMotion();
        }

        internal void SetCount(int? value)
        {
            if (value == count)
                return;
            count = value;
            AccessibleName = count is int total ? $"TypeOn Floating Launcher, {SuggestionCount(total)}" : Text;
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs args) { base.OnMouseEnter(args); hover = true; StartMotion(); }
        protected override void OnMouseLeave(EventArgs args) { base.OnMouseLeave(args); hover = false; StartMotion(); }

        private void StartMotion()
        {
            fromInset = inset;
            motionStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            motion.Start();
            AnimateMark();
        }

        private void AnimateMark()
        {
            var next = pressed ? 9 : hover ? 5 : 6;
            double progress = system.AnimationsEnabled && !SystemInformation.HighContrast
                ? Math.Min(1, System.Diagnostics.Stopwatch.GetElapsedTime(motionStarted).TotalMilliseconds / (pressed ? 80 : 140)) : 1;
            inset = fromInset + (next - fromInset) * (float)(1 - Math.Pow(1 - progress, 3));
            Invalidate();
            if (progress == 1)
                motion.Stop();
        }

        protected override void OnPaint(PaintEventArgs args)
        {
            base.OnPaint(args);
            var g = args.Graphics;
            DrawFrame(g);
            int padding = (int)Math.Round(inset * DeviceDpi / 96);
            int tile = Height - padding * 2;
            var mark = new Rectangle(ScaleDip(8) + (Height - ScaleDip(42)) / 2, padding, tile, tile);
            DrawMark(g, mark, ScaleDip(8), Colors);
            int nameLeft = ScaleDip(47);
            TextRenderer.DrawText(g, "TypeOn", nameFont, new Rectangle(nameLeft, 0, ScaleDip(61), Height), Colors.Ink,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            if (count is not int total)
                return;
            string value = total > 99 ? "99+" : total.ToString(System.Globalization.CultureInfo.InvariantCulture);
            int height = ScaleDip(24);
            int width = ScaleDip(total > 99 ? 30 : 24);
            var bubble = new Rectangle(Width - width - ScaleDip(8), (Height - height) / 2, width, height);
            using var shape = Rounded(bubble, height / 2);
            using var fill = new SolidBrush(Colors.Accent);
            using var edge = new Pen(Colors.Line);
            int divider = ScaleDip(108);
            g.DrawLine(edge, divider, ScaleDip(9), divider, Height - ScaleDip(9));
            g.FillPath(fill, shape);
            TextRenderer.DrawText(g, value, countFont, bubble, Colors.OnAccent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                motion.Dispose();
                countFont.Dispose();
                nameFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    private sealed class LauncherPanel : LauncherSurface
    {
        private readonly Font heading = new("Segoe UI Semibold", 14);
        private readonly Font subheading = new("Segoe UI", 9);
        private readonly Label title = new() { Text = "TypeOn", AutoSize = false, UseMnemonic = false };
        private readonly Label status = new() { AutoSize = false, UseMnemonic = false };

        internal LauncherButton Review { get; } = new("Review suggestions", "check", primary: true);
        internal LauncherButton Workspace { get; } = new("Open TypeOn", "edit");
        internal LauncherButton Chat { get; } = new("Open Chat", "chat");
        internal LauncherButton Pause { get; } = new("Pause for one hour", "pause");
        internal LauncherButton CloseButton { get; } = new("", "close") { AccessibleName = "Close floating panel" };

        internal LauncherPanel(bool taskbarForQa) : base("TypeOn Floating Panel", 20, taskbarForQa)
        {
            title.Font = heading;
            status.Font = subheading;
            Controls.AddRange([title, status, CloseButton, Review, Workspace, Chat, Pause]);
            SetPalette(Colors);
            Update(checking: true, canReview: false, count: null);
            ResizeForDisplay();
        }

        internal void ResizeForDisplay()
        {
            ClientSize = new(ScaleDip(304), ScaleDip(258));
            title.Bounds = Place(58, 14, 183, 25);
            status.Bounds = Place(58, 41, 226, 35);
            CloseButton.Bounds = Place(255, 12, 34, 32);
            Review.Bounds = Place(14, 85, 276, 45);
            Workspace.Bounds = Place(14, 138, 276, 34);
            Chat.Bounds = Place(14, 173, 276, 34);
            Pause.Bounds = Place(14, 209, 276, 34);
        }

        private Rectangle Place(int x, int y, int w, int h) => new(ScaleDip(x), ScaleDip(y), ScaleDip(w), ScaleDip(h));

        internal void Update(bool checking, bool canReview, int? count)
        {
            string caption = !checking ? "Checking is paused or off" : count is int total ? SuggestionCount(total) :
                canReview ? "Ready to review" : "Focus a draft to review";
            if (status.Text != caption) status.Text = caption;
            Review.Enabled = checking && canReview;
            Pause.Text = checking ? "Pause for one hour" : "Resume checking";
        }

        internal override void SetPalette(Palette palette)
        {
            base.SetPalette(palette);
            title.ForeColor = Colors.Ink;
            status.ForeColor = Colors.Muted;
            foreach (var button in new[] { Review, Workspace, Chat, Pause, CloseButton })
                button.SetPalette(palette);
        }

        protected override void OnPaint(PaintEventArgs args)
        {
            base.OnPaint(args);
            DrawFrame(args.Graphics);
            DrawMark(args.Graphics, Place(16, 17, 32, 32), ScaleDip(10), Colors);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                heading.Dispose();
                subheading.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    private sealed class LauncherButton : Button
    {
        private readonly string glyph;
        private readonly bool primary;
        private Palette palette = Palette.For(dark: false);
        private bool hover;
        private bool pressed;

        internal LauncherButton(string text, string glyph, bool primary = false)
        {
            this.glyph = glyph;
            this.primary = primary;
            Text = text;
            Font = new Font("Segoe UI Semibold", primary ? 10 : 9.5f);
            FlatStyle = FlatStyle.Flat;
            UseVisualStyleBackColor = false;
            SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
            Cursor = Cursors.Hand;
        }

        internal void SetPalette(Palette colors) { palette = colors; BackColor = palette.Surface; Invalidate(); }

        protected override void OnMouseEnter(EventArgs args) { base.OnMouseEnter(args); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs args) { base.OnMouseLeave(args); hover = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs args) { base.OnMouseDown(args); pressed = true; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs args) { base.OnMouseUp(args); pressed = false; Invalidate(); }
        protected override void OnMouseCaptureChanged(EventArgs args) { base.OnMouseCaptureChanged(args); pressed = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs args)
        {
            Graphics g = args.Graphics;
            g.Clear(palette.Surface);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float scale = DeviceDpi / 96f;
            Color background = primary && Enabled ? (hover || pressed ? palette.AccentHover : palette.Accent) :
                hover && Enabled || primary ? palette.Hover : palette.Surface;
            Color ink = !Enabled ? palette.Muted : primary ? palette.OnAccent : palette.Ink;
            using var shell = Rounded(new Rectangle(0, 0, Width - 1, Height - 1), (int)(10 * scale));
            using var fill = new SolidBrush(background);
            g.FillPath(fill, shell);
            if (Focused && ShowFocusCues)
            {
                using var focus = new Pen(primary ? palette.OnAccent : palette.Accent, Math.Max(1, scale));
                g.DrawPath(focus, shell);
            }

            var state = g.Save();
            g.TranslateTransform(glyph == "close" ? (Width - 16 * scale) / 2 : 12 * scale, (Height - 16 * scale) / 2);
            g.ScaleTransform(scale, scale);
            DrawGlyph(g, glyph, ink);
            g.Restore(state);
            int left = (int)(40 * scale);
            if (Text.Length > 0)
                TextRenderer.DrawText(g, Text, Font, new Rectangle(left, 0, Width - left, Height), ink,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Font.Dispose();
            base.Dispose(disposing);
        }
    }

    private static string SuggestionCount(int total) => total == 1 ? "1 suggestion" : $"{total} suggestions";

    private static void DrawMark(Graphics g, Rectangle bounds, int radius, Palette colors)
    {
        using var tile = Rounded(bounds, radius);
        using var blue = new LinearGradientBrush(bounds, colors.MarkTop, colors.MarkBottom, LinearGradientMode.ForwardDiagonal);
        g.FillPath(blue, tile);
        Color ink = SystemInformation.HighContrast ? colors.OnAccent : Color.White;
        using var pen = new Pen(ink, Math.Max(2, bounds.Width * 0.088f)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        float middle = bounds.Left + bounds.Width / 2f;
        float height = bounds.Top + bounds.Height * 0.34f;
        g.DrawLine(pen, middle - bounds.Width * 0.18f, height, middle + bounds.Width * 0.18f, height);
        g.DrawLine(pen, middle, height, middle, bounds.Top + bounds.Height * 0.72f);
    }

    private static void DrawGlyph(Graphics g, string glyph, Color color)
    {
        using var pen = new Pen(color, 1.5f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
        switch (glyph)
        {
            case "check":
                g.DrawEllipse(pen, 1, 1, 14, 14);
                g.DrawLines(pen, new Point[] { new(5, 8), new(7, 10), new(11, 6) });
                break;
            case "edit":
                g.DrawLines(pen, new Point[] { new(2, 14), new(5, 13), new(14, 4), new(12, 2), new(3, 11), new(2, 14) });
                break;
            case "chat":
                g.DrawLines(pen, new Point[] { new(2, 3), new(14, 3), new(14, 11), new(8, 11), new(4, 14), new(4, 11), new(2, 11), new(2, 3) });
                break;
            case "pause":
                g.DrawLine(pen, 6, 3, 6, 13);
                g.DrawLine(pen, 10, 3, 10, 13);
                break;
            case "close":
                g.DrawLine(pen, 4, 4, 12, 12);
                g.DrawLine(pen, 4, 12, 12, 4);
                break;
        }
    }

    private static GraphicsPath Rounded(Rectangle bounds, int radius)
    {
        int arc = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
        var path = new GraphicsPath();
        if (arc < 2)
        {
            path.AddRectangle(bounds);
            return path;
        }
        var corner = new Rectangle(bounds.Location, new Size(arc, arc));
        path.AddArc(corner, 180, 90);
        corner.X = bounds.Right - arc;
        path.AddArc(corner, 270, 90);
        corner.Y = bounds.Bottom - arc;
        path.AddArc(corner, 0, 90);
        corner.X = bounds.Left;
        path.AddArc(corner, 90, 90);
        path.CloseFigure();
        return path;
    }
}
