using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Reflection;
using WritingAssistant.Focus;

namespace WritingAssistant;

internal static class ReviewSpeech
{
    public static Task<bool> AnnounceApplied(FocusedParagraph snapshot, bool multiple = false) => Task.Run(async () =>
    {
        // NVDA filters UI Automation events from background apps. The edit has already
        // returned focus to the draft. Send only the fixed status, never document content.
        if (!NativeEditHost.IsActive(snapshot))
            return false;

        string confirmation = multiple ? "Suggestions applied." : "Suggestion applied.";
        try
        {
            if (TestNvda() == 0 && NativeEditHost.IsActive(snapshot) && SpeakNvda(confirmation) == 0)
                return true;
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
}
