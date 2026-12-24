using System.Drawing;
using System.Drawing.Drawing2D;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Media;
using Xaml = Microsoft.UI.Xaml;
using Controls = Microsoft.UI.Xaml.Controls;
using System.Diagnostics;
using System.Windows.Forms;
using WritingAssistant.Badge;

namespace WritingAssistant;

internal sealed partial class FloatingLauncher
{
    private sealed class LauncherIcon : Form
    {
        internal const int WidthDip = 52;
        internal const int RevealedHeightDip = 132;
        private readonly bool taskbarForQa;
        private readonly FloatingSurface surface;
        private readonly Controls.Button button;
        private readonly Controls.Border rail, face, mark, counter;
        private readonly Controls.FontIcon edit;
        private readonly Controls.ProgressRing working;
        private readonly Controls.TextBlock total;
        private readonly TranslateTransform offset = new();
        internal Controls.Grid Tile { get; }
        private readonly System.Windows.Forms.Timer motion = new() { Interval = 15 };
        private readonly LauncherActivity activity = new();
        private bool pressed;
        private bool analyzing;
        private int? count;
        private double revealAmount;
        private (bool Busy, bool Spin, int? Count)? rendered;

        internal LauncherIcon(bool taskbarForQa)
        {
            this.taskbarForQa = taskbarForQa;
            Text = "TypeOn Floating Launcher";
            AccessibleName = Text;
            AccessibleDescription = "Click for writing tools. Drag to move along the right edge.";
            StartPosition = FormStartPosition.Manual;
            FormBorderStyle = FormBorderStyle.None;
            Icon = TypeOnIcon.Large;
            ShowInTaskbar = taskbarForQa;
            TopMost = true;
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new(WidthDip, RevealedHeightDip);
            Cursor = Cursors.Hand;
            surface = new(this);
            Tile = (Controls.Grid)((Xaml.DataTemplate)Xaml.Application.Current.Resources["LauncherTileTemplate"]).LoadContent();
            rail = (Controls.Border)Tile.FindName("Rail");
            face = (Controls.Border)Tile.FindName("Face");
            face.RenderTransform = offset;
            mark = (Controls.Border)Tile.FindName("Mark");
            edit = (Controls.FontIcon)Tile.FindName("Edit");
            working = (Controls.ProgressRing)Tile.FindName("Working");
            counter = (Controls.Border)Tile.FindName("Counter");
            total = (Controls.TextBlock)Tile.FindName("Total");
            button = FloatingSurface.Identify(new Controls.Button
            {
                Content = Tile, AllowFocusOnInteraction = false, IsTabStop = false,
                Template = (Controls.ControlTemplate)Xaml.Application.Current.Resources["LauncherButtonTemplate"],
                HorizontalAlignment = Xaml.HorizontalAlignment.Stretch,
                VerticalAlignment = Xaml.VerticalAlignment.Stretch
            }, "OpenTypeOn", Text);
            AutomationProperties.SetHelpText(button, AccessibleDescription);
            surface.Root.Children.Add(button);
            motion.Tick += (_, _) => Animate();
            VisibleChanged += (_, _) => Animate();
            Animate(immediate: true);
        }

        internal void SetTheme(bool dark)
        {
            surface.SetTheme(dark);
            UpdatePressedAppearance();
            Animate(immediate: true);
        }
        internal void OnInvoke(Action action) => button.Click += (_, _) => action();

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                parameters.ExStyle |= 0x08000000 | (taskbarForQa ? 0 : 0x80); // NOACTIVATE, TOOLWINDOW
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

        protected override void OnSizeChanged(EventArgs args)
        {
            base.OnSizeChanged(args);
            UpdateSurfaceRegion();
        }

        private void UpdateSurfaceRegion()
        {
            Rectangle bounds = SurfaceBounds;
            if (bounds.Width < 1 || bounds.Height < 1)
                return;
            using var path = SurfaceOutline(bounds);
            var region = new Region(path);
            region.Intersect(bounds);
            Region = region;
        }

