using System.Diagnostics;
using Interop.UIAutomationClient;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace WritingAssistant.TestEditor;

internal sealed partial class LatencyFixture
{
    private async Task RunCardWorkload(string output, int owner)
    {
        Text = "TypeOn Review Latency Editor";
        editor.Text = "We was ready. Use teh other box.";
        Activate();
        editor.Focus();
        editor.Select(editor.TextLength, 0);
        await Task.Delay(1000);
        nint host = Handle;
        EnsureForeground(host);
        GetCursorPos(out Point cursor);
        try
        {
            await WaitForReadyLauncher(host, owner);
            ClickLauncher(host, owner);
            nint review = await WaitForReview(owner);
            await Task.Delay(350);
            EnsureForeground(review);
            Rectangle area = ReviewContentArea(review);
            var startingPacing = DesktopProbe.GetPacing();
            byte[] reference = CopyGlyph(area);
            TextBoundary[] boundaries;
            try { boundaries = FindTextBoundaries(area.Width, reference); }
            catch (InvalidOperationException)
            {
                using var diagnostic = new Bitmap(area.Width, area.Height);
                using var graphics = Graphics.FromImage(diagnostic);
                graphics.CopyFromScreen(area.Location, Point.Empty, area.Size);
                diagnostic.Save(output + ".reference.png", ImageFormat.Png);
                throw;
            }
            using var desktop = DesktopProbe.TryOpen(area);
            SendEscape(review);
            await WaitForEditor(host);
            if (reference.AsSpan().SequenceEqual(CopyGlyph(area)))
                throw new InvalidOperationException("The review card content did not change the sampled pixels.");

            var rows = new List<CardSample>();
            for (int index = 1; index <= 24; index++)
            {
                await Task.Delay(650);
                await WaitForReadyLauncher(host, owner);
                desktop?.Drain();
                var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var input = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
                var sampling = StartSampler(() =>
                {
                    ready.SetResult();
                    return MeasureReview(host, owner, area, reference, boundaries, desktop, input.Task.GetAwaiter().GetResult());
                });
                await ready.Task;
                long click;
                try { click = ClickLauncher(host, owner, time => input.SetResult(time)); }
                finally { input.TrySetCanceled(); }
                var visible = await sampling;
                bool opened = visible.Readable is not null || ReviewWindow(owner) != 0;
                if (opened)
                {
                    SendEscape(await WaitForReview(owner));
                    await WaitForEditor(host);
                }
                else
                    EnsureForeground(host);
                rows.Add(new(index, click, visible.Readable, visible.Settled, visible.Coalesced, opened));
            }
            CardPacing? pacing = null;
            if (desktop is not null)
            {
                // DXGI allows one duplication of an output per process.
                desktop.Dispose();
                try { pacing = await RunCardPacing(host, owner); }
                catch (Exception error) { File.WriteAllText(output + ".pacing-error", error.ToString()); }
            }
            File.WriteAllText(output, JsonSerializer.Serialize(
                new { timestamp = DateTimeOffset.Now, timestampQpc = Stopwatch.GetTimestamp(), frequency = Stopwatch.Frequency,
                    probe = desktop is null ? "GDI observation" : "DXGI desktop presentation",
                    pacingStart = startingPacing, pacingEnd = DesktopProbe.GetPacing(), pacing, samples = rows },
                new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
        }
        finally
        {
            nint foreground = ForegroundRoot();
            if (foreground == host || foreground == ReviewWindow(owner))
                SetCursorPos(cursor.X, cursor.Y);
        }
    }

    private static Task<T> StartSampler<T>(Func<T> sample) => Task.Factory.StartNew(() =>
    {
        // Keep the observer ready to collect the first real frame even when checking workers are busy.
        Thread.CurrentThread.Priority = ThreadPriority.AboveNormal;
        return sample();
    }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private static async Task WaitForReadyLauncher(nint host, int owner) =>
        await WaitForReviewTarget(host, owner, requireLauncher: true);

    private static async Task WaitForReviewTarget(nint host, int owner, bool requireLauncher)
    {
        for (int attempt = 0; attempt < 100; attempt++)
        {
            EnsureForeground(host);
            if (FindVisibleWindow("TypeOn Inline Underline", owner) != 0 &&
                (!requireLauncher || LauncherTarget(owner) is not null))
                return;
            await Task.Delay(25);
        }
        throw new InvalidOperationException(requireLauncher
            ? "The launcher did not become clickable with the synthetic draft marked."
            : "The synthetic draft was not marked before the review shortcut.");
    }

    // During reveal the window already has its full width, but the active
    // region may still be a narrow strip at the edge of the screen.
    private static (nint Window, Point Center)? LauncherTarget(int owner)
    {
        nint launcher = FindVisibleWindow("TypeOn Floating Launcher", owner);
        if (launcher == 0 || !GetWindowRect(launcher, out var bounds))
            return null;
        var point = new Point((bounds.Left + bounds.Right) / 2, (bounds.Top + bounds.Bottom) / 2);
        return GetAncestor(WindowFromPoint(point), 2) == launcher ? (launcher, point) : null;
    }

    private static long ClickLauncher(nint host, int owner, Action<long>? onClick = null)
    {
        EnsureForeground(host);
        if (LauncherTarget(owner) is not { } target || !SetCursorPos(target.Center.X, target.Center.Y))
            throw new InvalidOperationException("The floating launcher is covered.");

        // SendInput takes physical buttons. Keep down and up paired even if
        // Windows changes the primary button while the probe is running.
        bool swapped = SystemInformation.MouseButtonsSwapped;
        Input[] click = [new() { MouseFlags = swapped ? 8u : 2u }, new() { MouseFlags = swapped ? 16u : 4u }];
        EnsureForeground(host);
        if (!GetCursorPos(out var actual) || actual != target.Center || GetAncestor(WindowFromPoint(actual), 2) != target.Window)
            throw new InvalidOperationException("The floating launcher or pointer moved before the click.");
        long time = Stopwatch.GetTimestamp();
        onClick?.Invoke(time);
        if (SendInput((uint)click.Length, click, Marshal.SizeOf<Input>()) != click.Length)
            throw new InvalidOperationException("The synthetic launcher click was not delivered.");
        return time;
    }

    private static (long? Readable, long? Settled, uint Coalesced) MeasureReview(
        nint host, int owner, Rectangle area, byte[] reference, TextBoundary[] boundaries, DesktopProbe? desktop, long click)
    {
        using var image = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(image);
        byte[] pixels = desktop?.Pixels ?? new byte[reference.Length];
        long? readable = null;
        uint coalesced = 0;
        while (Stopwatch.GetElapsedTime(click).TotalMilliseconds < 1000)
        {
            nint foreground = ForegroundRoot();
            nint review = ReviewWindow(owner);
            if (foreground != host && foreground != review)
                throw new InvalidOperationException("A different app took focus during the review measurement.");
            long capturedAt;
            if (desktop is not null)
            {
                if (desktop.Next() is not { } frame || frame.Time < click)
                    continue;
                capturedAt = frame.Time;
                coalesced += frame.Accumulated > 0 ? frame.Accumulated - 1 : 0;
            }
            else
            {
                if (review == 0 || foreground != review || ReviewContentArea(review) != area)
                {
                    Thread.Sleep(1);
                    continue;
                }
                CopyGlyph(area, image, graphics, pixels);
                capturedAt = Stopwatch.GetTimestamp();
            }
            if (MatchesColors(reference, pixels))
                return (readable ?? capturedAt, capturedAt, coalesced);
            if (boundaries.Count(edge => Contrast(pixels, edge.Dark, edge.Light) >= 4.5)
                >= Math.Ceiling(boundaries.Length * 0.9))
            {
                readable ??= capturedAt;
                // The compositor can choose different text antialiasing after keyboard focus moves.
                if (desktop is not null)
                    return (readable, null, coalesced);
            }
        }
        return (readable, null, coalesced);
    }

    private static bool MatchesColors(byte[] reference, byte[] pixels)
    {
        for (int index = 0; index < reference.Length; index += 4)
            if (ColorAt(reference, index) != ColorAt(pixels, index))
                return false;
        return true;
    }

    private static readonly double[] LinearLight = Enumerable.Range(0, 256).Select(channel =>
    {
        double value = channel / 255.0;
        return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
    }).ToArray();

    private static TextBoundary[] FindTextBoundaries(int width, byte[] pixels)
    {
        var edges = new List<TextBoundary>();
        for (int offset = 0; offset + 12 < pixels.Length; offset += 4)
        {
            if (offset / 4 % width >= width - 3)
                continue;
            if (Contrast(pixels, offset, offset + 12) >= 4.5)
                edges.Add(new(offset, offset + 12));
            else if (Contrast(pixels, offset + 12, offset) >= 4.5)
                edges.Add(new(offset + 12, offset));
        }
        if (edges.Count < 30)
            throw new InvalidOperationException("The reference suggestion did not contain enough distinguishable text.");
        return edges.ToArray();
    }

    private static double Contrast(byte[] pixels, int dark, int light)
    {
        double Luminance(int offset) =>
            0.2126 * LinearLight[pixels[offset + 2]] + 0.7152 * LinearLight[pixels[offset + 1]]
            + 0.0722 * LinearLight[pixels[offset]];
        return (Luminance(light) + 0.05) / (Luminance(dark) + 0.05);
    }

    private static Rectangle ReviewContentArea(nint review, int row = 0)
    {
        // Locate the actual wording in the realized WinUI item. A header or
        // an empty row must never count as a readable correction.
        IUIAutomation automation = new CUIAutomation();
        var root = automation.ElementFromHandle(review);
        var match = automation.CreatePropertyCondition(UIA_PropertyIds.UIA_AutomationIdPropertyId, "ReviewWording");
        var rows = root.FindAll(Interop.UIAutomationClient.TreeScope.TreeScope_Descendants, match);
        if (row >= rows.Length)
            throw new InvalidOperationException("Missing WinUI suggestion row.");
        var item = rows.GetElement(row);
        var bounds = item.CurrentBoundingRectangle;
        int dpi = (int)GetDpiForWindow(review);
        if (item.CurrentIsOffscreen != 0 || item.CurrentProcessId != root.CurrentProcessId ||
            bounds.right <= bounds.left || bounds.bottom <= bounds.top || dpi <= 0)
            throw new InvalidOperationException("The requested suggestion row is clipped.");
        return new(bounds.left, bounds.top, Math.Min(bounds.right - bounds.left, 170 * dpi / 96), bounds.bottom - bounds.top);
    }

    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint flags);
    private static nint ForegroundRoot() => GetAncestor(GetForegroundWindow(), 2);

    private static void SendEscape(nint review)
    {
        EnsureForeground(review);
        Input[] escape = [new() { Type = 1, KeyCode = 0x1b }, new() { Type = 1, KeyCode = 0x1b, Flags = 2 }];
        if (SendInput((uint)escape.Length, escape, Marshal.SizeOf<Input>()) != escape.Length)
            throw new InvalidOperationException("The synthetic Escape key was not delivered.");
    }

    private static async Task<nint> WaitForReview(int owner)
    {
        for (int attempt = 0; attempt < 80; attempt++)
        {
            nint review = ReviewWindow(owner);
            if (review != 0 && ForegroundRoot() == review)
                return review;
            await Task.Delay(15);
        }
        throw new InvalidOperationException("The TypeOn review card did not open.");
    }

    private async Task WaitForEditor(nint editorWindow)
    {
        for (int attempt = 0; attempt < 80; attempt++)
        {
            if (GetForegroundWindow() == editorWindow && editor.Focused)
                return;
            await Task.Delay(15);
        }
        throw new InvalidOperationException("Escape did not restore focus to the test editor.");
    }

    private async Task<CardPacing?> RunCardPacing(nint host, int owner)
    {
        if (DesktopProbe.GetPacing() is not { RefreshTicks: > 0 } display)
            return null;
        await Task.Delay(650);
        await WaitForReadyLauncher(host, owner);
        ClickLauncher(host, owner);
        nint card = await WaitForReview(owner);
        await Task.Delay(250);
        if (!GetWindowRect(card, out var start))
            throw new InvalidOperationException("The measured review card closed.");
        Rectangle glyphs = ReviewContentArea(card);
        glyphs.Width = Math.Min(glyphs.Width, (int)GetDpiForWindow(card) / 2);
        const int steps = 150;
        Rectangle screen = Screen.FromHandle(card).WorkingArea;
        int direction = start.Right + steps < screen.Right ? 1 : -1;
        if (direction < 0 && start.Left - steps < screen.Left)
            throw new InvalidOperationException("The display has no room for the card pacing sweep.");
        byte[] reference = CopyGlyph(glyphs);
        var edges = FindTextBoundaries(glyphs.Width, reference);
        var region = new Rectangle(glyphs.Left + (direction < 0 ? -steps : 0), glyphs.Top,
            glyphs.Width + steps, glyphs.Height);
        using var probe = DesktopProbe.TryOpen(region)!;
        using var end = new CancellationTokenSource();
        long[] submitted = new long[steps];
        var capturing = StartSampler(() => CaptureCardSweep(probe, region, glyphs, edges, direction, steps, end.Token));
        try
        {
            await Task.Run(() =>
            {
                Thread thread = Thread.CurrentThread;
                var priority = thread.Priority;
                // Keep the measuring clock responsive under load so submission jitter can be distinguished from presentation gaps.
                thread.Priority = ThreadPriority.AboveNormal;
                try
                {
                    using var clock = CreateWaitableTimerEx(0, null, 2, 0x00100002); // High resolution, SYNCHRONIZE | TIMER_MODIFY_STATE.
                    if (clock.IsInvalid)
                        throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                    var phase = DesktopProbe.GetPacing() ?? display;
                    long interval = (long)phase.RefreshTicks;
                    long now = Stopwatch.GetTimestamp();
                    long origin = (long)phase.VBlank + interval / 5;
                    origin += Math.Max(1, (now - origin) / interval + 2) * interval;
                    for (int step = 1; step <= steps; step++)
                    {
                        long remaining = origin + (step - 1) * interval - Stopwatch.GetTimestamp();
                        if (remaining > 0)
                        {
                            long due = -Math.Max(1, remaining * TimeSpan.TicksPerSecond / Stopwatch.Frequency);
                            if (!SetWaitableTimer(clock, in due, 0, 0, 0, false) || WaitForSingleObject(clock, 1000) != 0)
                                throw new InvalidOperationException("The sweep clock couldn’t schedule the next position.");
                        }
                        EnsureForeground(card);
                        submitted[step - 1] = Stopwatch.GetTimestamp();
                        const uint moveOnly = 0x0001 | 0x0004 | 0x0010 | 0x4000; // NOSIZE, NOZORDER, NOACTIVATE, ASYNCWINDOWPOS
                        if (!SetWindowPos(card, 0, start.Left + direction * step, start.Top, 0, 0, moveOnly))
                            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                    }
                }
                finally { thread.Priority = priority; }
            });
            await Task.Delay(75);
        }
        finally
        {
            end.Cancel();
        }
        var frames = await capturing;
        SendEscape(card);
        await WaitForEditor(host);
        return new(display.RefreshTicks, submitted, frames);
    }

    private static List<CardPosition> CaptureCardSweep(DesktopProbe probe, Rectangle region, Rectangle glyphs,
        TextBoundary[] edges, int direction, int steps, CancellationToken end)
    {
        var positions = new List<CardPosition>();
        // Match the recommendation's glyph edges and search only the commanded one-pixel positions.
        var outline = edges.Select(edge => (
            Dark: (edge.Dark / 4 / glyphs.Width * region.Width + edge.Dark / 4 % glyphs.Width) * 4,
            Light: (edge.Light / 4 / glyphs.Width * region.Width + edge.Light / 4 % glyphs.Width) * 4)).ToArray();
        int last = 0;
        uint accumulated = 0;
        while (!end.IsCancellationRequested)
        {
            if (probe.Next() is not { } frame)
                continue;
            accumulated += frame.Accumulated > 0 ? frame.Accumulated - 1 : 0;
            for (int step = last + 1; step <= steps; step++)
            {
                int shift = (glyphs.Left - region.Left + step * direction) * 4;
                if (outline.Count(edge => Contrast(probe.Pixels, edge.Dark + shift, edge.Light + shift) >= 4.5)
                    < Math.Ceiling(outline.Length * 0.95))
                    continue;
                positions.Add(new(step, frame.Time, accumulated));
                accumulated = 0;
                last = step;
                break;
            }
        }
        return positions;
    }

    private static nint ReviewWindow(int owner)
    {
        nint window = FindVisibleWindow("TypeOn Floating Popup", owner);
        return window != 0 ? window : FindVisibleWindow("TypeOn Review", owner);
    }

    private static nint FindVisibleWindow(string title, int owner)
    {
        nint window = 0;
        while ((window = FindWindowEx(0, window, null, title)) != 0)
        {
            if (IsOwnedBy(window, owner) && IsWindowVisible(window))
                return window;
        }
        return 0;
    }

    private static bool IsOwnedBy(nint window, int owner) =>
        window != 0 && GetWindowThreadProcessId(window, out int process) != 0 && process == owner;

    private sealed record CardSample(int Number, long Click, long? FirstReadable, long? CardVisible, uint CoalescedFrames, bool FocusRestored);
    private sealed record CardPacing(ulong RefreshTicks, long[] Submitted, List<CardPosition> Presented);
    private sealed record CardPosition(int Position, long Presented, uint Coalesced);
    private sealed record TextBoundary(int Dark, int Light);

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowRect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll", EntryPoint = "FindWindowExW", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowEx(nint parent, nint after, string? className, string title);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out int process);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out WindowRect bounds);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("kernel32.dll", EntryPoint = "CreateWaitableTimerExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeWaitHandle CreateWaitableTimerEx(nint attributes, string? name, uint flags, uint access);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetWaitableTimer(SafeWaitHandle timer, in long due, int period, nint completion, nint state, bool resume);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeWaitHandle handle, uint ms);
    private delegate bool WindowEnumeration(nint window, nint state);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint parent, WindowEnumeration callback, nint state);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, System.Text.StringBuilder name, int count);
}
