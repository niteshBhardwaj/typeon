namespace WritingAssistant.Engine;

// One writer per file. Queue and observe Pending on the owning UI thread.
// Only the blocking save runs on a worker, using an immutable snapshot.
public sealed class PreferenceWriter<T>(T initial, Action<T> save, Action<T, Exception> onFailure) where T : class
{
    private T persisted = initial;
    private T? queued;

    public Task Pending { get; private set; } = Task.CompletedTask;

    public void Queue(T value)
    {
        queued = value;
        if (Pending.IsCompleted)
            Pending = Drain();
    }

    private async Task Drain()
    {
        while (queued is { } snapshot)
        {
            queued = null;
            try
            {
                await Task.Run(() => save(snapshot));
                persisted = snapshot;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                ArgumentException or InvalidDataException or System.Text.Json.JsonException)
            {
                // A newer choice supersedes this error. If that choice also
                // fails, restore the last successful write, not the last click.
                if (queued is null)
                    onFailure(persisted, error);
            }
        }
    }
}
