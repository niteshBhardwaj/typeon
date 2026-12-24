using Microsoft.UI;
using Microsoft.UI.Xaml;

namespace WritingAssistant;

internal abstract class LauncherToolWindow : Window
{
    protected LauncherToolWindow() => TypeOnIcon.Apply(this);

    internal nint LauncherHost { get; set; }

    protected nint SurfaceHandle => LauncherHost != 0 ? LauncherHost : WinRT.Interop.WindowNative.GetWindowHandle(this);
    protected WindowId SurfaceId => Win32Interop.GetWindowIdFromWindow(SurfaceHandle);

    internal virtual void FocusHostedTool() { }
}
