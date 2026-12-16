using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Reflection;
using WritingAssistant.Focus;

namespace WritingAssistant;

internal static class ReviewSpeech
{
    public static Task<bool> AnnounceApplied(FocusedParagraph snapshot, bool multiple = false, nint returningLauncher = 0) => Task.Run(async () =>
    {
        // NVDA filters UI Automation events from background apps. The edit has already
        // returned focus to the draft. Send only the fixed status, never document content.
        if (!NativeEditHost.IsActive(snapshot))
            return false;

        string confirmation = multiple ? "Suggestions applied." : "Suggestion applied.";
        try
        {
            if (TestNvda() == 0)
            {
                // The launcher reopens asynchronously after the editor regains
                // focus. Give its new list a separate settling interval so the
                // second focus announcement cannot immediately cancel speech.
                if (returningLauncher != 0)
                {
                    for (int attempt = 0; attempt < 12 && !NativeEditHost.IsReviewForeground(returningLauncher); attempt++)
                    {
                        if (!NativeEditHost.IsActive(snapshot))
                            return false;
                        await Task.Delay(50).ConfigureAwait(false);
                    }
                }
                await Task.Delay(400).ConfigureAwait(false);
                if (!NativeEditHost.IsActive(snapshot) &&
                    (returningLauncher == 0 || !NativeEditHost.IsReviewForeground(returningLauncher)))
                    return false;
                if (SpeakConfirmation(confirmation))
                    return true;
            }
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
        }
        if (!NativeEditHost.IsActive(snapshot) || !JawsIsRunning())
            return false;

        // The installed JAWS automation server uses an apartment-threaded COM object.
        var finished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            finished.TrySetResult(SpeakWithJaws(snapshot, confirmation));
        }) { IsBackground = true, Name = "TypeOn JAWS announcement" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return await finished.Task.ConfigureAwait(false);
    });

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
        Process[] processes = Process.GetProcessesByName("jfw");
        try
        {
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

    private static bool SpeakWithJaws(FocusedParagraph snapshot, string confirmation)
    {
        object? client = null;
        try
        {
            if (!NativeEditHost.IsActive(snapshot) || Type.GetTypeFromProgID("FreedomSci.JawsApi") is not { } api)
                return false;
            client = Activator.CreateInstance(api);
            if (client is null || !NativeEditHost.IsActive(snapshot))
                return false;
            return api.InvokeMember("SayString", BindingFlags.InvokeMethod, null, client, [confirmation, false]) is true;
        }
        catch (Exception error) when (error is COMException or MissingMethodException or TargetInvocationException)
        {
            return false;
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
