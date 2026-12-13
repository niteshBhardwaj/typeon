namespace WritingAssistant.Badge;

// Explorer may be unavailable longer than the initial burst of retries.
// A successful registration leaves no timer running.
public sealed class TrayRegistration
{
    private int delaySeconds = 1;

    public bool IsRegistered { get; private set; }

    public TimeSpan? RecordAttempt(bool registered, bool shellRestarted = false)
    {
        IsRegistered = registered;
        if (registered || shellRestarted)
            delaySeconds = 1;
        if (registered)
            return null;

        var delay = TimeSpan.FromSeconds(delaySeconds);
        delaySeconds = Math.Min(60, delaySeconds * 2);
        return delay;
    }
}
