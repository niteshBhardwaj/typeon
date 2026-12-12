using System.Diagnostics;
using System.Runtime.InteropServices;
using WritingAssistant.Focus;
using static WritingAssistant.Badge.OverlayNative;

namespace WritingAssistant.Badge;

public sealed partial class InlineUnderline
{
    private const uint ColorKeyAndAlpha = 0x01 | 0x02;
    private const uint FadeInterval = 16;
    private static readonly TimeSpan ScrollSettleDelay = TimeSpan.FromMilliseconds(160);
    private static readonly TimeSpan FadeDuration = TimeSpan.FromMilliseconds(180);
    private (int Position, int Track)? horizontalScroll;
    private (int Position, int Track)? verticalScroll;
    private long? lastScroll;
    private long? fadeStarted;

    public bool IsScrollSettling => lastScroll is not null;

    private static bool ViewportMoved(UnderlineGeometry before, UnderlineGeometry after) =>
        before.Field == after.Field && before.NativeWindow == after.NativeWindow && before.Revision == after.Revision &&
        before.FieldBounds == after.FieldBounds && before.IsDocument == after.IsDocument &&
        !before.TextRects.AsSpan().SequenceEqual(after.TextRects);

    private void ObserveScroll(UnderlineGeometry geometry, bool viewportMoved = false)
    {
        nint host = geometry.Field.Window.Handle;
        if (!IsForeground(host))
            return;

        nint editor = geometry.NativeWindow;
        bool nativeEditor = editor != 0 && GetAncestor(editor, 2) == host;
        var horizontal = nativeEditor ? ScrollPosition(editor, 0) : null;
        var vertical = nativeEditor ? ScrollPosition(editor, 1) : null;
        bool moved = viewportMoved ||
            (horizontal.HasValue && horizontalScroll.HasValue && horizontal != horizontalScroll) ||
            (vertical.HasValue && verticalScroll.HasValue && vertical != verticalScroll);
        horizontalScroll = horizontal;
        verticalScroll = vertical;
        if (!moved)
            return;

        bool started = lastScroll is null;
        lastScroll = Stopwatch.GetTimestamp();
        if (started)
        {
            Hide();
            trace?.Invoke(new("UnderlineScrollStarted", geometry.Field, geometry.Revision, []));
        }
    }

    private void ResetScroll()
    {
        horizontalScroll = verticalScroll = null;
        lastScroll = null;
    }

    private void StartFade(UnderlineGeometry geometry)
    {
        trace?.Invoke(new("UnderlineScrollSettled", geometry.Field, geometry.Revision, []));
        if (geometry.TextRects.Length == 0 || IsHighContrast() ||
            !ReadAnimationSetting(0x1042, 0, out int enabled, 0) || enabled == 0 || // SPI_GETCLIENTAREAANIMATION
            !SetLayeredWindowAttributes(hwnd, TransparentColor, 0, ColorKeyAndAlpha))
            return;

        fadeStarted = Stopwatch.GetTimestamp();
        SetTimer(hwnd, OverlayTimer, FadeInterval, 0);
    }

    private void AdvanceFade()
    {
        if (fadeStarted is not { } started)
            return;

        var elapsed = Stopwatch.GetElapsedTime(started);
        if (elapsed >= FadeDuration)
            FinishFade();
        else
            SetLayeredWindowAttributes(hwnd, TransparentColor, (byte)(byte.MaxValue * (elapsed / FadeDuration)), ColorKeyAndAlpha);
    }

    private void FinishFade()
    {
        if (fadeStarted is null)
            return;

        fadeStarted = null;
        SetLayeredWindowAttributes(hwnd, TransparentColor, byte.MaxValue, ColorKeyAndAlpha);
        SetTimer(hwnd, OverlayTimer, CheckInterval, 0);
    }

    private static bool IsHighContrast()
    {
        var contrast = new HighContrast { Size = (uint)Marshal.SizeOf<HighContrast>() };
        return SystemParametersInfo(0x0042, contrast.Size, ref contrast, 0) && (contrast.Flags & 1) != 0;
    }

    private static (int Position, int Track)? ScrollPosition(nint editor, int bar)
    {
        const uint scrollInfoAll = 0x17; // SIF_RANGE | SIF_PAGE | SIF_POS | SIF_TRACKPOS
        var info = new ScrollInfo { Size = (uint)Marshal.SizeOf<ScrollInfo>(), Mask = scrollInfoAll };
        return GetScrollInfo(editor, bar, ref info) && info.Maximum > info.Minimum &&
            info.Maximum - (long)info.Minimum + 1 > info.Page ? (info.Position, info.Track) : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ScrollInfo
    {
        public uint Size, Mask;
        public int Minimum, Maximum;
        public uint Page;
        public int Position, Track;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetScrollInfo(nint window, int bar, ref ScrollInfo info);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadAnimationSetting(uint action, uint parameter, out int enabled, uint flags);
}
