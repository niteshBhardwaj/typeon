namespace WritingAssistant;

// Only the editor that accepted the change or its own returning launcher can
// receive the confirmation. Do not hold a draft while a reader is stalled.
internal sealed class ReviewAnnouncement
{
    private int busy;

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
        bool Current() => System.Diagnostics.Stopwatch.GetElapsedTime(started) < timeout;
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
        catch (TimeoutException) { return false; }
    }
}