        private static int RestingWidth(int width) => Math.Max(1, (int)Math.Round(width * 0.05));

        // Resize the visible region so the hover strip stays put while the card opens inward.
        private Rectangle SurfaceBounds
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

        private GraphicsPath SurfaceOutline(Rectangle bounds)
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
            UpdatePressedAppearance();
        }

        private void UpdatePressedAppearance()
        {
            bool contrast = WorkspaceLayout.HighContrast;
            mark.Opacity = pressed && !contrast ? 0.65 : 1;
            mark.BorderThickness = new Xaml.Thickness(pressed && contrast ? 2 : 0);
        }

        internal bool SetActivity(int? suggestions, bool pending, bool textChanged, bool reset, bool draftFocused)
        {
            int? nextCount = suggestions is > 0 ? suggestions : null;
            bool changed = analyzing != pending;
            if (!changed && nextCount == count && !textChanged && !reset && !draftFocused)
                return false;
            count = nextCount;
            analyzing = pending;
            if (reset)
                activity.Reset();
            if (textChanged)
                activity.ObserveEdit(Stopwatch.GetElapsedTime(0));
            else if (draftFocused)
                activity.ObserveDraftFocus(Stopwatch.GetElapsedTime(0));
            Animate();
            return changed;
        }

        internal bool Revealed { get; private set; }

        internal void SetRevealed(bool value, bool immediate = false)
        {
            if (Revealed == value && (!immediate || revealAmount == (value ? 1 : 0)))
                return;
            Revealed = value;
            if (value && count is not null && revealAmount == 1)
                return;
            Animate(immediate);
        }

        private void Animate(bool immediate = false)
        {
            var now = Stopwatch.GetElapsedTime(0);
            bool motionEnabled = WorkspaceLayout.MotionEnabled;
            var frame = activity.Frame(now, Visible, Revealed || count is not null, analyzing, motionEnabled, immediate);
            if (!Visible)
            {
                // Keep the activity clock current without rebuilding a hidden
                // window region or invalidating XAML while review is opening.
                motion.Stop();
                working.IsActive = false;
                rendered = null;
                return;
            }
            string label = frame.Busy ? $"{Text}, analyzing text" : count is int n ? $"{Text}, {SuggestionCount(n)}" : Text;
            if (AccessibleName != label)
            {
                AccessibleName = label;
                AutomationProperties.SetName(button, label);
            }
            if (frame.Reveal != revealAmount)
            {
                revealAmount = frame.Reveal;
                UpdateSurfaceRegion();
            }
            offset.X = (WidthDip - RestingWidth(WidthDip)) * (1 - revealAmount);
            rail.Visibility = FloatingSurface.Display(revealAmount == 0);
            face.Visibility = FloatingSurface.Display(revealAmount > 0);
            bool busy = frame.AnalysisPhase.HasValue;
            bool spin = busy && motionEnabled && !activity.IsTyping(now);
            if (rendered != (busy, spin, count))
            {
                rendered = (busy, spin, count);
                counter.Visibility = FloatingSurface.Display(count.HasValue);
                total.Text = count is > 99 ? "99+" : count?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "";
                working.IsActive = spin;
                edit.Visibility = FloatingSurface.Display(!spin);
                edit.Glyph = busy ? "\uE712" : "\uE70F";
            }
            // WinUI owns the ring animation. Avoid polling while waiting for the checker.
            bool continuous = spin && frame.Busy && revealAmount == 1;
            if (!continuous && frame.NextUpdate > TimeSpan.Zero)
                motion.Interval = Math.Max(15, (int)Math.Ceiling(frame.NextUpdate.TotalMilliseconds));
            motion.Enabled = !continuous && frame.NextUpdate > TimeSpan.Zero;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !IsDisposed)
            {
                motion.Dispose();
                surface.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    private static string SuggestionCount(int total) => total == 1 ? "1 suggestion" : $"{total} suggestions";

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
