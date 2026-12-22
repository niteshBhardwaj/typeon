using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Hosting;
using System.Numerics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;
using WritingAssistant.Badge;

namespace WritingAssistant;

// The island never takes activation from the editor. The visible region is
// clipped to the dot so the transparent corners can't intercept text clicks.
internal sealed class WritingDot : Forms.Form
{
    private readonly FloatingSurface surface;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer hoverTimer;
    private readonly Button pencil = new() { Padding = new(0), MinWidth = 0, MinHeight = 0,
        BorderThickness = new(0), HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Stretch, IsTabStop = false, AllowFocusOnInteraction = false };
    private bool expanded;
    private int initialChecks;
    private int size;
    private int visibilityVersion;

    private Action? open;

    internal void SetHint(string hint)
    {
        ToolTipService.SetToolTip(pencil, hint);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(pencil, hint);
    }

    internal WritingDot(Action prepare, FocusTrace? trace)
    {
        Text = AccessibleName = "Write with TypeOn";
        FormBorderStyle = Forms.FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = Forms.FormStartPosition.Manual;
        AutoScaleMode = Forms.AutoScaleMode.None;
        surface = new FloatingSurface(this);
        surface.Root.Children.Add(pencil);
        FloatingSurface.Identify(pencil, "ExternalWritingDot", "Write with TypeOn");
        hoverTimer = pencil.DispatcherQueue.CreateTimer();
        hoverTimer.IsRepeating = false;
        bool prepared = false;
        var display = Decorate(pencil, value =>
        {
            expanded = value;
            trace?.Policy(value ? "WritingDotExpanded" : "WritingDotCollapsed");
            ClipCircle();
            if (!value) prepared = false;
            SchedulePointerCheck();
        });
        // The XAML island can miss entry even after attachment. Keep a slow
        // fallback only while the dot is visible. Normal pointer events are immediate.
        hoverTimer.Tick += (_, _) =>
        {
            if (!Visible || IsDisposed) return;
            if (initialChecks > 0) initialChecks--;
            if (initialChecks == 4)
            {
                // Showing a tool window doesn't guarantee it won the hit test.
                var center = new Point(Left + Width / 2, Top + Height / 2);
                if (!OwnsPoint(center))
                    SetWindowPos(Handle, -1, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
                trace?.Policy(OwnsPoint(center) ? "WritingDotHittable" : "WritingDotObscured");
            }
            bool over = PointerOverMarker();
            if (over)
            {
                if (!expanded)
                {
                    display(true);
                    return;
                }
                if (!prepared) prepare();
                prepared = true;
                initialChecks = 0;
            }
            else if (expanded && pencil.FocusState == Microsoft.UI.Xaml.FocusState.Unfocused)
            {
                display(false);
            }
            SchedulePointerCheck();
        };
        VisibleChanged += (_, _) =>
        {
            if (Visible) return;
            initialChecks = 0;
            hoverTimer.Stop();
            display(false);
        };
        // Press is the activation boundary. WinUI can consume the pointer
        // before Click when a XAML island transitions from hover to capture.
        // Keep Click for keyboard and UI Automation. The owner coalesces them.
        pencil.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, args) =>
        {
            if (args.GetCurrentPoint(pencil).Properties.IsLeftButtonPressed)
                open?.Invoke();
        }), true);
        pencil.ClickMode = ClickMode.Press;
        pencil.Click += (_, _) => open?.Invoke();
    }

    internal static Action<bool> Decorate(Button button, Action<bool>? expand = null)
    {
        button.Template = (ControlTemplate)Microsoft.UI.Xaml.Application.Current.Resources["LauncherButtonTemplate"];
        bool showing = false;
        var icon = new FontIcon { Glyph = "\uE70F", FontSize = 15, Visibility = Visibility.Collapsed };
        var disk = new Border { Width = 30, Height = 30, CornerRadius = new(16), Child = icon,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        button.Content = disk;
        var visual = ElementCompositionPreview.GetElementVisual(disk);
        visual.CenterPoint = new Vector3(15, 15, 0);
        float restScale = expand is null ? 1f / 3 : 12f / 30;
        var resting = new Vector3(restScale, restScale, 1);
        visual.Scale = resting;
        void Theme()
        {
            var palette = InlineCardPalette.For(button.ActualTheme == ElementTheme.Dark);
            disk.Background = new SolidColorBrush(InlineCardPalette.ToXamlColor(WorkspaceLayout.HighContrast
                ? palette.Accent : Color.FromArgb(37, 99, 235)));
            icon.Foreground = new SolidColorBrush(InlineCardPalette.ToXamlColor(WorkspaceLayout.HighContrast ? palette.OnAccent : Color.White));
        }
        button.ActualThemeChanged += (_, _) => Theme();
        Theme();
        // Button handles pointer input internally. Observe handled events as
        // well, including a move delivered after the island first appears.
        button.AddHandler(UIElement.PointerEnteredEvent, new PointerEventHandler((_, _) => Expand(true)), true);
        button.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, _) => Expand(true)), true);
        // Resizing the external island can synthesize an exit during hover.
        // Its physical hit-test timer owns collapse. The desk has no timer.
        if (expand is null)
        {
            button.AddHandler(UIElement.PointerExitedEvent, new PointerEventHandler((_, _) => Expand(false)), true);
            button.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler((_, _) => Expand(false)), true);
        }
        button.GotFocus += (_, _) => Expand(true);
        button.LostFocus += (_, _) => Expand(false);
        return Expand;
        void Expand(bool show)
        {
            if (show == showing) return;
            showing = show;
            expand?.Invoke(show);
            icon.Visibility = FloatingSurface.Display(show);
            var scale = show ? Vector3.One : resting;
            if (!WorkspaceLayout.MotionEnabled)
            {
                visual.StopAnimation("Scale");
                visual.Scale = scale;
                return;
            }
            var transition = visual.Compositor.CreateVector3KeyFrameAnimation();
            transition.InsertKeyFrame(1, scale);
            transition.Duration = TimeSpan.FromMilliseconds(125);
            visual.StartAnimation("Scale", transition);
        }
    }

    internal void SetTheme(bool dark) => surface.SetTheme(dark);

    internal static Rectangle Placement(Rectangle bounds, nint hwnd, bool rtl, bool blankWebEditor, bool flow, bool video, Rectangle? caret)
    {
        var display = Forms.Screen.FromPoint(FloatingPlacement.WritingStart(caret ?? bounds, rtl));
        var work = display.WorkingArea;
        if (flow)
        {
            if (!GetWindowRect(hwnd, out var window)) return Rectangle.Empty;
            work.Intersect(Rectangle.FromLTRB(window.Left, window.Top, window.Right, window.Bottom));
            return FloatingPlacement.FlowMarker(work, bounds, FloatingSurface.DisplayDpi(display, hwnd), rtl, video, caret);
        }
        if (caret is { } line)
        {
            var near = FloatingPlacement.CaretMarker(work, line, FloatingSurface.DisplayDpi(display, hwnd), rtl);
            if (!near.IsEmpty) return near;
        }
        return FloatingPlacement.WritingMarker(work, bounds,
            FloatingSurface.DisplayDpi(display, hwnd), rtl, blankWebEditor);
    }

    internal void ShowAt(Rectangle position, bool dark, Action onClick)
    {
        visibilityVersion++;
        open = onClick;
        if (position.IsEmpty) { Hide(); return; }
        if (Bounds != position)
        {
            Bounds = position;
            size = position.Width;
            ClipCircle();
        }
        if (Visible) return;
        SetTheme(dark);
        ShowWindow(Handle, 8); // SW_SHOWNA. Form.Show can activate an island.
        SetWindowPos(Handle, -1, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
        initialChecks = 5;
        SchedulePointerCheck();
    }

    private static bool Pressed => GetAsyncKeyState(Forms.SystemInformation.MouseButtonsSwapped ? 2 : 1) < 0;

    // Focus invalidation can arrive before the island's PointerPressed handler.
    // Keep this hit target in place for the matching release, without retaining
    // the editor capability or letting a delayed hide affect a new marker.
    internal async void HideAfterPress(Action? hidden)
    {
        if (IsDisposed || !Visible) return;
        int version = ++visibilityVersion;
        if (Pressed && PointerOverMarker())
        {
            await WaitForReleaseAsync();
            if (IsDisposed || version != visibilityVersion) return;
        }
        Hide();
        hidden?.Invoke();
    }

    internal async Task<bool> WaitForReleaseAsync()
    {
        if (!Pressed) return true; // Keyboard, automation, or an already completed click.
        long start = Environment.TickCount64;
        while (Pressed)
        {
            if (IsDisposed || Environment.TickCount64 - start > 2000) return false;
            await Task.Delay(12);
        }
        return !IsDisposed && Bounds.Contains(Forms.Cursor.Position);
    }

    private void SchedulePointerCheck()
    {
        if (IsDisposed || !Visible) return;
        hoverTimer.Interval = TimeSpan.FromMilliseconds(expanded || initialChecks > 0 ? 80 : 200);
        hoverTimer.Start();
    }

    private bool PointerOverMarker()
    {
        if (IsDisposed || !IsHandleCreated) return false;
        var point = Forms.Cursor.Position;
        return Bounds.Contains(point) && Region?.IsVisible(PointToClient(point)) == true && OwnsPoint(point);
    }

    private bool OwnsPoint(Point point)
    {
        var hit = WindowFromPoint(point);
        return hit == Handle || IsChild(Handle, hit);
    }

    private void ClipCircle()
    {
        if (size <= 0 || IsDisposed) return;
        int diameter = (int)Math.Round(size * (expanded ? 30 : 24) / 32d);
        int inset = (size - diameter) / 2;
        using var path = new GraphicsPath();
        path.AddEllipse(inset, inset, diameter, diameter);
        var old = Region;
        Region = new Region(path);
        old?.Dispose();
    }

    protected override bool ShowWithoutActivation => true;
    protected override Forms.CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.ExStyle |= 0x08000080; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
            return parameters;
        }
    }

    protected override void WndProc(ref Forms.Message message)
    {
        if (message.Msg == 0x21) { message.Result = 3; return; }
        if (message.Msg == 0x46 && message.LParam != 0)
        {
            int flagsOffset = 2 * IntPtr.Size + 4 * sizeof(int); // WINDOWPOS.flags
            Marshal.WriteInt32(message.LParam, flagsOffset,
                Marshal.ReadInt32(message.LParam, flagsOffset) | 0x0010 | 0x0200);
        }
        base.WndProc(ref message);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out WindowRect bounds);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern bool IsChild(nint parent, nint child);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            hoverTimer.Stop();
            surface.Dispose();
        }
        base.Dispose(disposing);
    }
}
