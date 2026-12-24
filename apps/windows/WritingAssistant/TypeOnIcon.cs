using System.Drawing;
using System.Runtime.InteropServices;

namespace WritingAssistant;

// Windows borrows the handles for WM_SETICON. Keep one pair alive for the
// process, including while the main window is hidden or Explorer restarts.
internal static class TypeOnIcon
{
    internal static readonly Icon Small = Extract(System.Windows.Forms.SystemInformation.SmallIconSize.Width);
    internal static readonly Icon Large = Extract(System.Windows.Forms.SystemInformation.IconSize.Width);

    private static Icon Extract(int size)
    {
        try
        {
            return Icon.ExtractIcon(typeof(TypeOnIcon).Assembly.Location, 0, size) ?? SystemIcons.Application;
        }
        catch (Exception e) when (e is IOException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            return SystemIcons.Application;
        }
    }

    internal static void Apply(Microsoft.UI.Xaml.Window window)
    {
        var handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
        const uint wmSetIcon = 0x80;
        SendMessageW(handle, wmSetIcon, 0, Small.Handle);
        SendMessageW(handle, wmSetIcon, 1, Large.Handle);
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SendMessageW(nint hwnd, uint message, nuint kind, nint icon);
}
