namespace WritingAssistant.Focus;

public sealed class CheckingPause(TimeProvider? clock = null)
{
    private readonly TimeProvider time = clock ?? TimeProvider.System;

    public DateTimeOffset? Until { get; private set; }
    public TimeSpan Remaining
    {
        get
        {
            TimeSpan remaining = Until is { } end ? end - time.GetUtcNow() : TimeSpan.Zero;
            return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
        }
    }
    public bool IsActive => Remaining > TimeSpan.Zero;

    public void Start() => Until = time.GetUtcNow().AddHours(1);
    public void Resume() => Until = null;
}
