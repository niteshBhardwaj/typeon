using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using TypeOn.Preferences;
using Windows.UI.ViewManagement;
using WritingAssistant.Badge;

namespace WritingAssistant;

internal sealed partial class FloatingLauncher : IDisposable
{
    private readonly string path;
    private readonly LauncherIcon icon;
    private readonly LauncherPanel panel;
    private readonly System.Windows.Forms.Timer animation = new() { Interval = 15 };
    private readonly UISettings system = new();
    private readonly Action<string, string?>? trace;
    private Settings settings;
    private Point? press;
    private Point dragOffset;
    private bool dragging;
    private bool expanded;
    private bool mouseDown;
    private nint panelForeground;
    private long animationStart;
    private double fromOpacity;
    private Rectangle panelBounds;
    private Point travel;
    private Rectangle? editorBounds;

    internal FloatingLauncher(string path, Action review, Action workspace, Action chat, Action pause,
        Action<string, string?>? trace, bool taskbarForQa)
    {
        this.path = path;
        this.trace = trace;
        try { settings = PreferenceFiles.Read<Settings>(path) ?? new(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            settings = new();
        }
        icon = new(taskbarForQa);
        panel = new(taskbarForQa);
        OnAction(panel.Review, review);
        OnAction(panel.Workspace, workspace);
        OnAction(panel.Chat, chat);
        OnAction(panel.Pause, pause);
        panel.CloseButton.Click += (_, _) => SetExpanded(false);
        animation.Tick += (_, _) => Animate();
        icon.MouseDown += StartPress;
        icon.MouseMove += MovePress;
        icon.MouseUp += FinishPress;
        icon.MouseCaptureChanged += (_, _) =>
        {
            press = null;
            icon.SetPressed(false);
        };
        icon.DpiChanged += (_, _) => icon.BeginInvoke(() =>
        {
            if (!icon.IsDisposed && press is null && icon.Visible)
                PlaceIcon();
        });

        void OnAction(Button button, Action action) => button.Click += (_, _) =>
        {
            SetExpanded(false, immediate: true);
            action();
        };
    }

    internal bool Enabled => settings.Enabled;

    internal void SetEnabled(bool enabled)
    {
        settings = settings with { Enabled = enabled };
        Save();
    }

    internal void SetVisible(bool visible)
    {
        if (visible == icon.Visible)
            return;
        if (visible)
        {
            PlaceIcon();
            icon.Show();
            PlaceIcon();
            trace?.Invoke("FloatingLauncherShown", Describe(icon.Bounds));
        }
        else
        {
            SetExpanded(false, immediate: true);
            icon.Hide();
            trace?.Invoke("FloatingLauncherHidden", null);
        }
    }

    internal void SetTheme(bool dark)
    {
        var colors = Palette.For(dark);
        icon.SetPalette(colors);
        panel.SetPalette(colors);
    }

    internal void Update(bool checking, bool canReview, int? count)
    {
        icon.SetCount(count is > 0 ? count : null);
        panel.Update(checking, canReview, count);
    }

    internal void SetEditorBounds(Rectangle? bounds)
    {
        if (editorBounds == bounds)
            return;
        editorBounds = bounds;
        if (settings.Position is null && icon.Visible && press is null)
            PlaceIcon();
    }

    private void PlaceIcon()
    {
        Screen display = settings.Position is null && editorBounds is { } editor ? Screen.FromRectangle(editor) :
            Screen.AllScreens.FirstOrDefault(screen => screen.DeviceName == settings.Position?.Display) ??
                Screen.PrimaryScreen ?? Screen.FromPoint(Point.Empty);
        if (!display.Bounds.Contains(icon.Location))
            icon.Location = new(display.WorkingArea.Left + 18, display.WorkingArea.Top + 18);
        var size = new Size(icon.ScaleDip(LauncherIcon.WidthDip), icon.ScaleDip(LauncherIcon.HeightDip));
        Rectangle work = display.WorkingArea;
        Rectangle area = settings.Position is null && editorBounds is { } field ? Rectangle.Intersect(work, field) : Rectangle.Empty;
        int margin = icon.ScaleDip(14);
        icon.Bounds = area.Width >= size.Width + margin * 2 && area.Height >= size.Height + margin * 2
            ? FloatingPlacement.Icon(area, size, margin, new(display.DeviceName, 1, 1))
            : FloatingPlacement.Icon(work, size, margin, settings.Position);
    }

    private void StartPress(object? sender, MouseEventArgs args)
    {
        if (args.Button != MouseButtons.Left)
            return;
        press = icon.PointToScreen(args.Location);
        dragOffset = args.Location;
        dragging = false;
        icon.SetPressed(true);
        icon.Capture = true;
    }

    private void MovePress(object? sender, MouseEventArgs args) => MoveIcon(Cursor.Position);

    private void MoveIcon(Point cursor)
    {
        if (press is not { } origin)
            return;
        int threshold = icon.ScaleDip(5);
        if (!dragging && Math.Abs(cursor.X - origin.X) < threshold && Math.Abs(cursor.Y - origin.Y) < threshold)
            return;
        if (!dragging)
        {
            dragging = true;
            SetExpanded(false, immediate: true);
        }
        Screen display = Screen.FromPoint(cursor);
        var size = new Size(icon.ScaleDip(LauncherIcon.WidthDip), icon.ScaleDip(LauncherIcon.HeightDip));
        icon.Bounds = FloatingPlacement.Drag(display.WorkingArea,
            new(new Point(cursor.X - dragOffset.X, cursor.Y - dragOffset.Y), size), icon.ScaleDip(14));
    }

    private void FinishPress(object? sender, MouseEventArgs args)
    {
        if (args.Button != MouseButtons.Left || press is null)
            return;
        MoveIcon(icon.PointToScreen(args.Location));
        press = null;
        icon.SetPressed(false);
        icon.Capture = false;
        if (dragging)
        {
            var display = Screen.FromRectangle(icon.Bounds);
            settings = settings with { Position = FloatingPlacement.Remember(display.DeviceName, display.WorkingArea,
                icon.Bounds, icon.ScaleDip(14)) };
            Save();
            trace?.Invoke("FloatingLauncherMoved", Describe(icon.Bounds));
        }
        else if (icon.ClientRectangle.Contains(args.Location))
        {
            SetExpanded(!expanded);
        }
    }

    private void SetExpanded(bool open, bool immediate = false)
    {
        if (open)
        {
            var display = Screen.FromRectangle(icon.Bounds);
            if (!display.Bounds.Contains(panel.Location))
                panel.Location = icon.Location;
            panel.ResizeForDisplay();
            Rectangle work = display.WorkingArea;
            panelBounds = FloatingPlacement.Panel(work, icon.Bounds, panel.Size, icon.ScaleDip(10));
            var offsetBounds = FloatingPlacement.Drag(work, new Rectangle(panelBounds.Location + new Size(
                Math.Sign(icon.Left - panelBounds.Left) * icon.ScaleDip(8), icon.ScaleDip(4)), panel.Size), 0);
            travel = new(offsetBounds.X - panelBounds.X, offsetBounds.Y - panelBounds.Y);
            panelForeground = GetForegroundWindow();
            mouseDown = PointerDown();
            if (!panel.Visible)
                panel.Opacity = immediate || !MotionEnabled ? 1 : 0.04;
            panel.Location = panelBounds.Location;
            panel.Show();
            trace?.Invoke("FloatingPanelOpened", Describe(panelBounds));
        }
        else if (expanded)
        {
            trace?.Invoke("FloatingPanelClosed", null);
        }

        expanded = open;
        if (!panel.Visible)
            return;
        fromOpacity = panel.Opacity;
        animationStart = immediate || !MotionEnabled ? 0 : Stopwatch.GetTimestamp();
        animation.Interval = 15;
        Animate();
        if (panel.Visible)
            animation.Start();
    }

    private void Animate()
    {
        if (expanded)
        {
            bool pressed = PointerDown();
            nint foreground = GetForegroundWindow();
            if ((foreground != panelForeground && foreground != panel.Handle && foreground != icon.Handle) || pressed && !mouseDown &&
                !panel.Bounds.Contains(Cursor.Position) && !icon.Bounds.Contains(Cursor.Position))
            {
                SetExpanded(false);
                return;
            }
            mouseDown = pressed;
            if (animationStart == 0 && fromOpacity == 1)
            {
                animation.Interval = 45;
                return;
            }
        }

        if (animationStart != 0 && !MotionEnabled)
            animationStart = 0;
        double t = animationStart == 0 ? 1 : Math.Min(1,
            Stopwatch.GetElapsedTime(animationStart).TotalMilliseconds / (expanded ? 175 : 120));
        double eased = 1 - Math.Pow(1 - t, 3);
        double opacity = fromOpacity + ((expanded ? 1 : 0.04) - fromOpacity) * eased;
        panel.Opacity = opacity;
        panel.Location = panelBounds.Location + new Size((int)Math.Round(travel.X * (1 - opacity)),
            (int)Math.Round(travel.Y * (1 - opacity)));
        if (t < 1)
            return;
        animationStart = 0;
        if (!expanded)
        {
            panel.Hide();
            animation.Stop();
        }
        else if (fromOpacity < 1)
        {
            fromOpacity = 1;
            animation.Interval = 45;
            trace?.Invoke("FloatingPanelSettled", null);
        }
    }

    private bool MotionEnabled => system.AnimationsEnabled && !SystemInformation.HighContrast;

    internal static bool IsForeground(nint window) => GetForegroundWindow() == window;

    private static bool PointerDown() => GetAsyncKeyState(1) < 0 || GetAsyncKeyState(2) < 0;

    private void Save()
    {
        try { PreferenceFiles.Save(path, settings); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            trace?.Invoke("FloatingLauncherPreferenceUnavailable", error.GetType().Name);
        }
    }

    public void Dispose()
    {
        animation.Dispose();
        panel.Dispose();
        icon.Dispose();
    }

    private static string Describe(Rectangle bounds) => $"{bounds.X},{bounds.Y},{bounds.Width},{bounds.Height}";

    private sealed record Settings(bool Enabled = true, FloatingPosition? Position = null);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern short GetAsyncKeyState(int button);
}
