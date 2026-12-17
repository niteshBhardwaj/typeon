using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Reflection;
using WritingAssistant.Focus;

namespace WritingAssistant;

internal static class ReviewSpeech
{
    private static readonly ReviewAnnouncement Jaws = new();

    public static Task<bool> AnnounceApplied(FocusedParagraph snapshot, bool multiple = false, nint returningLauncher = 0) =>
        AnnounceApplied(snapshot.Field.Window, snapshot.NativeWindow, multiple, returningLauncher);

    private static Task<bool> AnnounceApplied(HostWindow window, nint editor, bool multiple, nint returningLauncher) => Task.Run(async () =>
    {
        bool EditorActive() => NativeEditHost.IsEditorActive(window, editor);
        bool LauncherActive() => NativeEditHost.IsReviewForeground(returningLauncher);
        bool Active() => EditorActive() || LauncherActive();
        if (!Active())
            return false;

        // Both readers need the same settling interval after focus returns.
        // Only fixed status strings are passed to the reader.
        bool nvda = false;
        try { nvda = TestNvda() == 0; }
        catch (Exception error) when (ControllerUnavailable(error)) { }
        if (!nvda && !JawsIsRunning())
            return false;
        if (!await ReviewAnnouncement.WaitForFocus(EditorActive,
            returningLauncher == 0 ? null : LauncherActive, Task.Delay).ConfigureAwait(false))
            return false;

        string confirmation = multiple ? "Suggestions applied." : "Suggestion applied.";
        if (nvda)
        {
            try { if (SpeakConfirmation(confirmation)) return true; }
            catch (Exception error) when (ControllerUnavailable(error)) { }
            if (!JawsIsRunning())
                return false;
        }
        return await Jaws.TrySpeak(current => SpeakWithJaws(() => current() && Active(), confirmation),
            TimeSpan.FromSeconds(2)).ConfigureAwait(false);
    });

    private static bool ControllerUnavailable(Exception error) =>
        error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException;

    private static bool SpeakConfirmation(string confirmation)
    {
        // Only fixed status strings reach this method. NOW lets NVDA resume
        // its longer editor announcement after the short confirmation.
        const int unchangedSymbols = -1, priorityNow = 2;
        try
        {
            if (SpeakSsml($"<speak>{confirmation}</speak>", unchangedSymbols, priorityNow, true) == 0)
                return true;
        }
        catch (EntryPointNotFoundException)
        {
            // A user-provided older controller may only support plain text.
        }
        return SpeakNvda(confirmation) == 0;
    }

    private static bool JawsIsRunning()
    {
        using Process self = Process.GetCurrentProcess();
        Process[] processes = [];
        try
        {
            processes = Process.GetProcessesByName("jfw");
            return processes.Any(process => process.SessionId == self.SessionId);
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
        finally
        {
            foreach (Process process in processes)
                process.Dispose();
        }
    }

    private static bool SpeakWithJaws(Func<bool> active, string confirmation)
    {
        object? client = null;
        try
        {
            if (!active() || Type.GetTypeFromProgID("FreedomSci.JawsApi") is not { } api)
                return false;
            client = Activator.CreateInstance(api);
            if (client is null || !active())
                return false;
            return api.InvokeMember("SayString", BindingFlags.InvokeMethod, null, client, [confirmation, false]) is true;
        }
        finally
        {
            if (client is not null && Marshal.IsComObject(client))
                Marshal.ReleaseComObject(client);
        }
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    [DllImport("nvdaControllerClient.dll", EntryPoint = "nvdaController_testIfRunning")]
    private static extern int TestNvda();

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    [DllImport("nvdaControllerClient.dll", EntryPoint = "nvdaController_speakText", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SpeakNvda(string message);

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    [DllImport("nvdaControllerClient.dll", EntryPoint = "nvdaController_speakSsml", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SpeakSsml(string message, int symbolLevel, int priority,
        [MarshalAs(UnmanagedType.U1)] bool asynchronous);
}
