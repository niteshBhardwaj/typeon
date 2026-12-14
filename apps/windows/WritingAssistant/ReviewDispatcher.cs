using Microsoft.UI.Dispatching;

namespace WritingAssistant;

// Review islands share the application's XAML dispatcher. Queue work even
// from the UI thread so a focus callback cannot re-enter an in-flight edit.
internal sealed class ReviewDispatcher(bool taskbarForQa, bool dark)
{
    private readonly DispatcherQueue queue = DispatcherQueue.GetForCurrentThread();
    private ReviewWindow? card;
    private bool closing;
    private bool warming;

    public bool IsApplyingSuggestion => card?.IsApplyingSuggestion == true;

    public void SetTheme(bool value)
    {
        dark = value;
        card?.SetTheme(value);
    }

    public void Prepare()
    {
        if (closing || warming || card is not null) return;
        warming = queue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            warming = false;
            if (!closing) card ??= new ReviewWindow(taskbarForQa, dark);
        });
    }

    public Task Run(Action<ReviewWindow> action)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!queue.TryEnqueue(() =>
        {
            try
            {
                if (!closing) action(card ??= new ReviewWindow(taskbarForQa, dark));
                completed.TrySetResult();
            }
            catch (Exception error) { completed.TrySetException(error); }
        })) completed.TrySetResult();
        return completed.Task;
    }

    public void Close()
    {
        closing = true;
        card?.Destroy();
        card = null;
    }
}
