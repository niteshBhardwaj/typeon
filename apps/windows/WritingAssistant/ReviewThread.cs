using System.Windows.Forms;

namespace WritingAssistant;

// WinForms owns the review message loop, including native keyboard navigation.
internal sealed class ReviewThread
{
    private readonly TaskCompletionSource<ReviewWindow> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool IsApplyingSuggestion => ready.Task.IsCompletedSuccessfully && ready.Task.Result.IsApplyingSuggestion;

    private readonly bool taskbarForQa;
    private readonly object gate = new();
    private bool dark;
    private bool started;
    private bool closing;

    public ReviewThread(bool taskbarForQa, bool dark)
    {
        this.taskbarForQa = taskbarForQa;
        this.dark = dark;
    }

    public void SetTheme(bool value)
    {
        lock (gate)
        {
            dark = value;
            if (!started || closing) return;
        }
        _ = Run(card => card.SetTheme(value));
    }

    // Warm the STA at the first marked draft. Reading tray status or closing
    // a desk that never reviewed another app should not create a second UI.
    public bool Prepare()
    {
        lock (gate)
        {
            if (closing) return false;
            if (started) return true;
            Start(dark);
            started = true;
            return true;
        }
    }

    private void Start(bool initialDark)
    {
        var thread = new Thread(() =>
        {
            using var card = new ReviewWindow(taskbarForQa, initialDark);
            ready.SetResult(card);
            Application.Run();
        })
        {
            IsBackground = true,
            Name = "TypeOn review",
            Priority = ThreadPriority.AboveNormal,
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    public async Task Run(Action<ReviewWindow> action)
    {
        if (!Prepare()) return;
        await Dispatch(action).ConfigureAwait(false);
    }

    private async Task Dispatch(Action<ReviewWindow> action)
    {
        ReviewWindow card = await ready.Task.ConfigureAwait(false);
        try { await card.InvokeAsync(() => action(card)).ConfigureAwait(false); }
        catch (ObjectDisposedException) { }
    }

    public Task Close()
    {
        lock (gate)
        {
            if (closing) return Task.CompletedTask;
            closing = true;
            if (!started) return Task.CompletedTask;
        }
        return Dispatch(card =>
        {
            card.Destroy();
            Application.ExitThread();
        });
    }
}
