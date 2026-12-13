using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace WritingAssistant.TestEditor;

// This opt-in fixture types only into its foreground test field and samples only its glyph area.
internal sealed partial class LatencyFixture : Form
{
    private const string Prefix = "We was ready for the small trial. Mark ";
    private const int SampleCount = 36;
    private readonly ProbeEdit editor = new()
    {
        AccessibleName = "Synthetic latency draft", Dock = DockStyle.Top,
        Font = new Font("Consolas", 15), Text = Prefix + "A.",
    };

    public LatencyFixture(string output, int? cardOwner, bool reviewSpeech = false, bool reviewKeyboard = false,
        bool waitForForeground = false, bool sweepInputPhase = false, bool typingBursts = false)
    {
        Text = "TypeOn Latency Test Editor";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new(860, 200);
        Padding = new(20);
        Controls.Add(editor);
        Shown += async (_, _) =>
        {
            try
            {
                if (waitForForeground)
                {
                    var timeout = Stopwatch.StartNew();
                    while (GetForegroundWindow() != Handle && timeout.Elapsed < TimeSpan.FromSeconds(18))
                        await Task.Delay(50);
                    EnsureForeground(Handle);
                }
                if (cardOwner is int reviewOwner && reviewSpeech)
                    await RunSpeechFixture(output, reviewOwner, reviewKeyboard);
                else if (cardOwner is int owner)
                    await RunCardWorkload(output, owner);
                else
                    await Run(output, sweepInputPhase, typingBursts ? 6 : 1);
            }
            catch (Exception error)
            {
                File.WriteAllText(output + ".error", error.ToString());
                Environment.ExitCode = 1;
            }
            finally
            {
                Close();
            }
        };
    }

