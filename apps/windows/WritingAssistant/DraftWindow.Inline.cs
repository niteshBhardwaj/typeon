using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using WritingAssistant.Badge;
using WritingAssistant.Engine;
using static WritingAssistant.FloatingSurface;
using Rectangle = System.Drawing.Rectangle;

namespace WritingAssistant;

internal sealed partial class DraftWindow
{
    private readonly bool inline;
    private bool VideoMode => Context == DraftContext.Video;
    private static SolidColorBrush Paint(byte r, byte g, byte b) =>
        new(Windows.UI.Color.FromArgb(255, r, g, b));
    private static SolidColorBrush Slate => new(InlineCardPalette.WritingSurface);
    private readonly Button more = ActionButton("WritingMore", "More");
    private readonly TextBlock partialText = new() { TextWrapping = TextWrapping.Wrap, FontSize = 15, LineHeight = 23 };
    private ScrollViewer streamScroll = null!;
    private readonly Border divider = new() { Height = 1 };
    private readonly Grid busy = new() { ColumnSpacing = 10 };
    private readonly ProgressRing progress = new() { Width = 19, Height = 19 };
    private readonly StackPanel footer = new() { Spacing = 4 };
    private readonly TextBlock pasteWarning = Label("WritingPasteWarning");
    private readonly TextBlock keyboardHint = Label("WritingKeyboardHint");
    private ActionRow variants = null!;
    private bool expanded, details, positioning, hadActivation;
    private Rectangle workArea, origin;
    private Rectangle? flowField;
    private double dpiScale;
    private int layoutVersion;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? streamTimer;

