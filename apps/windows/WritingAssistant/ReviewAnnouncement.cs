using System.Reflection;
using System.Runtime.InteropServices;

namespace WritingAssistant;

internal enum ReviewReader { None, Nvda, Jaws }

// Only the editor that accepted the change or its own returning launcher can
// receive the confirmation. Do not hold a draft while a reader is stalled.
internal sealed class ReviewAnnouncement
{
    private int busy;

    internal async Task<ReviewReader> Deliver(bool multiple, Func<bool> active, Func<string, bool>? nvda,
        Func<Type?> jawsApi)
    {
        if (!active()) return ReviewReader.None;
        string message = multiple ? "Suggestions applied." : "Suggestion applied.";
        if (nvda?.Invoke(message) == true) return ReviewReader.Nvda;
        if (!active()) return ReviewReader.None;

        bool accepted = await TrySpeak(current =>
        {
            if (!active() || jawsApi() is not { } api || !current() || !active())
                return false;
            object? client = Activator.CreateInstance(api);
            try
            {
                if (client is null || !current() || !active()) return false;
                return api.InvokeMember("SayString", BindingFlags.InvokeMethod, null, client, [message, false]) is true;
            }
            finally
            {
                if (client is not null && Marshal.IsComObject(client))
                    Marshal.ReleaseComObject(client);
            }
        }, TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        return accepted ? ReviewReader.Jaws : ReviewReader.None;
    }

    internal static async Task<bool> WaitForFocus(Func<bool> editor, Func<bool>? launcher, Func<int, Task> delay)
    {
        if (launcher is not null)
        {
            for (int attempt = 0; attempt < 12 && !launcher(); attempt++)
            {
                if (!editor() && !launcher())
                    return false;
                await delay(50).ConfigureAwait(false);
            }
        }
        else if (!editor())
            return false;

        await delay(400).ConfigureAwait(false);
        return editor() || launcher?.Invoke() == true;
    }

    // A timed-out COM call cannot safely be aborted. Keep its slot occupied
    // until it returns so repeated edits cannot start more stalled STA threads.
    internal async Task<bool> TrySpeak(Func<Func<bool>, bool> speak, TimeSpan timeout)
    {
        if (Interlocked.CompareExchange(ref busy, 1, 0) != 0)
            return false;

        var finished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        int expired = 0;
        bool Current() => Volatile.Read(ref expired) == 0 && System.Diagnostics.Stopwatch.GetElapsedTime(started) < timeout;
        try
        {
            var thread = new Thread(() =>
            {
                bool success = false;
                try { success = Current() && speak(Current) && Current(); }
                catch (Exception)
                {
                    // Activation, invocation and cleanup are all external COM calls.
                    // A reader failure must not terminate the desktop application.
                }
                finally
                {
                    Volatile.Write(ref busy, 0);
                    finished.TrySetResult(success);
                }
            }) { IsBackground = true, Name = "TypeOn JAWS announcement" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }
        catch
        {
            Volatile.Write(ref busy, 0);
            throw;
        }

        try { return await finished.Task.WaitAsync(timeout).ConfigureAwait(false); }
        catch (TimeoutException)
        {
            // The wait timer and Stopwatch can disagree by a clock tick.
            // Revoke before returning even when COM activation is still pending.
            Volatile.Write(ref expired, 1);
            return false;
        }
    }
}
