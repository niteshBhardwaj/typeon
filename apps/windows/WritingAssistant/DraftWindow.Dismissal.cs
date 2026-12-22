using System.Runtime.InteropServices;
using Rectangle = System.Drawing.Rectangle;

namespace WritingAssistant;

internal sealed partial class DraftWindow
{
    private long? outsideDeactivation;
    private nint captureHook;
    private CaptureEvent? captureCallback;

    private bool CanDismissOutside() =>
        !closed && hadActivation && expanded && !applying && composing is null &&
        !context.IsDropDownOpen && !options.IsDropDownOpen && !provider.IsDropDownOpen &&
        !new Rectangle(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height)
            .Contains(System.Windows.Forms.Cursor.Position);

    // A fast click can finish before WinUI delivers Deactivated. Listen only
    // for capture starting in the original editor process during this session.
    // Merely switching apps or moving the pointer must not discard a draft.
    private void WatchEditorCapture()
    {
        if (target?.Insertion is not { } insertion || captureHook != 0) return;
        var editor = insertion.Snapshot.Field.Window;
        int session = layoutVersion;
        if (editor.ProcessId <= 0 || editor.ProcessId == Environment.ProcessId) return;
        const uint captureStart = 0x0008;
        captureCallback = (hook, _, window, _, _, _, _) =>
        {
            if (hook != captureHook || GetAncestor(window, 2) != editor.Handle) return;
            long captured = Environment.TickCount64;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (session == layoutVersion && outsideDeactivation is { } lost &&
                    Math.Abs(captured - lost) <= 250 && GetForegroundWindow() == editor.Handle &&
                    CanDismissOutside())
                {
                    target?.Trace("DraftOutsideCapture");
                    EndSession();
                }
            });
        };
        captureHook = SetWinEventHook(captureStart, captureStart, 0, captureCallback, (uint)editor.ProcessId, 0, 0);
    }

    private delegate void CaptureEvent(nint hook, uint kind, nint window, int item, int child, uint thread, uint time);
    [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint first, uint last, nint module,
        CaptureEvent callback, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
}
