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
    private static readonly int VideoIndex = Enum.GetValues<DraftContext>().Length;
    private bool VideoMode => inline && context.SelectedIndex == VideoIndex;
    private static SolidColorBrush Paint(byte r, byte g, byte b) =>
        new(Windows.UI.Color.FromArgb(255, r, g, b));
    private static SolidColorBrush Slate => Paint(46, 52, 74);
    private readonly Button more = ActionButton("WritingMore", "More");
    private readonly TextBlock partialText = new() { TextWrapping = TextWrapping.Wrap, FontSize = 15, LineHeight = 23 };
    private ScrollViewer streamScroll = null!;
    private readonly Border divider = new() { Height = 1 };
    private readonly Grid busy = new() { ColumnSpacing = 10 };
    private readonly ProgressRing progress = new() { Width = 19, Height = 19 };
    private ActionRow footer = null!;
    private ActionRow variants = null!;
    private bool expanded, details, positioning, hadActivation;
    private Rectangle workArea, origin;
    private double dpiScale;
    private int layoutVersion;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? streamTimer;

    private void ConfigureInline(Grid layout, Grid title, ActionRow actions)
    {
        footer = actions;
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
        context.ItemsSource = Enum.GetValues<DraftContext>().Select(DraftWriting.Name).Append("Video prompt").ToArray();
        body.Padding = new(16, 10, 16, 10);
        body.Spacing = 9;
        actions.Margin = new(16, 0, 16, 12);
        more.Content = new FontIcon { Glyph = "\uE712", FontSize = 16 };
        AutomationProperties.SetName(more, "Writing options and tools");
        ToolTipService.SetToolTip(more, "Writing options and tools");
        more.Click += (_, _) => { details = !details; Refresh(); };
        prompt.PlaceholderText = "Ask TypeOn to help me write";
        changes.PlaceholderText = "Ask TypeOn to help me rewrite";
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
            foreach (var text in new[] { status, disclosure, budget, hint }) text.Foreground = Paint(192, 203, 228);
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
        foreach (var item in new UIElement[] { title, divider, streamScroll, suggestions, preview, budget,
            starters, provider, context, options, variants, status, hint, disclosure })
            body.Children.Add(item);
        foreach (var button in new[] { insert, copy, manual, ideas, connect })
            actions.Children.Add(button);
        body.SizeChanged += (_, _) => QueueFit();
        actions.SizeChanged += (_, _) => QueueFit();
        Activated += (_, args) =>
        {
            if (closed) return;
            if (args.WindowActivationState != WindowActivationState.Deactivated) { hadActivation = true; return; }
            // Only a deliberate outside press dismisses. Alt+Tab, IME, menus,
            // insertion and the original nonactivating marker are not dismissal.
            if (!hadActivation || !expanded || applying || composing is not null ||
                context.IsDropDownOpen || options.IsDropDownOpen || provider.IsDropDownOpen ||
                (GetAsyncKeyState(1) & 0x8000) == 0) return;
            var cursor = System.Windows.Forms.Cursor.Position;
            if (!new Rectangle(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height).Contains(cursor))
                EndSession();
        };
    }

    private void ResetInline()
    {
        expanded = details = hadActivation = false;
        contentScroll.ChangeView(null, 0, null, true);
    }

    private void StopInline()
    {
        layoutVersion++;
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
        hint.Visibility = Display(result);
        budget.Visibility = Display(!running && !reviewing && budget.Visibility == Visibility.Visible);
        starters.Visibility = Display(!reviewing && starters.Visibility == Visibility.Visible);
        manual.Visibility = Display(!reviewing && idle && (!empty || details));
        ideas.Visibility = Display(!reviewing && idle && empty && connected && details);
        connect.Visibility = Display(idle && (needsAccount || !connected && (!empty || details || result)));
        footer.Visibility = Display(expanded && !running && (result || details || !empty || needsAccount));
        status.Visibility = Display(!running && status.Text.Length > 0 &&
            status.Text is not ("Review and edit before inserting." or "Review and edit before copying."));
        disclosure.Visibility = Display(expanded && !running && (details || connected && (!empty || result) || VideoMode && !reviewing));
        if (VideoMode && empty && !reviewing)
            disclosure.Text = Service is { } service
                ? $"The first suggestion sends a video brief to {service.Name}."
                : "The first suggestion opens an offline example.";
        QueueFit();
    }

    private Rectangle StartInline(Rectangle anchor, Rectangle work, double scale)
    {
        if (!WorkspaceLayout.HighContrast)
        {
            uint noBorder = 0xfffffffe;
            DwmSetWindowAttribute(SurfaceHandle, 34, ref noBorder, sizeof(uint));
        }
        origin = anchor;
        workArea = work;
        dpiScale = scale;
        // Scroll only the growing text so the generating row and Stop stay reachable.
        streamScroll.MaxHeight = Math.Clamp(work.Height / scale - 120, 48, 300);
        return Place(58);
    }

    private Rectangle Place(double height) => FloatingPlacement.WritingPopover(workArea, origin,
        new((int)Math.Round(410 * dpiScale), (int)Math.Ceiling(height * dpiScale)),
        (int)Math.Round(4 * dpiScale), reviewing || partialText.Text.Length > 0, target?.Insertion?.RightToLeft == true);

    private async void ExpandInline()
    {
        int version = ++layoutVersion;
        Clip(Place(58));
        if (WorkspaceLayout.MotionEnabled) await Task.Delay(220);
        if (closed || version != layoutVersion) return;
        expanded = true;
        Refresh();
        WorkspaceLayout.Reveal(suggestions);
    }

    private void AnimateExpansion(double growth)
    {
        if (!WorkspaceLayout.MotionEnabled || growth <= 16 || Content is not Grid panel) return;
        var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(panel);
        var clip = visual.Compositor.CreateInsetClip();
        visual.Clip = clip;
        var reveal = visual.Compositor.CreateScalarKeyFrameAnimation();
        reveal.InsertKeyFrame(0, (float)growth);
        reveal.InsertKeyFrame(1, 0);
        reveal.Duration = TimeSpan.FromMilliseconds(160);
        clip.StartAnimation(nameof(clip.BottomInset), reveal);
    }

    private void QueueFit()
    {
        if (!expanded || closed || positioning) return;
        positioning = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            positioning = false;
            if (!expanded || closed) return;
            var width = Math.Min(410, workArea.Width / dpiScale);
            var available = new Windows.Foundation.Size(width, double.PositiveInfinity);
            body.Measure(available);
            footer.Measure(available);
            var next = Place(Math.Clamp(body.DesiredSize.Height + footer.DesiredSize.Height + 6, 58, 530));
            if (AppWindow.Position.X == next.X && AppWindow.Position.Y == next.Y &&
                AppWindow.Size.Width == next.Width && AppWindow.Size.Height == next.Height) return;
            if (AppWindow.Size.Height <= 62 * dpiScale && next.Y == AppWindow.Position.Y)
                AnimateExpansion((next.Height - AppWindow.Size.Height) / dpiScale);
            AppWindow.MoveAndResize(new RectInt32(next.X, next.Y, next.Width, next.Height));
            Clip(next);
        });
    }

    private void Clip(Rectangle bounds)
    {
        int diameter = Math.Min(bounds.Height, (int)Math.Round(48 * dpiScale));
        var region = CreateRoundRectRgn(0, 0, bounds.Width + 1, bounds.Height + 1, diameter, diameter);
        if (region != 0 && SetWindowRgn(SurfaceHandle, region, true) == 0) DeleteObject(region);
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

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint window, int attribute, ref uint value, int length);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("gdi32.dll")] private static extern nint CreateRoundRectRgn(int l, int t, int r, int b, int w, int h);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(nint window, nint region, bool redraw);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint value);
}
