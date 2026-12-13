using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using TypeOn.Preferences;
using WritingAssistant.Badge;

namespace WritingAssistant;

internal sealed partial class FloatingLauncher : IDisposable
{
    private readonly string path;
    private readonly LauncherIcon icon;
    private readonly Action<Rectangle> openPopup;
    private readonly Action<string, string?>? trace;
    private Settings settings;
    private Point? press;
    private int dragOffsetY;
    private bool dragging;
    private Rectangle? editorBounds;

    internal FloatingLauncher(string path, Action<Rectangle> openPopup,
        Action<string, string?>? trace, bool taskbarForQa)
    {
        this.path = path;
        this.openPopup = openPopup;
        this.trace = trace;
        try { settings = PreferenceFiles.Read<Settings>(path) ?? new(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            settings = new();
        }
        icon = new(taskbarForQa);
        icon.MouseEnter += (_, _) => SetIconRevealed(true);
        icon.MouseLeave += (_, _) => SetIconRevealed(false);
        icon.MouseDown += StartPress;
        icon.MouseMove += MovePress;
        icon.MouseUp += FinishPress;
        icon.MouseCaptureChanged += (_, _) =>
        {
            if (press is null)
                return;
            press = null;
            icon.SetPressed(false);
            if (icon.Visible)
            {
                PlaceIcon();
                SetIconRevealed(icon.ContainsScreenPoint(Cursor.Position));
            }
        };
        icon.DpiChanged += (_, _) => icon.BeginInvoke(() =>
        {
            if (!icon.IsDisposed && press is null && icon.Visible)
                PlaceIcon();
        });
    }

    internal bool Enabled => settings.Enabled;
    internal Rectangle Anchor
    {
        get
        {
            if (!icon.Visible)
                PlaceIcon();
            return icon.Bounds;
        }
    }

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
            icon.Hide();
            icon.SetRevealed(false, immediate: true);
            trace?.Invoke("FloatingLauncherHidden", null);
        }
    }

    internal void SetTheme(bool dark) => icon.SetPalette(Palette.For(dark));

    internal void Update(int? count, bool analyzing, bool textChanged, bool resetActivity, bool draftFocused)
    {
        if (icon.SetActivity(count, analyzing, textChanged, resetActivity, draftFocused))
            trace?.Invoke(analyzing ? "FloatingAnalysisStarted" : "FloatingAnalysisFinished", null);
    }

    internal void SetEditorBounds(Rectangle? bounds)
    {
        if (editorBounds == bounds)
            return;
        editorBounds = bounds;
        if (settings.Position is null && icon.Visible && press is null)
            PlaceIcon();
    }

    private void SetIconRevealed(bool value)
    {
        if (press is not null || !icon.Visible || icon.Revealed == value)
            return;
        icon.SetRevealed(value);
    }

    internal void RefreshPlacement()
    {
        if (!icon.IsDisposed && icon.Visible && press is null)
            PlaceIcon();
    }

    private void PlaceIcon(Screen? display = null, int? dragTop = null)
    {
        display ??= Screen.AllScreens.FirstOrDefault(screen => screen.DeviceName == settings.Position?.Display) ??
            (editorBounds is { } editor ? Screen.FromRectangle(editor) : Screen.PrimaryScreen ?? Screen.FromPoint(Point.Empty));
        if (!display.Bounds.Contains(icon.Location))
            icon.Location = display.WorkingArea.Location;
        var expandedSize = new Size(icon.ScaleDip(LauncherIcon.WidthDip), icon.ScaleDip(LauncherIcon.RevealedHeightDip));
        icon.Bounds = FloatingPlacement.DockedIcon(display.WorkingArea, expandedSize, expandedSize, icon.ScaleDip(14),
            settings.Position, dragTop);
    }

    private void StartPress(object? sender, MouseEventArgs args)
    {
        if (args.Button != MouseButtons.Left)
            return;
        var origin = icon.PointToScreen(args.Location);
        icon.SetRevealed(true, immediate: true);
        press = origin;
        dragOffsetY = args.Y;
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
        }
        PlaceIcon(Screen.FromPoint(cursor), cursor.Y - dragOffsetY);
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
        else if (icon.ContainsScreenPoint(Cursor.Position))
            openPopup(icon.Bounds);
        SetIconRevealed(icon.ContainsScreenPoint(Cursor.Position));
    }

    internal static bool IsForeground(nint window) => GetForegroundWindow() == window;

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
        icon.Dispose();
    }

    private static string Describe(Rectangle bounds) => $"{bounds.X},{bounds.Y},{bounds.Width},{bounds.Height}";

    private sealed record Settings(bool Enabled = true, FloatingPosition? Position = null);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();
}
