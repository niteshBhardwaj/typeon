using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using WritingAssistant.Engine;

namespace WritingAssistant;

internal sealed record GuidedWritingRecipe(
    string Title, string Source, string Criteria, string Action, string Instruction)
{
    public static GuidedWritingRecipe Rubric { get; } = new("Rubric feedback", "Draft excerpt", "Rubric criteria", "Request feedback",
        "Give formative feedback against each supplied rubric criterion. Quote only evidence present in the draft. " +
        "Say when evidence is missing or unclear and suggest one next step per criterion. Do not grade, invent evidence, or rewrite the draft.");

    public static GuidedWritingRecipe CoverLetter { get; } = new("Cover letter", "Verified experience and achievements", "Role and requirements",
        "Draft cover letter", "Write a concise cover letter using the supplied facts and target role. " +
        "Preserve names, dates, metrics, and who did what. Do not claim skills or experience that are absent. " +
        "Identify any requirement you cannot support separately after the letter.");
}

internal sealed class GuidedWritingWindow : LauncherToolWindow
{
    private readonly GuidedWritingRecipe recipe;
    private readonly Func<string, string, CancellationToken, Task<InferenceAttempt>> send;
    private readonly Func<bool> allowed;
    private readonly TextBox source;
    private readonly TextBox criteria;
    private readonly TextBox result = TextEntry("Response", 0, 140);
    private readonly Button submit = new();
    private readonly Button cancel = new() { IsEnabled = false };
    private readonly Button copy = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private CancellationTokenSource? pending;
    private bool closed;

    public string? PlanAccountId { get; }
    internal GuidedWritingRecipe Recipe => recipe;

    public GuidedWritingWindow(GuidedWritingRecipe recipe, string? planAccountId, Func<bool> allowed,
        Func<string, string, CancellationToken, Task<InferenceAttempt>> send)
    {
        this.recipe = recipe;
        this.send = send;
        this.allowed = allowed;
        PlanAccountId = planAccountId;
        Title = $"TypeOn {recipe.Title}";
        source = TextEntry(recipe.Source, DesktopChat.PassageLimit, 135);
        criteria = TextEntry(recipe.Criteria, 650, 100);
        result.IsReadOnly = true;
        result.Visibility = Visibility.Collapsed;
        SetLabel(submit, recipe.Action);
        SetLabel(cancel, "Cancel request");
        SetLabel(copy, "Copy response");
        var page = WorkspaceLayout.ToolPage();
        page.Children.Add(WorkspaceLayout.Heading(recipe.Title));
        submit.Style = WorkspaceLayout.Style("PagePrimaryButtonStyle");
        WorkspaceLayout.CollapseWhenEmpty(status);
        var feedback = new StackPanel { Spacing = 10 };
        feedback.Children.Add(WorkspaceLayout.Actions(submit, cancel));
        feedback.Children.Add(status);
        page.Children.Add(WorkspaceLayout.Card(null, WorkspaceLayout.Note(planAccountId is null
                ? "Your TypeOn writing service receives both fields when you submit."
                : WritingAssistant.Engine.AiEndpoint.IsCustom(planAccountId) ? "Your selected API receives both fields when you submit." : "ChatGPT receives both fields when you submit and uses your connected plan."),
            source, criteria, feedback, result, copy));
        var scroll = WorkspaceLayout.Scroll(page);
        Content = scroll;
        // Automation and keyboard focus can move below the fold without scrolling
        // the hosted page. Keep short feedback together with its actions.
        void RevealActions()
        {
            if (!feedback.IsLoaded) return;
            var focus = submit.FocusState != FocusState.Unfocused ? submit : cancel;
            if (focus.FocusState == FocusState.Unfocused) return;
            FrameworkElement target = feedback.ActualHeight <= scroll.ViewportHeight ? feedback : focus;
            target.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
        }
        submit.GotFocus += (_, _) => RevealActions();
        cancel.GotFocus += (_, _) => RevealActions();
        feedback.SizeChanged += (_, _) => RevealActions();
        foreach (Control field in new Control[] { source, criteria, result, copy })
        {
            field.GotFocus += (_, _) =>
            {
                if (field.ActualHeight <= scroll.ViewportHeight)
                    field.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
            };
        }
        AutomationProperties.SetAutomationId(source, "GuidedSource");
        AutomationProperties.SetAutomationId(criteria, "GuidedCriteria");
        AutomationProperties.SetAutomationId(submit, "GuidedSubmit");
        AutomationProperties.SetAutomationId(cancel, "GuidedCancel");
        AutomationProperties.SetAutomationId(status, "GuidedStatus");
        AutomationProperties.SetAutomationId(result, "GuidedResult");
        AutomationProperties.SetAutomationId(copy, "GuidedCopy");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        source.TextChanging += (_, _) => InputChanged();
        criteria.TextChanging += (_, _) => InputChanged();
        submit.Click += async (_, _) => await Send();
        cancel.Click += (_, _) =>
        {
            Stop();
            status.Text = "Request cancelled.";
            Refresh();
            if (submit.IsEnabled) submit.Focus(FocusState.Programmatic);
        };
        copy.Click += (_, _) => CopyResponse();
        Closed += (_, _) => { closed = true; Stop(); };
        Refresh();
    }

