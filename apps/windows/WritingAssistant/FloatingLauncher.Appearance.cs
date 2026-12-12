using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Diagnostics;
using System.Windows.Forms;
using WritingAssistant.Badge;

namespace WritingAssistant;

internal sealed partial class FloatingLauncher
{
    private sealed record Palette(Color Surface, Color Line, Color Ink, Color Muted, Color OnAccent, Color MarkTop, Color MarkBottom)
    {
        internal static Palette For(bool dark) => SystemInformation.HighContrast
            ? new(SystemColors.Window, SystemColors.WindowText, SystemColors.WindowText, SystemColors.GrayText, SystemColors.HighlightText,
                SystemColors.Highlight, SystemColors.Highlight)
            : dark ? new(Color.FromArgb(27, 33, 46), Color.FromArgb(65, 75, 95), Color.FromArgb(241, 245, 252),
                Color.FromArgb(170, 183, 204), Color.White, Color.FromArgb(78, 126, 247), Color.FromArgb(43, 78, 200))
            : new(Color.FromArgb(250, 252, 255), Color.FromArgb(213, 223, 238), Color.FromArgb(24, 34, 53),
                Color.FromArgb(77, 93, 119), Color.White, Color.FromArgb(76, 127, 252), Color.FromArgb(38, 76, 200));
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
                if (radius > 0)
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
            UpdateSurfaceRegion();
        }

        protected virtual Rectangle SurfaceBounds => ClientRectangle;

        protected void UpdateSurfaceRegion()
        {
            Rectangle bounds = SurfaceBounds;
            if (bounds.Width < 1 || bounds.Height < 1)
                return;
            using var path = SurfaceOutline(bounds);
            var previous = Region;
            var region = new Region(path);
            region.Intersect(bounds);
            Region = region;
            previous?.Dispose();
        }

        protected virtual GraphicsPath SurfaceOutline(Rectangle bounds) => Rounded(bounds, ScaleDip(radius));

