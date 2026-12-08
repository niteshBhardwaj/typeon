using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Windowing;
using Windows.Graphics;
using WritingAssistant.Engine;
using WritingAssistant.Focus;
using EditorFocus = WritingAssistant.Focus.FocusState;

namespace WritingAssistant;

internal sealed class DraftWindow : Window
{
    private readonly SnippetInsertion insertion;
    private readonly Func<string, CancellationToken, Task<InferenceAttempt>> generate;
    private readonly Func<bool> permitted;
    private readonly Action<string> trace;
    private readonly TextBox prompt = new() { Header = "Describe the draft", MaxLength = 1024, AcceptsReturn = true,
        MinHeight = 64, MaxHeight = 120, TextWrapping = TextWrapping.Wrap };
    private readonly TextBox preview = new() { Header = "Preview", IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
        AcceptsReturn = true, MinHeight = 70, MaxHeight = 160 };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button submit = new() { Content = "Generate draft" };
    private readonly Button retry = new() { Content = "Retry" };
    private readonly Button cancel = new() { Content = "Cancel request" };
    private readonly Button insert = new() { Content = "Insert draft" };
    private readonly Button close = new() { Content = "Close" };
    private readonly IDisposable? watch;
    private CancellationTokenSource? pending;
    private bool attempted;
    private bool applying;
    private bool stale;
    private bool closed;

    public DraftWindow(SnippetInsertion insertion, Func<string, CancellationToken, Task<InferenceAttempt>> generate,
        Func<bool> permitted, Action<string> trace)
    {
        (this.insertion, this.generate, this.permitted, this.trace) = (insertion, generate, permitted, trace);
        Title = "TypeOn Draft";
        var panel = new StackPanel { Padding = new(20), Spacing = 12, MaxWidth = 580 };
        panel.Children.Add(new TextBlock { Text = "Draft into a blank field", FontSize = 24 });
        panel.Children.Add(new TextBlock { Text = "Generate shares your instruction with your account’s writing service.",
            TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(prompt);
        panel.Children.Add(Buttons(submit, retry, cancel));
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        panel.Children.Add(status);
        panel.Children.Add(preview);
        panel.Children.Add(Buttons(insert, close));
        Content = new ScrollViewer { Content = panel };
        watch = NativeEditHost.Watch(insertion.Snapshot, () => DispatcherQueue.TryEnqueue(MarkStale));
        panel.Loaded += (_, _) =>
        {
            var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
            double scale = panel.XamlRoot?.RasterizationScale ?? 1;
            int width = Math.Min((int)(540 * scale), work.Width);
            int height = Math.Min((int)(545 * scale), work.Height);
            AppWindow.MoveAndResize(new RectInt32(work.X + (work.Width - width) / 2,
                work.Y + (work.Height - height) / 2, width, height));
            prompt.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
        };
        panel.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, args) =>
        {
            if (args.Key != Windows.System.VirtualKey.Escape || applying) return;
            args.Handled = true;
            if (pending is not null) Cancel();
            else Dismiss();
        }), true);
        prompt.TextChanged += (_, _) =>
        {
            attempted = false;
            preview.Text = "";
            status.Text = "";
            Refresh();
        };
        submit.Click += async (_, _) => await Generate();
        retry.Click += async (_, _) => await Generate();
        cancel.Click += (_, _) => Cancel();
        insert.Click += async (_, _) => await Insert();
        close.Click += (_, _) => Dismiss();
        Closed += (_, _) => { closed = true; StopRequest(); insertion.Revoke(); watch?.Dispose(); };
        if (watch is null)
            status.Text = "TypeOn couldn’t watch this field for changes. Open drafting from a supported blank field.";
        Refresh();
    }

    private static StackPanel Buttons(params Button[] controls)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var control in controls) row.Children.Add(control);
        return row;
    }

    public void Observe(FocusObservation observation)
    {
        if (observation.State is EditorFocus.SelfOwned or EditorFocus.Changed) return;
        if (observation.Paragraph is { } paragraph
            ? paragraph.Field != insertion.Snapshot.Field || paragraph.Text.Length != 0
            : observation.Window != insertion.Snapshot.Field.Window || observation.State is not EditorFocus.Editable)
            MarkStale();
    }

    private async Task Generate()
    {
        if (!submit.IsEnabled || !permitted()) return;
        using var request = new CancellationTokenSource();
        pending = request;
        attempted = true;
        preview.Text = "";
        status.Text = "Generating a draft…";
        Refresh();
        trace("DraftRequested");
        try
        {
            var result = await generate(prompt.Text.Trim(), request.Token);
            if (closed || pending != request || !permitted()) return;
            preview.Text = result.Preview?.Alternatives.FirstOrDefault(text => text.IndexOfAny(['\r', '\n', '\t']) < 0) ?? "";
            status.Text = preview.Text.Length != 0 ? "Review the draft before inserting it." :
                result.Preview is null ? "The writing service couldn’t return a draft. Try again." :
                "This field supports a single paragraph. Ask the writing service for a shorter draft.";
            trace(preview.Text.Length != 0 ? "DraftPreviewShown" : "DraftPreviewUnavailable");
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or
            System.Runtime.InteropServices.COMException)
        {
            if (!closed && pending == request) status.Text = "The writing account is unavailable.";
        }
        finally
        {
            if (pending == request) pending = null;
            if (!closed) Refresh();
        }
    }

    private async Task Insert()
    {
        if (!insert.IsEnabled || !permitted()) return;
        string text = preview.Text;
        applying = true;
        Refresh();
        var handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        EditOutcome result = NativeEditHost.TryRestore(insertion.Snapshot, handle)
            ? await Task.Run(() => insertion.Apply(text)) : EditOutcome.Stale;
        trace("Draft" + result);
        if (closed) return;
        applying = false;
        if (result == EditOutcome.Applied) Close();
        else
        {
            MarkStale();
            if (result == EditOutcome.Unconfirmed)
                status.Text = "TypeOn couldn’t confirm the insertion. Check the original field.";
        }
    }

    private void StopRequest()
    {
        var request = pending;
        pending = null;
        request?.Cancel();
    }

    private void Cancel()
    {
        StopRequest();
        status.Text = "Draft request cancelled.";
        trace("DraftCancelled");
        Refresh();
    }

    private void MarkStale()
    {
        if (closed || applying || stale) return;
        stale = true;
        StopRequest();
        insertion.Revoke();
        preview.Text = "";
        status.Text = "The target field changed. Open drafting from the intended blank field.";
        trace("DraftStale");
        Refresh();
    }

    private void Dismiss()
    {
        if (!stale) NativeEditHost.TryRestore(insertion.Snapshot, WinRT.Interop.WindowNative.GetWindowHandle(this));
        Close();
    }

    private void Refresh()
    {
        bool ready = !closed && !stale && !applying && pending is null && watch is not null;
        prompt.IsEnabled = ready;
        submit.IsEnabled = ready && !string.IsNullOrWhiteSpace(prompt.Text);
        retry.IsEnabled = submit.IsEnabled && attempted;
        cancel.IsEnabled = pending is not null;
        insert.IsEnabled = ready && preview.Text.Length != 0;
        close.IsEnabled = !applying;
    }
}
