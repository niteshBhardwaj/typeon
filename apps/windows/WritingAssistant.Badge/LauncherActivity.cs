namespace WritingAssistant.Badge;

public readonly record struct LauncherFrame(double Reveal, float? AnalysisPhase, bool Busy, TimeSpan NextUpdate);

public sealed class LauncherActivity
{
    private static readonly TimeSpan TypingPause = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan IdleDisplay = TimeSpan.FromSeconds(4.5);
    private static readonly TimeSpan AnimationTick = TimeSpan.FromMilliseconds(15);
    private static readonly TimeSpan MinimumAnimation = TimeSpan.FromMilliseconds(320);
    private TimeSpan? lastEdit;
    private TimeSpan? displayUntil;
    private TimeSpan? analysisStarted;
    private TimeSpan? revealStarted;
    private double revealFrom;
    private double reveal;
    private bool expanded;

    public void ObserveEdit(TimeSpan now)
    {
        lastEdit = now;
        displayUntil = now + TypingPause + IdleDisplay;
    }

    public void ObserveDraftFocus(TimeSpan now)
    {
        lastEdit = null;
        displayUntil = now + IdleDisplay;
    }

    public void Reset() => lastEdit = displayUntil = analysisStarted = null;

    public TimeSpan Remaining(TimeSpan now)
    {
        var remaining = displayUntil is { } end ? end - now : TimeSpan.Zero;
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    public bool IsTyping(TimeSpan now) => lastEdit is { } edit && now - edit < TypingPause;

    public LauncherFrame Frame(TimeSpan now, bool visible, bool pinned, bool pending, bool motion, bool immediate = false)
    {
        bool typing = IsTyping(now);
        bool busy = visible && (pending || typing);
        if (busy)
            analysisStarted ??= now;
        // Local checks can finish before the first animation tick. Do not
        // start a full animation after that result is already available.
        else if (!visible || !motion || now - analysisStarted < AnimationTick || now - analysisStarted >= MinimumAnimation)
            analysisStarted = null;

        var remaining = Remaining(now);
        bool show = visible && (pinned || analysisStarted.HasValue || remaining > TimeSpan.Zero);
        if (show != expanded)
        {
            expanded = show;
            revealFrom = reveal;
            revealStarted = now;
        }
        double progress = motion && visible && !immediate && revealStarted is { } start
            ? Math.Min(1, (now - start).TotalMilliseconds / (show ? 220 : 180)) : 1;
        double target = show ? 1 : 0;
        reveal = progress == 1 ? target : revealFrom + (target - revealFrom) * (1 - Math.Pow(1 - progress, 3));
        if (progress == 1)
            revealStarted = null;

        // Keep the dots still while the host is drawing typed characters.
        // A slow check can animate once typing pauses. Opening and closing
        // still use the normal slide and reduced-motion settings.
        bool animateDots = motion && !typing;
        var next = TimeSpan.Zero;
        if (visible)
        {
            if ((motion && revealStarted.HasValue) || (animateDots && analysisStarted.HasValue))
                next = AnimationTick;
            else if (typing && (!pending || motion))
                next = remaining - IdleDisplay;
            else if (!pinned && !pending)
                next = remaining;
        }
        float? phase = analysisStarted is { } since
            ? animateDots ? (float)((now - since).TotalMilliseconds / 680 % 1) : 0
            : null;
        return new(reveal, phase, busy, next);
    }
}