        protected void DrawFrame(Graphics graphics)
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle bounds = SurfaceBounds;
            bounds.Size -= new Size(1, 1);
            using var outline = SurfaceOutline(bounds);
            using var border = new Pen(Colors.Line, Math.Max(1, ScaleDip(1)));
            graphics.DrawPath(border, outline);
        }
    }

    private sealed class LauncherIcon : LauncherSurface
    {
        internal const int WidthDip = 52;
        internal const int IconHeightDip = 48;
        internal const int RevealedHeightDip = 132;
        private readonly Font countFont = new("Segoe UI", 8, FontStyle.Bold);
        private readonly Font nameFont = new("Segoe UI Semibold", 10);
        private readonly System.Windows.Forms.Timer motion = new() { Interval = 15 };
        private readonly Windows.UI.ViewManagement.UISettings system = new();
        private readonly LauncherActivity activity = new();
        private bool pressed;
        private bool analyzing;
        private bool showingCard;
        private bool showingAnalysis;
        private int? count;
        private long revealStarted;
        private long analysisStarted;
        private double revealAmount;
        private double revealFrom;

        internal LauncherIcon(bool taskbarForQa) : base("TypeOn Floating Launcher", 0, taskbarForQa)
        {
            ClientSize = new(WidthDip, RevealedHeightDip);
            AccessibleRole = AccessibleRole.PushButton;
            AccessibleDescription = "Hover to reveal TypeOn. Click for controls. Drag to adjust its position along the right edge.";
            Cursor = Cursors.Hand;
            motion.Tick += (_, _) => Animate();
            VisibleChanged += (_, _) => Animate();
        }

        private static int RestingWidth(int width) => Math.Max(1, (int)Math.Round(width * 0.05));

        // Resize the visible region so the hover strip stays put while the card opens inward.
        protected override Rectangle SurfaceBounds
        {
            get
            {
                int width = Math.Min(ClientSize.Width, ScaleDip(WidthDip));
                int height = Math.Min(ClientSize.Height, ScaleDip(RevealedHeightDip));
                int restWidth = RestingWidth(width);
                int shownWidth = restWidth + (int)Math.Round((width - restWidth) * revealAmount);
                return new(width - shownWidth, 0, shownWidth, height);
            }
        }

        protected override GraphicsPath SurfaceOutline(Rectangle bounds)
        {
            // Only the inward side rounds off. The screen edge remains one continuous hover target.
            int radius = Math.Min(ScaleDip(14), bounds.Width);
            bounds.Width += radius;
            return Rounded(bounds, radius);
        }

        internal bool ContainsScreenPoint(Point screenPoint)
        {
            Point point = PointToClient(screenPoint);
            return SurfaceBounds.Contains(point) && Region?.IsVisible(point) != false;
        }

        internal void SetPressed(bool value)
        {
            if (pressed == value)
                return;
            pressed = value;
            Invalidate();
        }

        internal bool SetActivity(int? suggestions, bool pending, bool textChanged, bool reset)
        {
            int? nextCount = suggestions is > 0 ? suggestions : null;
            bool changed = analyzing != pending;
            if (!changed && nextCount == count && !textChanged && !reset)
                return false;
            count = nextCount;
            analyzing = pending;
            if (reset)
            {
                activity.Reset();
                analysisStarted = 0;
            }
            if (textChanged)
                activity.ObserveEdit(Stopwatch.GetElapsedTime(0));
            Animate();
            return changed;
        }

        internal bool Revealed { get; private set; }

        internal void SetRevealed(bool value, bool immediate = false)
        {
            if (Revealed == value && !immediate)
                return;
            Revealed = value;
            Animate(immediate);
        }

        private bool MotionEnabled => system.AnimationsEnabled && !SystemInformation.HighContrast;

        private void Animate(bool immediate = false)
        {
            bool animate = Visible && MotionEnabled;
            var now = Stopwatch.GetElapsedTime(0);
            var remaining = activity.Remaining(now);
            if (Visible && (analyzing || activity.IsTyping(now)))
            {
                if (analysisStarted == 0)
                    analysisStarted = Stopwatch.GetTimestamp();
            }
            else if (!Visible || analysisStarted != 0 && Stopwatch.GetElapsedTime(analysisStarted).TotalMilliseconds >= 320)
                analysisStarted = 0;

            showingAnalysis = analysisStarted != 0;
            string label = showingAnalysis ? $"{Text}, analyzing text" : count is int total ? $"{Text}, {SuggestionCount(total)}" : Text;
            if (AccessibleName != label)
                AccessibleName = label;
            bool show = Visible && (Revealed || count is not null || showingAnalysis || remaining > TimeSpan.Zero);
            if (show != showingCard)
            {
                showingCard = show;
                revealFrom = revealAmount;
                revealStarted = Stopwatch.GetTimestamp();
            }
            double progress = revealStarted != 0 && animate && !immediate
                ? Math.Min(1, Stopwatch.GetElapsedTime(revealStarted).TotalMilliseconds / (show ? 220 : 180)) : 1;
            double target = show ? 1 : 0;
            double next = progress == 1 ? target : revealFrom + (target - revealFrom) * (1 - Math.Pow(1 - progress, 3));
            if (next != revealAmount)
            {
                revealAmount = next;
                UpdateSurfaceRegion();
            }
            if (progress == 1)
                revealStarted = 0;

            motion.Interval = animate && (revealStarted != 0 || showingAnalysis) ? 15 : showingAnalysis ? 90 :
                Math.Max(15, (int)Math.Ceiling(remaining.TotalMilliseconds));
            motion.Enabled = Visible && (revealStarted != 0 || showingAnalysis || remaining > TimeSpan.Zero);
            Invalidate();
        }

        private float AnalysisPhase => analysisStarted != 0 && MotionEnabled
            ? (float)(Stopwatch.GetElapsedTime(analysisStarted).TotalMilliseconds / 680 % 1) : 0;

        protected override void OnPaint(PaintEventArgs args)
        {
            base.OnPaint(args);
            var g = args.Graphics;
            Rectangle surface = SurfaceBounds;
            int iconWidth = surface.Right;
            if (revealAmount == 0)
            {
                using var strip = new SolidBrush(Colors.Muted);
                g.FillRectangle(strip, surface);
                return;
            }

            DrawFrame(g);
            var slide = g.Save();
            g.TranslateTransform(surface.Left, 0);
            int padding = ScaleDip(pressed ? 10 : 8);
            int iconRowHeight = Math.Min(Height, ScaleDip(IconHeightDip));
            int tile = Math.Min(iconWidth, iconRowHeight) - padding * 2;
            if (tile > 0)
            {
                var mark = new Rectangle((iconWidth - tile) / 2, (iconRowHeight - tile) / 2, tile, tile);
                DrawMark(g, mark, ScaleDip(8), Colors, analysisStarted != 0 ? AnalysisPhase : null);
            }
            int detailsHeight = Math.Min(Height, ScaleDip(RevealedHeightDip)) - iconRowHeight;
            int labelHeight = Math.Min(detailsHeight, ScaleDip(54));
            if (labelHeight > 0)
                DrawVerticalName(g, iconWidth, iconRowHeight, labelHeight);

            int bubbleHeight = ScaleDip(22);
            if (count is int total && detailsHeight >= labelHeight + bubbleHeight)
            {
                string value = total > 99 ? "99+" : total.ToString(System.Globalization.CultureInfo.InvariantCulture);
                int width = Math.Min(iconWidth, ScaleDip(total > 99 ? 30 : 24));
                var bubble = new Rectangle((iconWidth - width) / 2, iconRowHeight + labelHeight, width, bubbleHeight);
                using var shape = Rounded(bubble, bubbleHeight / 2);
                using var fill = new SolidBrush(SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(176, 31, 55));
                g.FillPath(fill, shape);
                TextRenderer.DrawText(g, value, countFont, bubble,
                    SystemInformation.HighContrast ? SystemColors.HighlightText : Color.White,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.PreserveGraphicsTranslateTransform);
            }
            g.Restore(slide);
        }

        private void DrawVerticalName(Graphics graphics, int width, int top, int height)
        {
            var state = graphics.Save();
            graphics.TranslateTransform(width / 2f, top);
            graphics.RotateTransform(90);
            graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var ink = new SolidBrush(Colors.Ink);
            using var format = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap,
                Trimming = StringTrimming.EllipsisCharacter,
            };
            graphics.DrawString("TypeOn", nameFont, ink, new RectangleF(0, -width / 2f, height, width), format);
            graphics.Restore(state);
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

    private static string SuggestionCount(int total) => total == 1 ? "1 suggestion" : $"{total} suggestions";

    private static void DrawMark(Graphics g, Rectangle bounds, int radius, Palette colors, float? loading = null)
    {
        using var tile = Rounded(bounds, radius);
        using var blue = new LinearGradientBrush(bounds, colors.MarkTop, colors.MarkBottom, LinearGradientMode.ForwardDiagonal);
        g.FillPath(blue, tile);
        Color ink = SystemInformation.HighContrast ? colors.OnAccent : Color.White;
        if (loading is float phase)
        {
            float y = bounds.Top + bounds.Height / 2f;
            for (int index = 0; index < 3; index++)
            {
                float wave = (float)(1 + Math.Cos((phase - index / 4f) * Math.PI * 2)) / 2;
                float size = bounds.Width * (0.09f + 0.05f * wave);
                float x = bounds.Left + bounds.Width * (0.27f + index * 0.23f);
                using var dot = new SolidBrush(Color.FromArgb(140 + (int)(115 * wave), ink));
                g.FillEllipse(dot, x - size / 2, y - size / 2, size, size);
            }
            return;
        }
        using var pen = new Pen(ink, Math.Max(2, bounds.Width * 0.088f)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        float middle = bounds.Left + bounds.Width / 2f;
        float height = bounds.Top + bounds.Height * 0.34f;
        g.DrawLine(pen, middle - bounds.Width * 0.18f, height, middle + bounds.Width * 0.18f, height);
        g.DrawLine(pen, middle, height, middle, bounds.Top + bounds.Height * 0.72f);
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