    private async Task Send()
    {
        if (!submit.IsEnabled || !CheckAccess())
            return;
        bool focusCancel = submit.FocusState != FocusState.Unfocused;
        using var run = new CancellationTokenSource();
        pending = run;
        string text = source.Text.Trim();
        string instruction = $"{recipe.Instruction}\n\n{recipe.Criteria}\n{criteria.Text.Trim()}";
        ClearResult();
        status.Text = PlanAccountId is null ? "Waiting for the writing service…" : WritingAssistant.Engine.AiEndpoint.IsCustom(PlanAccountId) ? "Waiting for API…" : "Waiting for ChatGPT…";
        Refresh();
        if (focusCancel) cancel.Focus(FocusState.Programmatic);
        try
        {
            var answer = await send(text, instruction, run.Token);
            if (!ReferenceEquals(pending, run) || !CheckAccess())
                return;
            if (answer.Preview is { } preview && preview.Alternatives.Any(text => !string.IsNullOrWhiteSpace(text)))
            {
                result.Text = string.Join("\n\n", preview.Alternatives);
                result.Visibility = copy.Visibility = Visibility.Visible;
                status.Text = "Response ready. Review it against the text you supplied.";
            }
            else
            {
                status.Text = answer.Failure switch
                {
                    "sensitive_passage" => "Remove protected details from both fields and try again.",
                    "inference_not_allowed" or "chat_attachment_not_allowed" => "This account cannot send a passage to the writing service.",
                    "daily_limit" or "rate_limit" or "usage_limit" => "The writing service allowance was reached.",
                    string api when api.StartsWith("api_", StringComparison.Ordinal) => RewriteWindow.Explain(api),
                    "chatgpt_limit" => "Your ChatGPT plan’s current usage limit was reached. Try again later.",
                    "chatgpt_sign_in" => "Open Connections to reconnect your ChatGPT plan.",
                    "chatgpt_no_model" => "Your ChatGPT plan did not offer a model. Check your connection and try again.",
                    "chatgpt_model_unavailable" => "The selected chat model is unavailable. Choose another in Preferences.",
                    "chatgpt_unavailable" => "ChatGPT is unavailable. Check your connection and try again.",
                    "invalid_request" => "Check both fields for unsupported characters and try again.",
                    "timeout" => "The writing service timed out. Try again.",
                    "policy_changed" => "Access changed. Reopen this tool to try again.",
                    _ => "The writing service did not return a response."
                };
            }
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested) { }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or
            System.Text.Json.JsonException or OperationCanceledException or System.Runtime.InteropServices.COMException)
        {
            if (ReferenceEquals(pending, run) && CheckAccess())
                status.Text = "TypeOn couldn’t use the writing service. Check your connection and try again.";
        }
        finally
        {
            if (ReferenceEquals(pending, run))
            {
                bool returnFocus = cancel.FocusState != FocusState.Unfocused;
                pending = null;
                Refresh();
                if (returnFocus && submit.IsEnabled) submit.Focus(FocusState.Programmatic);
            }
        }
    }

    private void InputChanged()
    {
        Stop();
        ClearResult();
        status.Text = "";
        Refresh();
    }

    private void Stop()
    {
        var previous = pending;
        pending = null;
        previous?.Cancel();
    }

    private void ClearResult()
    {
        result.Text = "";
        result.Visibility = copy.Visibility = Visibility.Collapsed;
    }

    private bool CheckAccess()
    {
        if (closed) return false;
        if (allowed()) return true;
        ClearResult();
        submit.IsEnabled = false;
        status.Text = "Access changed. Reopen this tool to try again.";
        // Both actions become disabled on revocation. Let WinUI finish moving
        // focus before revealing the reason, even on a small hosted page.
        status.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!closed && status.IsLoaded && status.Visibility == Visibility.Visible && !submit.IsEnabled)
                status.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
        });
        return false;
    }

    private void CopyResponse()
    {
        if (!CheckAccess() || result.Visibility != Visibility.Visible)
            return;
        status.Text = WritingClipboard.TryCopy(result.Text, privateContent: true)
            ? "Response copied." : "TypeOn couldn’t copy the response. Try again.";
    }

    private void Refresh()
    {
        submit.IsEnabled = !closed && pending is null && allowed() &&
            !string.IsNullOrWhiteSpace(source.Text) && !string.IsNullOrWhiteSpace(criteria.Text);
        cancel.IsEnabled = pending is not null;
    }

    private static void SetLabel(Button button, string label)
    {
        button.Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetName(button, label);
    }

    private static TextBox TextEntry(string name, int maxLength, double minHeight) => new()
    {
        Header = name, MaxLength = maxLength, MinHeight = minHeight, MaxHeight = 280,
        TextWrapping = TextWrapping.Wrap, AcceptsReturn = true
    };
}
