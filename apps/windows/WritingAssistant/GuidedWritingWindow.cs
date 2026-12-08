using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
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

internal sealed class GuidedWritingWindow : Window
{
    private readonly GuidedWritingRecipe recipe;
    private readonly Func<string, string, CancellationToken, Task<InferenceAttempt>> send;
    private readonly Func<bool> allowed;
    private readonly TextBox source;
    private readonly TextBox criteria;
    private readonly TextBox result = TextEntry("Response", 0, 140);
    private readonly Button submit = new();
    private readonly Button cancel = new() { Content = "Cancel request", IsEnabled = false };
    private readonly Button copy = new() { Content = "Copy response", Visibility = Visibility.Collapsed };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private CancellationTokenSource? pending;
    private bool closed;

    public string? PlanAccountId { get; }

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
        submit.Content = recipe.Action;
        var page = new StackPanel { Padding = new(24), Spacing = 12, MaxWidth = 690 };
        page.Children.Add(new TextBlock { Text = recipe.Title, FontSize = 25 });
        page.Children.Add(new TextBlock
        {
            Text = planAccountId is null
                ? "Your TypeOn writing service receives both fields when you submit."
                : "ChatGPT receives both fields when you submit and uses your connected plan.",
            TextWrapping = TextWrapping.Wrap
        });
        page.Children.Add(source);
        page.Children.Add(criteria);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(submit);
        actions.Children.Add(cancel);
        page.Children.Add(actions);
        page.Children.Add(status);
        page.Children.Add(result);
        page.Children.Add(copy);
        Content = new ScrollViewer { Content = page };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        source.TextChanged += (_, _) => InputChanged();
        criteria.TextChanged += (_, _) => InputChanged();
        submit.Click += async (_, _) => await Send();
        cancel.Click += (_, _) => { Stop(); status.Text = "Request cancelled."; Refresh(); };
        copy.Click += (_, _) => CopyResponse();
        Closed += (_, _) => { closed = true; Stop(); };
        Refresh();
    }

    private async Task Send()
    {
        if (!submit.IsEnabled)
            return;
        using var run = new CancellationTokenSource();
        pending = run;
        string text = source.Text.Trim();
        string instruction = $"{recipe.Instruction}\n\n{recipe.Criteria}\n{criteria.Text.Trim()}";
        ClearResult();
        status.Text = PlanAccountId is null ? "Waiting for the writing service…" : "Waiting for ChatGPT…";
        Refresh();
        try
        {
            var answer = await send(text, instruction, run.Token);
            if (!ReferenceEquals(pending, run) || !allowed())
                return;
            if (answer.Preview is { } preview)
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
                    "chatgpt_limit" => "Your ChatGPT plan’s current usage limit was reached. Try again later.",
                    "chatgpt_sign_in" => "Open Connections to reconnect your ChatGPT plan.",
                    "chatgpt_no_model" => "Your ChatGPT plan did not offer a model. Check your connection and try again.",
                    "chatgpt_unavailable" => "ChatGPT is unavailable. Check your connection and try again.",
                    "invalid_request" => "Check both fields for unsupported characters and try again.",
                    "timeout" => "The writing service timed out. Try again.",
                    _ => "The writing service did not return a response."
                };
            }
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested) { }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or
            System.Text.Json.JsonException or OperationCanceledException or System.Runtime.InteropServices.COMException)
        {
            if (ReferenceEquals(pending, run))
                status.Text = "TypeOn couldn’t use the writing service. Check your connection and try again.";
        }
        finally
        {
            if (ReferenceEquals(pending, run))
            {
                pending = null;
                Refresh();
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

    private void CopyResponse()
    {
        if (closed || !allowed() || result.Visibility != Visibility.Visible)
            return;
        try
        {
            var data = new DataPackage();
            data.SetText(result.Text);
            bool copied = Clipboard.SetContentWithOptions(data,
                new ClipboardContentOptions { IsAllowedInHistory = false, IsRoamable = false });
            status.Text = copied ? "Response copied." : "TypeOn couldn’t copy the response. Try again.";
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            status.Text = "TypeOn couldn’t copy the response. Try again.";
        }
    }

    private void Refresh()
    {
        submit.IsEnabled = !closed && pending is null && allowed() &&
            !string.IsNullOrWhiteSpace(source.Text) && !string.IsNullOrWhiteSpace(criteria.Text);
        cancel.IsEnabled = pending is not null;
    }

    private static TextBox TextEntry(string name, int maxLength, double minHeight) => new()
    {
        Header = name, MaxLength = maxLength, MinHeight = minHeight, MaxHeight = 280,
        TextWrapping = TextWrapping.Wrap, AcceptsReturn = true
    };
}
