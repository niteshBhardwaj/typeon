using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace WritingAssistant.TestEditor;

internal sealed class DesktopProbe : SafeHandleZeroOrMinusOneIsInvalid
{
    private DesktopProbe(nint probe, int length) : base(ownsHandle: true)
    {
        SetHandle(probe);
        Pixels = new byte[length];
    }

    public byte[] Pixels { get; }

    public static CompositionPacing? GetPacing()
    {
        if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "typeon_desktop_probe.dll")))
            return null;
        return ReadCompositionPacing(out CompositionPacing pacing) >= 0 ? pacing : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    public readonly record struct CompositionPacing(ulong RefreshTicks, ulong VBlank, ulong DisplayedFrameId, ulong DisplayedFrameTime,
        ulong TotalRefresh, ulong UniqueDisplayed, ulong Dropped, ulong Missed);

    public static DesktopProbe? TryOpen(Rectangle crop)
    {
        if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "typeon_desktop_probe.dll")))
            return null;
        int status = OpenDesktopProbe(crop.X, crop.Y, crop.Width, crop.Height, out nint probe);
        Marshal.ThrowExceptionForHR(status);
        return new(probe, checked(crop.Width * crop.Height * 4));
    }

    public (long Time, uint Accumulated)? Next()
    {
        int status = ReadDesktopFrame(this, Pixels, (uint)Pixels.Length, out long present, out uint accumulated);
        Marshal.ThrowExceptionForHR(status);
        return status == 0 ? (present, accumulated) : null;
    }

    public void Drain()
    {
        for (int attempt = 0; attempt < 3 && Next() is not null; attempt++) { }
    }

    protected override bool ReleaseHandle()
    {
        CloseDesktopProbe(handle);
        return true;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    [DllImport("typeon_desktop_probe.dll")]
    private static extern int OpenDesktopProbe(int x, int y, int width, int height, out nint probe);

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    [DllImport("typeon_desktop_probe.dll")]
    private static extern int ReadDesktopFrame(DesktopProbe probe, [Out] byte[] pixels, uint length, out long present, out uint accumulated);

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    [DllImport("typeon_desktop_probe.dll")]
    private static extern void CloseDesktopProbe(nint probe);

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    [DllImport("typeon_desktop_probe.dll")]
    private static extern int ReadCompositionPacing(out CompositionPacing pacing);
}
