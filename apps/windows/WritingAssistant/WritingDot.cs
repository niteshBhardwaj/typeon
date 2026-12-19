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
using WritingAssistant.Focus;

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

    private Action? open;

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
        hoverTimer.Interval = TimeSpan.FromMilliseconds(80);
        hoverTimer.IsRepeating = false;
        bool syntheticHover = false, prepared = false;
        var display = Decorate(pencil, value =>
        {
            expanded = value;
            trace?.Policy(value ? "WritingDotExpanded" : "WritingDotCollapsed");
            ClipCircle();
            if (value) hoverTimer.Start();
            else
            {
                syntheticHover = false;
                prepared = false;
                if (initialChecks == 0) hoverTimer.Stop();
            }
        });
        // The island can miss the first move while it is being attached.
        // Reconcile the hit area briefly on show, then rely on pointer events.
        hoverTimer.Tick += (_, _) =>
        {
            if (!Visible || IsDisposed) return;
            if (initialChecks > 0) initialChecks--;
            if (PointerOverMarker())
            {
                if (!expanded)
                {
                    syntheticHover = true;
                    display(true);
                    return;
                }
                if (!prepared) prepare();
                prepared = true;
                initialChecks = 0;
            }
            else if (syntheticHover)
            {
                display(false);
            }
            if (initialChecks > 0 || syntheticHover) hoverTimer.Start();
        };
        VisibleChanged += (_, _) =>
        {
            if (Visible) return;
            initialChecks = 0;
            hoverTimer.Stop();
            display(false);
        };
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
        var resting = new Vector3(1f / 3, 1f / 3, 1);
        visual.Scale = resting;
        void Theme()
        {
            var palette = InlineCardPalette.For(button.ActualTheme == ElementTheme.Dark);
            disk.Background = new SolidColorBrush(InlineCardPalette.ToXamlColor(palette.Accent));
            icon.Foreground = new SolidColorBrush(InlineCardPalette.ToXamlColor(palette.OnAccent));
        }
        button.ActualThemeChanged += (_, _) => Theme();
        Theme();
        // Button handles pointer input internally. Observe handled events as
        // well, including a move delivered after the island first appears.
        button.AddHandler(UIElement.PointerEnteredEvent, new PointerEventHandler((_, _) => Expand(true)), true);
        button.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, _) => Expand(true)), true);
        button.AddHandler(UIElement.PointerExitedEvent, new PointerEventHandler((_, _) => Expand(false)), true);
        button.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler((_, _) => Expand(false)), true);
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

    internal static Rectangle Placement(Rectangle bounds, nint hwnd, bool rtl)
    {
        var display = Forms.Screen.FromRectangle(bounds);
        var scale = FloatingSurface.DisplayDpi(display, hwnd) / 96d;
        int pixels = (int)Math.Round(32 * scale);
        int gap = (int)Math.Ceiling(3 * scale);
        var work = display.WorkingArea;
        int x = rtl ? bounds.Right + gap : bounds.Left - pixels - gap;
        int y = bounds.Top + (int)(3 * scale);
        if (x < work.Left || x + pixels > work.Right)
        {
            // No writable gutter. Float above the field, never on top of
            // the first character or the host's placeholder.
            x = rtl ? bounds.Right - pixels : bounds.Left;
            y = bounds.Top - pixels - gap;
        }
        var result = new Rectangle(x, y, pixels, pixels);
        return work.Contains(result) && bounds.IntersectsWith(work) ? result : Rectangle.Empty;
    }

    internal void ShowAt(Rectangle position, bool dark, Action onClick)
    {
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
        hoverTimer.Start();
    }

    private bool PointerOverMarker()
    {
        if (IsDisposed || !IsHandleCreated) return false;
        var point = Forms.Cursor.Position;
        if (Region?.IsVisible(PointToClient(point)) != true) return false;
        var hit = WindowFromPoint(point);
        return hit == Handle || IsChild(Handle, hit);
    }

    private void ClipCircle()
    {
        if (size <= 0 || IsDisposed) return;
        int diameter = (int)Math.Round(size * (expanded ? 30 : 12) / 32d);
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

    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Point point);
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
