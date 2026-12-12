using System.Windows.Forms;

namespace WritingAssistant;

// WinForms owns the review message loop, including native keyboard navigation.
internal sealed class ReviewThread
{
    private readonly TaskCompletionSource<ReviewWindow> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool IsApplyingSuggestion => ready.Task.IsCompletedSuccessfully && ready.Task.Result.IsApplyingSuggestion;

    public ReviewThread(bool taskbarForQa, bool dark)
    {
        var thread = new Thread(() =>
        {
            using var card = new ReviewWindow(taskbarForQa, dark);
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
        ReviewWindow card = await ready.Task.ConfigureAwait(false);
        try { await card.InvokeAsync(() => action(card)).ConfigureAwait(false); }
        catch (ObjectDisposedException) { }
    }

    public Task Close() => Run(card =>
    {
        card.Destroy();
        Application.ExitThread();
    });
}