    private void ConfigureInline(Grid layout, Grid title, ActionRow actions)
    {
        layout.Children.Remove(actions);
        Grid.SetRow(footer, 1);
        pasteWarning.Text = "Paste may replace your clipboard. It won’t submit the field.";
        pasteWarning.Margin = new Thickness(16, 4, 16, 2);
        footer.Children.Add(pasteWarning);
        footer.Children.Add(actions);
        layout.Children.Add(footer);
        streamScroll = WorkspaceLayout.Scroll(partialText);
        AutomationProperties.SetAutomationId(streamScroll, "WritingStreamScroll");
        AutomationProperties.SetName(streamScroll, "Draft in progress");
        AutomationProperties.SetAutomationId(partialText, "WritingPartial");
        AutomationProperties.SetName(partialText, "Draft in progress");
        AutomationProperties.SetLiveSetting(busy, AutomationLiveSetting.Polite);
        AutomationProperties.SetName(busy, "Generating...");
        body.Children.Clear();
        title.Children.Clear();
        input.Children.Clear();
        variants = (ActionRow)output.Children[2];
        output.Children.Clear();
        followUp.Children.Clear();
        actions.Children.Clear();
        body.Padding = new(16, 10, 16, 16);
        body.Spacing = 8;
        keyboardHint.FontSize = 12;
        keyboardHint.Text = "Ctrl+Enter to submit  ·  Enter for a new line";
        actions.Margin = new(16, 0, 16, 12);
        more.Content = new FontIcon { Glyph = "\uE712", FontSize = 16 };
        AutomationProperties.SetName(more, "Writing options and tools");
        ToolTipService.SetToolTip(more, "Writing options and tools");
        more.Click += (_, _) => { details = !details; Refresh(); };
        prompt.PlaceholderText = "Ask TypeOn to help me write";
        changes.PlaceholderText = "Ask TypeOn to help me rewrite";
        changes.AcceptsReturn = true;
        preview.Header = null;
        preview.MinHeight = 64;
        preview.MaxHeight = 255;
        preview.FontSize = 15;
        foreach (var box in new[] { prompt, changes, preview })
        {
            if (box != preview) box.MinHeight = 38;
            box.Padding = new(4, 7, 4, 7);
            if (WorkspaceLayout.HighContrast) continue;
            box.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            box.Foreground = Paint(240, 243, 255);
            box.PlaceholderForeground = Paint(190, 199, 224);
            box.BorderThickness = new(0);
        }
        if (!WorkspaceLayout.HighContrast)
        {
            foreach (var primary in new[] { insert, submit, revise })
            {
                primary.Background = Paint(166, 199, 255);
                primary.Foreground = Paint(19, 39, 74);
                primary.BorderThickness = new(0);
            }
            divider.Background = Paint(70, 77, 99);
            partialText.Foreground = Paint(240, 243, 255);
            foreach (var text in new[] { status, disclosure, budget, hint, keyboardHint, pasteWarning }) text.Foreground = Paint(202, 212, 235);
        }
        foreach (Button chip in suggestions.Children)
        {
            chip.HorizontalAlignment = HorizontalAlignment.Left;
            chip.CornerRadius = new(12);
            chip.Padding = new(12, 6, 12, 6);
            if (WorkspaceLayout.HighContrast) continue;
            chip.BorderBrush = Paint(83, 92, 118);
            chip.BorderThickness = new(1);
            chip.Foreground = Paint(224, 231, 253);
            chip.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }
        suggestions.Spacing = 7;
        title.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        title.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        foreach (var item in new FrameworkElement[] { prompt, changes, busy, submit, revise, more, close, stop })
        {
            Grid.SetColumn(item, item == more ? 2 : item == close || item == stop ? 3 :
                item == submit || item == revise ? 1 : 0);
            item.VerticalAlignment = VerticalAlignment.Center;
            title.Children.Add(item);
        }
        foreach (var button in new[] { submit, revise, close, more, stop })
        {
            button.Width = button.Height = 34;
            button.MinWidth = 0;
            button.Padding = new(0);
            button.CornerRadius = new(17);
        }
        foreach (var button in new[] { submit, revise })
        {
            AutomationProperties.SetName(button, button == submit ? "Draft" : "Revise");
            button.Content = new FontIcon { Glyph = "\uE74A", FontSize = 16 };
        }
        stop.Content = new FontIcon { Glyph = "\uE71A", FontSize = 13 };
        AutomationProperties.SetName(stop, "Stop generating");
        ToolTipService.SetToolTip(stop, "Stop generating (Esc)");
        busy.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        busy.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        var generating = new TextBlock { Text = "Generating...", VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(generating, 1);
        busy.Children.Add(progress);
        busy.Children.Add(generating);
        foreach (var item in new UIElement[] { title, keyboardHint, divider, streamScroll, suggestions, preview, budget,
            starters, provider, context, options, variants, status, hint, disclosure })
            body.Children.Add(item);
        foreach (var button in new[] { insert, copy, manual, ideas, connect })
            actions.Children.Add(button);
        body.SizeChanged += (_, _) => QueueFit();
        footer.SizeChanged += (_, _) => QueueFit();
        Activated += (_, args) =>
        {
            if (closed) return;
            if (args.WindowActivationState != WindowActivationState.Deactivated)
            {
                hadActivation = true;
                outsideDeactivation = null;
                return;
            }
            // Only a deliberate outside press dismisses. Alt+Tab, IME, menus,
            // insertion and the original nonactivating marker are not dismissal.
            if (EmptyWriter && target?.Insertion?.Snapshot.IsChromeComposer == true)
                CheckEmptyHandoff(target);
            if (!CanDismissOutside()) return;
            if ((GetAsyncKeyState(1) & 0x8000) != 0)
            {
                target?.Trace("DraftOutsidePress");
                EndSession();
            }
            else outsideDeactivation = Environment.TickCount64;
        };
    }

    private async void CheckEmptyHandoff(DraftDestination session)
    {
        await Task.Delay(300);
        if (ReferenceEquals(target, session) && EmptyWriter && composing is null &&
            session.Insertion is { } insertion && FloatingLauncher.IsForeground(insertion.Snapshot.Field.Window.Handle))
        {
            session.Trace("DraftReturnedToEditor");
            EndSession();
        }
    }

    private void ResetInline()
    {
        expanded = details = hadActivation = false;
        contentScroll.ChangeView(null, 0, null, true);
    }

    private void StopInline()
    {
        if (captureHook != 0) UnhookWinEvent(captureHook);
        layoutVersion++;
        captureHook = 0;
        captureCallback = null;
        outsideDeactivation = null;

        expanded = false;
        progress.IsActive = false;
        ClearReveal();
    }

    private void RefreshInline(bool empty, bool connected, bool idle)
    {
        bool running = pending is not null;
        bool showTools = details && !running;
        bool result = reviewing && !running;
        prompt.Visibility = Display(!running && !reviewing);
        changes.Visibility = Display(result);
        changes.IsReadOnly = !connected || !idle;
        changes.PlaceholderText = connected ? "Ask TypeOn to help me rewrite" : "Your draft";
        changes.IsTabStop = connected;
        submit.Visibility = Display(!reviewing && connected && !empty && idle);
        revise.Visibility = Display(result && connected && changes.Text.Length > 0);
        close.Visibility = more.Visibility = Display(!running);
        more.IsEnabled = idle;
        busy.Visibility = Display(running);
        progress.IsActive = running && WorkspaceLayout.MotionEnabled;
        divider.Visibility = Display(expanded && (!running || partialText.Text.Length > 0));
        streamScroll.Visibility = Display(running && partialText.Text.Length > 0);
        preview.Visibility = Display(result);
        suggestions.Visibility = Display(expanded && !reviewing && empty && idle);
        if (!details && suggestions.Children.Count > 2) suggestions.Children[2].Visibility = Visibility.Collapsed;
        else if (suggestions.Children[2] is Button third) third.Visibility = Display(third.Tag is not null);
        options.Visibility = Display(showTools && !reviewing && connected);
        context.Visibility = Display(showTools && !reviewing);
        provider.Visibility = Display(showTools && providers.Count > 1);
        variants.Visibility = Display(showTools && result);
        bool paste = result && insert.Visibility == Visibility.Visible && target?.Insertion?.Paste == true;
        pasteWarning.Visibility = Display(paste);
        hint.Visibility = Display(result && (!paste || !insert.IsEnabled));
        keyboardHint.Visibility = Display(connected && idle && (!reviewing && !empty || result && changes.Text.Length > 0));
        budget.Visibility = Display(!running && !reviewing && budget.Visibility == Visibility.Visible);
        starters.Visibility = Display(!reviewing && starters.Visibility == Visibility.Visible);
        manual.Visibility = Display(!reviewing && idle && (!empty || details));
        ideas.Visibility = Display(!reviewing && idle && empty && connected && details);
        connect.Visibility = Display(idle && (needsAccount || !connected && (!empty || details || result)));
        footer.Visibility = Display(expanded && !running && (result || details || !empty || needsAccount));
        status.Visibility = Display(!running && status.Text.Length > 0 &&
            status.Text is not ("Review and edit before inserting." or "Review and edit before copying."));
        disclosure.Visibility = Display(expanded && !running && (details || connected && (!empty || result) || VideoMode && !reviewing));
        if (builtInVideoStarters && empty && !reviewing)
            disclosure.Text = Service is { } service
                ? $"The first suggestion sends a video brief to {service.Name}." +
                  (details ? " AI suggestions share only the writing category and language." : "")
                : "The first suggestion opens an offline example.";
        QueueFit();
    }

    // Prepare templates without activating the window, attaching a destination
    // or consulting a provider. The real session still measures its own content.
    internal void PrepareInlineLayout(bool dark)
    {
        if (!inline || !closed) return;
        SetTheme(dark);
        body.Measure(new Windows.Foundation.Size(410, double.PositiveInfinity));
    }

    private Rectangle StartInline(Rectangle anchor, Rectangle work, double scale, Rectangle? editorBounds)
    {
        // SetBorderAndTitleBar(false, false) can leave a classic raised
        // dialog frame on fixed-size windows. Remove it before first paint.
        const int style = -16, extended = -20;
        const uint caption = 0x00C00000, popup = 0x80000000, edge = 0x100, noRedirection = 0x00200000;
        uint current = GetWindowLongW(SurfaceHandle, style);
        if ((current & (caption | popup)) != popup)
            SetWindowLongW(SurfaceHandle, style, (current & ~caption) | popup);
        uint extra = GetWindowLongW(SurfaceHandle, extended) & ~edge;
        SetWindowLongW(SurfaceHandle, extended, transparentCard ? extra | noRedirection : extra);
        SetWindowPos(SurfaceHandle, 0, 0, 0, 0, 0, 0x37); // FRAMECHANGED, no activation, move, resize or z-order change
        if (transparentCard)
        {
            var margins = new FrameMargins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            DwmExtendFrameIntoClientArea(SurfaceHandle, ref margins);
        }
        uint disableTransitions = 1;
        DwmSetWindowAttribute(SurfaceHandle, 3, ref disableTransitions, sizeof(uint));
        if (!WorkspaceLayout.HighContrast)
        {
            // The XAML surface owns the only rounded edge.
            uint corners = transparentCard ? 1u : 2u;
            DwmSetWindowAttribute(SurfaceHandle, 33, ref corners, sizeof(uint));
            uint noBorder = 0xfffffffe;
            DwmSetWindowAttribute(SurfaceHandle, 34, ref noBorder, sizeof(uint));
        }
        origin = anchor;
        flowField = target?.Insertion?.Snapshot.IsFlowComposer == true ? editorBounds : null;
        workArea = work;
        dpiScale = scale;
        preview.MaxHeight = Math.Clamp(work.Height / scale - 260, 80, 255);
        // Scroll only the growing text so the generating row and Stop stay reachable.
        streamScroll.MaxHeight = Math.Clamp(work.Height / scale - 120, 48, 300);
        // Size the opaque window before activation. A second resize used to move
        // the focused input when opening upwards and expose the HWND background.
        expanded = true;
        Refresh();
        return MeasureInline();
    }

    private Rectangle Place(double height)
    {
        var size = new System.Drawing.Size((int)Math.Round(410 * dpiScale), (int)Math.Ceiling(height * dpiScale));
        // The marker already includes 16 DIPs on either side of its center.
        int gap = (int)Math.Round((origin.Height > 1 ? 2 : 6) * dpiScale);
        bool rtl = target?.Insertion?.RightToLeft == true;
        return flowField is { Width: > 0, Height: > 0 } field
            ? FloatingPlacement.FlowPopover(workArea, field, origin, size, gap, rtl)
            : FloatingPlacement.WritingPopover(workArea, origin, size, gap, reviewing || partialText.Text.Length > 0, rtl);
    }

    private Rectangle MeasureInline()
    {
        var width = Math.Min(410, workArea.Width / dpiScale);
        var available = new Windows.Foundation.Size(width, double.PositiveInfinity);
        body.Measure(available);
        footer.Measure(available);
        return Place(Math.Clamp(body.DesiredSize.Height + footer.DesiredSize.Height + 6, 58, 530));
    }

    private void QueueFit()
    {
        if (!expanded || closed || positioning) return;
        positioning = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            positioning = false;
            if (!expanded || closed) return;
            var next = MeasureInline();
            if (AppWindow.Position.X == next.X && AppWindow.Position.Y == next.Y &&
                AppWindow.Size.Width == next.Width && AppWindow.Size.Height == next.Height) return;
            AppWindow.MoveAndResize(new RectInt32(next.X, next.Y, next.Width, next.Height));
        });
    }

    // A transparent compositor backdrop lets XAML blend its rounded edge
    // directly with the editor. A GDI window region has only binary coverage.
    private bool transparentCard;
    private void ConfigureCardSurface(Grid layout)
    {
        try
        {
            SystemBackdrop = new CardBackdrop();
            layout.CornerRadius = new(20);
            transparentCard = true;
        }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Fall back to the window manager's antialiased corners.
            SystemBackdrop = null;
        }
    }

    private sealed class CardBackdrop : SystemBackdrop
    {
        // WinUI's dispatcher and the OS composition dispatcher are distinct.
        // Keep the controller alive for the lifetime of the UI thread.
        [ThreadStatic] private static Windows.System.DispatcherQueueController? controller;
        private readonly Windows.UI.Composition.Compositor compositor;
        private readonly Windows.UI.Composition.CompositionColorBrush brush;

        internal CardBackdrop()
        {
            if (Windows.System.DispatcherQueue.GetForCurrentThread() is null && controller is null)
            {
                Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(new QueueOptions(), out var pointer));
                try { controller = Windows.System.DispatcherQueueController.FromAbi(pointer); }
                finally { Marshal.Release(pointer); }
            }
            compositor = new();
            brush = compositor.CreateColorBrush(Microsoft.UI.Colors.Transparent);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct QueueOptions
        {
            public int Size = 12, ThreadType = 2, ApartmentType = 2; // current thread, STA
            public QueueOptions() { }
        }

        [DllImport("CoreMessaging.dll")]
        private static extern int CreateDispatcherQueueController(QueueOptions options, out nint controller);

        protected override void OnTargetConnected(Microsoft.UI.Composition.ICompositionSupportsSystemBackdrop target, XamlRoot root)
        {
            base.OnTargetConnected(target, root);
            target.SystemBackdrop = brush;
        }

        protected override void OnTargetDisconnected(Microsoft.UI.Composition.ICompositionSupportsSystemBackdrop target)
        {
            target.SystemBackdrop = null;
            base.OnTargetDisconnected(target);
        }
    }

    private void RevealCard(Rectangle bounds)
    {
        var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(Content);
        visual.StopAnimation(nameof(visual.Opacity));
        visual.StopAnimation(nameof(visual.Scale));
        visual.Opacity = 1;
        visual.Scale = System.Numerics.Vector3.One;
        if (!transparentCard || !WorkspaceLayout.MotionEnabled) return;

        var compositor = visual.Compositor;
        var easing = compositor.CreateCubicBezierEasingFunction(new(0.2f, 0.8f), new(0.2f, 1));
        // Animate from the edge nearest the pencil without moving the HWND
        // or changing keyboard focus, layout or the final hit targets.
        visual.CenterPoint = new((float)Math.Clamp((origin.Left + origin.Width / 2 - bounds.Left) / dpiScale,
            0, bounds.Width / dpiScale), bounds.Bottom <= origin.Top ? (float)(bounds.Height / dpiScale) : 0, 0);
        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, 0.12f);
        fade.InsertKeyFrame(1, 1, easing);
        fade.Duration = TimeSpan.FromMilliseconds(140);
        var settle = compositor.CreateVector3KeyFrameAnimation();
        settle.InsertKeyFrame(0, new(0.985f, 0.985f, 1));
        settle.InsertKeyFrame(1, System.Numerics.Vector3.One, easing);
        settle.Duration = TimeSpan.FromMilliseconds(170);
        visual.StartAnimation(nameof(visual.Opacity), fade);
        visual.StartAnimation(nameof(visual.Scale), settle);
    }

    // Coalesce tokens on the UI thread. Partial output is read-only and
    // never becomes eligible for insertion until the final response validates.
    private Action<string> BeginReveal(CancellationTokenSource run)
    {
        var buffer = new System.Text.StringBuilder();
        int displayed = 0;
        streamTimer = DispatcherQueue.CreateTimer();
        streamTimer.Interval = TimeSpan.FromMilliseconds(60);
        streamTimer.Tick += (_, _) =>
        {
            if (pending != run || closed || !target.Permitted()) return;
            string text;
            lock (buffer)
            {
                if (buffer.Length == displayed) return;
                displayed = buffer.Length;
                text = buffer.ToString();
            }
            bool atEnd = streamScroll.ScrollableHeight - streamScroll.VerticalOffset < 3;
            partialText.Text = text;
            streamScroll.Visibility = divider.Visibility = Visibility.Visible;
            QueueFit();
            if (atEnd && WorkspaceLayout.MotionEnabled)
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    if (pending == run && !closed && streamScroll.ScrollableHeight > 0)
                        streamScroll.ChangeView(null, streamScroll.ScrollableHeight, null, true);
                });
        };
        streamTimer.Start();
        return delta =>
        {
            lock (buffer)
                if (!run.IsCancellationRequested && delta.Length <= 4096 - buffer.Length) buffer.Append(delta);
        };
    }

    private void ClearReveal()
    {
        streamTimer?.Stop();
        streamTimer = null;
        partialText.Text = "";
        streamScroll.ChangeView(null, 0, null, true);
        streamScroll.Visibility = Visibility.Collapsed;
    }

    [DllImport("user32.dll")] private static extern uint GetWindowLongW(nint hwnd, int index);
    [DllImport("user32.dll")] private static extern uint SetWindowLongW(nint hwnd, int index, uint value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
    [StructLayout(LayoutKind.Sequential)]
    private struct FrameMargins { public int Left, Right, Top, Bottom; }
    [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(nint window, ref FrameMargins margins);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint window, int attribute, ref uint value, int length);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
}