    private async Task Run(string output, bool sweepInputPhase, int burstLength)
    {
        Activate();
        editor.Focus();
        await Task.Delay(1000);
        nint window = Handle;
        EnsureForeground(window);
        if (!editor.Focused)
            throw new InvalidOperationException("The latency draft must have keyboard focus.");

        if (burstLength > 1)
            editor.Text = Prefix + new string('A', burstLength) + ".";
        Point[] positions = Enumerable.Range(Prefix.Length, burstLength + 1)
            .Select(editor.GetPositionFromCharIndex).ToArray();
        Point glyph = positions[0];
        Point next = positions[^1];
        var area = new Rectangle(editor.PointToScreen(new(glyph.X + 1, glyph.Y + 1)),
            new Size(next.X - glyph.X - 2, Math.Min(editor.Font.Height, editor.ClientSize.Height) - 2));
        if (area.Width < 4 * burstLength || area.Height < 8 || next.X >= editor.ClientSize.Width)
            throw new InvalidOperationException("The test glyph did not fit in the editor.");
        var reference = new Dictionary<char, byte[]>();
        foreach (char letter in "MA")
        {
            editor.Text = Prefix + new string(letter, burstLength) + ".";
            editor.Select(editor.TextLength, 0);
            await Task.Delay(200);
            EnsureForeground(window);
            reference[letter] = CopyGlyph(area);
        }
        if (reference['A'].AsSpan().SequenceEqual(reference['M']))
            throw new InvalidOperationException("The on-screen test glyphs cannot be distinguished.");
        // Each character in a burst needs its own ink pixels. Otherwise a
        // previously displayed letter could be mistaken for the new one.
        var probesByColumn = Enumerable.Range(0, burstLength).Select(column =>
            FindGlyphProbes(area, reference['A'], reference['M'], positions[column].X - glyph.X,
                positions[column + 1].X - glyph.X - 2)).ToArray();
        using var desktop = DesktopProbe.TryOpen(area);
        if (sweepInputPhase && desktop is null)
            throw new InvalidOperationException("The refresh phase sweep requires the DXGI desktop probe.");
        var rows = new List<GlyphSample>();
        string typed = "";
        for (int index = 0; index < SampleCount; index++)
        {
            char letter = index % 2 == 0 ? 'M' : 'A';
            int column = index % burstLength;
            if (column == 0)
            {
                typed = "";
                editor.Select(Prefix.Length, burstLength);
                await Task.Delay(65 + index % 19);
            }
            if (!editor.Focused || editor.SelectionStart != Prefix.Length + column ||
                editor.SelectionLength != (column == 0 ? burstLength : 0))
                throw new InvalidOperationException("The typing probe lost its synthetic selection.");
            var probes = probesByColumn[column];
            // Drain the previous frame within the typing interval. Waiting on
            // the UI thread first would add the capture timeout to every key.
            long earliestKey = column == 0 ? 0 : rows[^1].Key + Stopwatch.Frequency * 80 / 1000;
            var sample = await Task.Run(() => desktop is null ? Measure(window, probes, letter, index + 1, earliestKey) :
                MeasureDesktopGlyph(window, desktop, probes, letter, index + 1, sweepInputPhase, earliestKey));
            rows.Add(sample with { KeyReceived = editor.KeyReceived, EditReturned = editor.EditReturned });
            typed += letter;
            if (editor.Text != Prefix + typed + ".")
                throw new InvalidOperationException("The injected input did not produce the expected native edit.");
            if (column + 1 == burstLength)
                await Task.Delay(340);
        }

        var display = Screen.FromControl(this);
        var report = new { timestamp = DateTimeOffset.Now, frequency = Stopwatch.Frequency, dpi = DeviceDpi,
            width = display.Bounds.Width, height = display.Bounds.Height, burstLength,
            probe = desktop is null ? "GDI observation" : "DXGI desktop presentation", samples = rows };
        File.WriteAllText(output, JsonSerializer.Serialize(report, new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = true,
        }));
    }

    private static GlyphSample MeasureDesktopGlyph(nint window, DesktopProbe desktop, GlyphProbe[] probes, char letter,
        int number, bool sweepInputPhase, long earliestKey)
    {
        desktop.Drain();
        Input[] keys = [Input.Key(letter, 4), Input.Key(letter, 6)];
        InputPhase? phase = sweepInputPhase ? ScheduleInputPhase(number, earliestKey) : null;
        WaitUntilKey(phase?.Target ?? earliestKey);
        EnsureForeground(window);
        long key = Stopwatch.GetTimestamp();
        if (SendInput((uint)keys.Length, keys, Marshal.SizeOf<Input>()) != keys.Length)
            throw new InvalidOperationException("Windows declined the fixture keystroke.");

        long unmatched = key;
        uint coalesced = 0;
        while (Stopwatch.GetElapsedTime(key).TotalMilliseconds < 250)
        {
            EnsureForeground(window);
            if (desktop.Next() is not { } frame || frame.Time < key)
                continue;
            coalesced += frame.Accumulated > 0 ? frame.Accumulated - 1 : 0;
            if (probes.All(probe => ColorAt(desktop.Pixels, probe.Offset) == (letter == 'A' ? probe.First : probe.Second)))
                return new(number, key, unmatched, frame.Time, CoalescedFrames: coalesced, Phase: phase);
            unmatched = frame.Time;
        }
        return new(number, key, unmatched, null, CoalescedFrames: coalesced, Phase: phase);
    }

    private static InputPhase ScheduleInputPhase(int number, long earliestKey)
    {
        // Exercise all 12 parts of the refresh cycle three times per run.
        // Interleave them in the same order with checking on and off.
        if (DesktopProbe.GetPacing() is not { RefreshTicks: > 0, VBlank: > 0 } pacing)
            throw new InvalidOperationException("The compositor did not report a refresh interval.");
        long interval = checked((long)pacing.RefreshTicks);
        long origin = checked((long)pacing.VBlank);
        int slot = (number - 1) * 5 % 12;
        long target = origin + interval * (2 * slot + 1) / 24;
        long now = Stopwatch.GetTimestamp();
        // Leave enough time to arm the clock even just before the requested phase.
        long earliest = Math.Max(earliestKey, now + Stopwatch.Frequency / 500);
        if (target < earliest)
            target += ((earliest - target + interval - 1) / interval) * interval;
        if (target - now > Stopwatch.Frequency / 4)
            throw new InvalidOperationException("The compositor clock is outside the expected range.");
        return new(slot, target, interval, origin);
    }

    private static void WaitUntilKey(long target)
    {
        if (target == 0)
            return;
        using var clock = CreateWaitableTimerEx(0, null, 2, 0x00100002);
        if (clock.IsInvalid)
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        long remaining = target - Stopwatch.GetTimestamp();
        if (remaining <= 0)
            return;
        long due = -Math.Max(1, remaining * TimeSpan.TicksPerSecond / Stopwatch.Frequency);
        if (!SetWaitableTimer(clock, in due, 0, 0, 0, false) || WaitForSingleObject(clock, 1000) != 0)
            throw new InvalidOperationException("The typing probe could not schedule a key.");
    }

    private static GlyphSample Measure(nint window, GlyphProbe[] probes, char letter, int number, long earliestKey)
    {
        Input[] keys = [Input.Key(letter, 4), Input.Key(letter, 6)]; // KEYEVENTF_UNICODE and KEYEVENTF_KEYUP
        WaitUntilKey(earliestKey);
        nint dc = GetDC(0);
        if (dc == 0)
            throw new InvalidOperationException("The test could not read the display surface.");
        try
        {
            EnsureForeground(window);
            long key = Stopwatch.GetTimestamp();
            if (SendInput((uint)keys.Length, keys, Marshal.SizeOf<Input>()) != keys.Length)
                throw new InvalidOperationException("Windows declined the fixture keystroke.");

            long lowerBound = key;
            while (Stopwatch.GetElapsedTime(key).TotalMilliseconds < 140)
            {
                EnsureForeground(window);
                long startedCapture = Stopwatch.GetTimestamp();
                bool same = probes.All(probe => GetPixel(dc, probe.Position.X, probe.Position.Y) ==
                    (letter == 'A' ? probe.First : probe.Second));
                if (same)
                    return new(number, key, lowerBound, Stopwatch.GetTimestamp());

                lowerBound = startedCapture;
                Thread.Sleep(1);
            }
            return new(number, key, lowerBound, null);
        }
        finally
        {
            ReleaseDC(0, dc);
        }
    }

    private static uint ColorAt(byte[] pixels, int offset) =>
        (uint)(pixels[offset + 2] | (pixels[offset + 1] << 8) | (pixels[offset] << 16));

    private static GlyphProbe[] FindGlyphProbes(Rectangle area, byte[] first, byte[] second, int left, int right)
    {
        var probes = new List<GlyphProbe>();
        for (int i = 0; i < first.Length; i += 4)
        {
            int x = i / 4 % area.Width;
            if (x < left || x >= right)
                continue;
            uint a = ColorAt(first, i);
            uint m = ColorAt(second, i);
            if (Math.Abs((int)(a & 0xff) - (int)(m & 0xff)) > 180)
                probes.Add(new(i, new(area.X + i / 4 % area.Width, area.Y + i / 4 / area.Width), a, m));
        }
        var darkerA = probes.FirstOrDefault(probe => (probe.First & 255) < (probe.Second & 255));
        var darkerM = probes.FirstOrDefault(probe => (probe.First & 255) > (probe.Second & 255));
        if (darkerA is null || darkerM is null)
            throw new InvalidOperationException("Couldn’t identify distinguishing ink pixels for both test glyphs.");
        return [darkerA, darkerM];
    }

    private static byte[] CopyGlyph(Rectangle area)
    {
        using var image = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(image);
        byte[] buffer = new byte[area.Width * area.Height * 4];
        CopyGlyph(area, image, graphics, buffer);
        return buffer;
    }

    private static void CopyGlyph(Rectangle area, Bitmap image, Graphics graphics, byte[] buffer)
    {
        graphics.CopyFromScreen(area.Location, Point.Empty, area.Size, CopyPixelOperation.SourceCopy);
        BitmapData data = image.LockBits(new(Point.Empty, area.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            Marshal.Copy(data.Scan0, buffer, 0, buffer.Length);
        }
        finally
        {
            image.UnlockBits(data);
        }
    }

    private static void EnsureForeground(nint window)
    {
        if (GetForegroundWindow() != window)
            throw new InvalidOperationException("Another window became active during the typing probe.");
    }

    private sealed record GlyphProbe(int Offset, Point Position, uint First, uint Second);
    private sealed record InputPhase(int Slot, long Target, long RefreshTicks, long VBlank);
    private sealed record GlyphSample(int Number, long Key, long LastUnmatchedCapture, long? GlyphVisible,
        long KeyReceived = 0, long EditReturned = 0, uint CoalescedFrames = 0, InputPhase? Phase = null);

    private sealed class ProbeEdit : TextBox
    {
        public long KeyReceived { get; private set; }
        public long EditReturned { get; private set; }

        protected override void WndProc(ref Message message)
        {
            bool typing = message.Msg == 0x0102 && message.WParam.ToInt64() is 'A' or 'M'; // WM_CHAR
            if (typing)
                KeyReceived = Stopwatch.GetTimestamp();
            base.WndProc(ref message);
            if (typing)
                EditReturned = Stopwatch.GetTimestamp();
        }
    }

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort KeyCode;
        [FieldOffset(10)] public ushort Scan;
        [FieldOffset(12)] public uint Flags;
        [FieldOffset(20)] public uint MouseFlags;

        public static Input Key(char ch, uint flags) => new() { Type = 1, Scan = ch, Flags = flags };
    }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, [In] Input[] inputs, int size);

    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(nint dc, int x, int y);
}
