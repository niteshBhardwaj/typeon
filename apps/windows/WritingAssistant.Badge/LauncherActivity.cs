namespace WritingAssistant.Badge;

public sealed class LauncherActivity
{
    private static readonly TimeSpan TypingPause = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan IdleDisplay = TimeSpan.FromSeconds(4.5);
    private TimeSpan? lastEdit;

    public void ObserveEdit(TimeSpan now) => lastEdit = now;
    public void Reset() => lastEdit = null;

    public TimeSpan Remaining(TimeSpan now)
    {
        var remaining = lastEdit is { } edit ? TypingPause + IdleDisplay - (now - edit) : TimeSpan.Zero;
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    public bool IsTyping(TimeSpan now) => lastEdit is { } edit && now - edit < TypingPause;
}
