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
    private int dragStartHeight;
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
        icon.OnInvoke(() => openPopup(icon.Bounds));
        var tile = icon.Tile;
        tile.PointerEntered += (_, _) => SetIconRevealed(true);
        tile.PointerExited += (_, _) => SetIconRevealed(false);
        tile.PointerPressed += (_, args) =>
        {
            if (press is not null || !args.GetCurrentPoint(tile).Properties.IsLeftButtonPressed)
                return;
            args.Handled = true;
            if (tile.CapturePointer(args.Pointer))
                StartPress(Cursor.Position);
        };
        tile.PointerMoved += (_, _) => MoveIcon(Cursor.Position);
        tile.PointerReleased += (_, args) =>
        {
            if (press is null || !tile.PointerCaptures.Any(pointer => pointer.PointerId == args.Pointer.PointerId))
                return;
            args.Handled = true;
            bool invoke = FinishPress();
            // Release the tile before the popup can take focus or hide the launcher.
            tile.ReleasePointerCapture(args.Pointer);
            if (invoke && icon.Visible)
                openPopup(icon.Bounds);
        };
        tile.PointerCaptureLost += (_, _) =>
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

    internal void SetTheme(bool dark) => icon.SetTheme(dark);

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

    private void PlaceIcon(Screen? display = null, int? cursorY = null)
    {
        display ??= Screen.AllScreens.FirstOrDefault(screen => screen.DeviceName == settings.Position?.Display) ??
            (editorBounds is { } editor ? Screen.FromRectangle(editor) : Screen.PrimaryScreen ?? Screen.FromPoint(Point.Empty));
        bool crossing = !display.Bounds.Contains(icon.Location);
        if (crossing)
            icon.Location = display.WorkingArea.Location;
        int dpi = crossing ? FloatingSurface.DisplayDpi(display, icon.Handle) : icon.DeviceDpi;
        int Scale(int dip) => (dip * dpi + 48) / 96;
        var expandedSize = new Size(Scale(LauncherIcon.WidthDip), Scale(LauncherIcon.RevealedHeightDip));
        int? dragTop = cursorY is int y ? FloatingPlacement.DragTop(y, dragOffsetY, dragStartHeight,
            Math.Min(expandedSize.Height, display.WorkingArea.Height)) : null;
        icon.Bounds = FloatingPlacement.DockedIcon(display.WorkingArea, expandedSize, expandedSize, Scale(14),
            settings.Position, dragTop);
    }

    private void StartPress(Point origin)
    {
        icon.SetRevealed(true, immediate: true);
        press = origin;
        dragOffsetY = icon.PointToClient(origin).Y;
        dragStartHeight = icon.ClientSize.Height;
        dragging = false;
        icon.SetPressed(true);
    }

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
        PlaceIcon(Screen.FromPoint(cursor), cursor.Y);
    }

    private bool FinishPress()
    {
        MoveIcon(Cursor.Position);
        press = null;
        icon.SetPressed(false);
        if (dragging)
        {
            var display = Screen.FromRectangle(icon.Bounds);
            settings = settings with { Position = FloatingPlacement.Remember(display.DeviceName, display.WorkingArea,
                icon.Bounds, icon.ScaleDip(14)) };
            Save();
            trace?.Invoke("FloatingLauncherMoved", Describe(icon.Bounds));
        }
        bool inside = icon.ContainsScreenPoint(Cursor.Position);
        SetIconRevealed(inside);
        return !dragging && inside;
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
