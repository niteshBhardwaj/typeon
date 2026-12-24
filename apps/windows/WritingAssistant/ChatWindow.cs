using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TypeOn.Inference;
using TypeOn.Preferences;
using WritingAssistant.Engine;
using Windows.UI;

namespace WritingAssistant;

internal sealed partial class ChatWindow : UserControl, IDisposable
{
    internal sealed record Plan(string AccountId, Func<InferenceRequest, CancellationToken, Task<InferenceAttempt>> Send);

    private readonly InferenceClient client;
    private readonly PreferenceAccount? account;
    private readonly Func<PreferenceAccount, string> readKey;
    private readonly Plan? plan;
    private readonly Func<bool> contextAllowed;
    private readonly Action<string> trace;
    private readonly Func<string?> passageShortcut;
    private readonly string locale;
    private readonly DesktopChat chat = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly SolidColorBrush canvas = new();
    private readonly SolidColorBrush surface = new();
    private readonly SolidColorBrush inset = new();
    private readonly SolidColorBrush stroke = new();
    private readonly SolidColorBrush primary = new();
    private readonly SolidColorBrush secondary = new();
    private readonly SolidColorBrush accent = new();
    private readonly SolidColorBrush ownMessage = new();
    private readonly Grid panel = new() { Padding = new(24, 20, 24, 16), MaxWidth = 1000, RowSpacing = 14,
        HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly StackPanel transcript = new() { Spacing = 12 };
    private int responseNumber;
    private readonly ScrollViewer history = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private Border? contextCard;
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private readonly ScrollViewer emptyState = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
    };
    private readonly TextBlock passageHint = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private readonly TextBlock source = new() { TextWrapping = TextWrapping.Wrap, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
    private readonly TextBlock passage = new() { TextWrapping = TextWrapping.Wrap, FontSize = 13, MaxHeight = 76,
        MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBox prompt = new() { PlaceholderText = "Ask about your writing… (or type / for commands)",
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxLength = 1024,
        MinHeight = 36, MaxHeight = 100, Padding = new(8, 7, 8, 7), FontSize = 14 };
    private readonly Button attach = new();
    private readonly Button remove = new() { Content = "×", Width = 30, Height = 30, Padding = new Thickness(0),
        FontSize = 20, Background = new SolidColorBrush(Color.FromArgb(0, 255, 255, 255)), BorderThickness = new Thickness(0) };
    private readonly Button send = new();
    private readonly Button cancel = new();
    private bool readingEarlier;
    private double lastChatOffset;
    private readonly Button latest = new() { Content = "Jump to latest", Visibility = Visibility.Collapsed };
    private readonly Button reset = new();
    private readonly Button checkAccess = new() { Content = "Check access" };
    private readonly Button connections = new() { Content = "Open Connections" };
    private InferenceCapabilities? access;
    private ChatAttachment? offered;
    private CancellationTokenSource? pending;
    private bool checkingAccess;
    private bool closed;
    private WritingAction? draftAction;

    public ChatWindow(InferenceClient client, PreferenceAccount? account, Func<PreferenceAccount, string> readKey,
        string locale, Func<bool> contextAllowed, Action<string> trace, Plan? plan, Func<string?> passageShortcut,
        Action openConnections, Action returnToTools)
    {
        (this.client, this.account, this.readKey, this.locale, this.contextAllowed, this.trace, this.plan) =
            (client, account, readKey, locale, contextAllowed, trace, plan);
        this.passageShortcut = passageShortcut;
        InitializeLayout(openConnections, returnToTools);
        ShowState();
        _ = CheckAccess();
    }

    public string? PlanAccountId => plan?.AccountId;

    internal void SetTheme(bool dark)
    {
        RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        var colors = InlineCardPalette.For(dark);
        canvas.Color = InlineCardPalette.ToXamlColor(colors.Canvas);
        surface.Color = InlineCardPalette.ToXamlColor(colors.Surface);
        inset.Color = InlineCardPalette.ToXamlColor(colors.Inset);
        stroke.Color = InlineCardPalette.ToXamlColor(colors.Border);
        primary.Color = InlineCardPalette.ToXamlColor(colors.Ink);
        secondary.Color = InlineCardPalette.ToXamlColor(colors.Muted);
        accent.Color = InlineCardPalette.ToXamlColor(WorkspaceLayout.HighContrast ? colors.Ink : colors.Accent);
        ownMessage.Color = InlineCardPalette.ToXamlColor(
            WorkspaceLayout.HighContrast ? colors.Inset : colors.Selected);
        ApplyLayoutTheme(dark);
    }

    private static StackPanel Buttons(params Button[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var button in buttons)
            row.Children.Add(button);
        return row;
    }

    public void Dispose()
    {
        if (closed)
            return;
        closed = true;
        Stop();
        lifetime.Cancel();
        chat.RemoveAttachment();
        offered = null;
    }

    public bool CanOffer => !closed && (access?.ChatAttachments == true || access is null && account is not null) &&
        chat.Attachment is null && pending is null;

    public void Offer(ChatAttachment attachment)
    {
        if (!CanOffer || !contextAllowed())
            return;
        offered = attachment;
        status.Text = "";
        trace("ChatPassageOffered");
        ShowState();
    }

    public bool RecheckContext()
    {
        if (!contextAllowed() && (chat.Attachment is not null || offered is not null))
        {
            Remove("The source app is no longer available for sharing.");
            return false;
        }
        return true;
    }

    private async Task CheckAccess()
    {
        if (closed || checkingAccess)
            return;
        if (plan is not null)
        {
            ApplyAccess(new(plan.AccountId, true, true));
            ShowState();
            return;
        }
        if (account is null)
        {
            status.Text = "Connect an AI provider to use chat.";
            return;
        }
        checkingAccess = true;
        status.Text = "Checking chat access…";
        ShowState();
        try
        {
            var settings = await client.ChatAccess(account, readKey(account), lifetime.Token);
            if (!closed)
                ApplyAccess(settings);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (IsAccountError(error))
        {
            if (!closed)
                ApplyAccess(null);
        }
        finally
        {
            checkingAccess = false;
            if (!closed)
                ShowState();
        }
    }

    private void ApplyAccess(InferenceCapabilities? settings)
    {
        bool removed = chat.Attachment is not null && settings?.ChatAttachments != true;
        access = settings;
        if (settings?.ChatAttachments != true)
        {
            chat.RemoveAttachment();
            offered = null;
            CloseCommands();
        }
        status.Text = settings switch
        {
            null => "TypeOn couldn’t verify chat access. Try Check access again.",
            { Chat: false } => "Chat is unavailable for this account.",
            { ChatAttachments: false } => "This account can send messages without attachments.",
            _ => "",
        };
        if (removed) status.Text = "Attachment removed. " + status.Text;
        trace(settings switch
        {
            null => "ChatAccessUnavailable",
            { Chat: false } => "ChatAccessDenied",
            { ChatAttachments: false } => "ChatAccessPromptOnly",
            _ => "ChatAccessGranted",
        });
    }

    private async Task Send()
    {
        if (!send.IsEnabled || !RecheckContext())
            return;
        if (draftAction is not null && chat.Attachment is null && !TryAttachPassage())
        {
            ShowAttachmentHint();
            return;
        }
        CloseCommands();
        using var turn = new CancellationTokenSource();
        pending = turn;
        bool focusCancel = prompt.FocusState != FocusState.Unfocused || send.FocusState != FocusState.Unfocused;
        string message = prompt.Text.Trim();
        status.Text = plan is null ? "Waiting for the writing service…" : WritingAssistant.Engine.AiEndpoint.IsCustom(PlanAccountId) ? "Waiting for API…" : "Waiting for ChatGPT…";
        ShowState();
        if (focusCancel) cancel.Focus(FocusState.Programmatic);
        try
        {
            Func<InferenceRequest, CancellationToken, Task<InferenceAttempt>> sender;
            if (plan is not null)
            {
                sender = plan.Send;
            }
            else if (account is not null)
            {
                string key = readKey(account);
                var checkedAccess = await client.ChatAccess(account, key, turn.Token);
                if (!ReferenceEquals(pending, turn))
                    return;
                bool hadAttachment = chat.Attachment is not null;
                if (checkedAccess != access)
                {
                    ApplyAccess(checkedAccess);
                    ShowState();
                }
                // Never silently turn a passage request into a prompt-only message.
                if (checkedAccess?.Chat != true || hadAttachment && !checkedAccess.ChatAttachments)
                    return;
                status.Text = "Waiting for the writing service…";
                sender = (input, token) => client.Preview(account, key, input, token);
            }
            else return;

            if (!RecheckContext()) return;
            var attachment = chat.Attachment;
            trace(attachment is null ? "ChatSendingPromptOnly" : "ChatSendingAttachment");
            var reply = await chat.Send(sender, locale, message, turn.Token);
            if (!ReferenceEquals(pending, turn))
                return;
            if (reply.Preview is { } response)
            {
                AddExchange(message + (attachment is null ? "" : $"\nAttached: {attachment.Name}"),
                    string.Join("\n\n", response.Alternatives));
                prompt.Text = "";
                status.Text = $"Response {responseNumber} ready.";
                trace("ChatResponseShown");
            }
            else
            {
                status.Text = ChatFailureMessage(reply.Failure);
                if (account is not null && reply.Failure is ("inference_not_allowed" or "chat_attachment_not_allowed"))
                    ApplyAccess(new(account.Id, reply.Failure == "chat_attachment_not_allowed", false));
                if (reply.Failure == "chatgpt_sign_in")
                {
                    access = null;
                    if (attachment is not null) status.Text = "Attachment removed. " + status.Text;
                    chat.RemoveAttachment();
                    offered = null;
                }
                trace("ChatResponseRejected");
            }
        }
        catch (OperationCanceledException) when (turn.IsCancellationRequested) { }
        catch (Exception error) when (IsAccountError(error))
        {
            if (ReferenceEquals(pending, turn))
                status.Text = "TypeOn couldn’t use this account to send the message.";
        }
        finally
        {
            if (ReferenceEquals(pending, turn))
            {
                bool returnFocus = cancel.FocusState != FocusState.Unfocused;
                pending = null;
                ShowState();
                if (returnFocus && prompt.IsEnabled) prompt.Focus(FocusState.Programmatic);
            }
        }
    }

    private static string ChatFailureMessage(string? failure) => failure switch
    {
        "inference_not_allowed" => "Chat is unavailable for this account.",
        "chat_attachment_not_allowed" => "This account can send messages without attachments.",
        "daily_limit" or "rate_limit" or "usage_limit" => "The chat allowance was reached.",
        string api when api.StartsWith("api_", StringComparison.Ordinal) => RewriteWindow.Explain(api),
        "chatgpt_limit" => "Your ChatGPT plan’s current chat limit was reached. Try again later.",
        "chatgpt_sign_in" => "Reconnect your ChatGPT plan and try again.",
        "chatgpt_no_model" => "Your connected ChatGPT plan has no model available for chat.",
        "chatgpt_model_unavailable" => "The selected chat model is unavailable. Choose another in Preferences.",
        "policy_changed" => "Chat access changed. Review your connection and try again.",
        "sensitive_passage" => "Your settings protect some of this text. Remove it before sending.",
        "timeout" => "The writing service timed out. You can send the message again.",
        _ => "TypeOn couldn’t get a chat response. You can send the message again.",
    };

    private void AddExchange(string message, string response)
    {
        // Keep the reading position when a reply arrives while reading older turns.
        double offset = history.VerticalOffset;
        bool follow = !readingEarlier;
        if (transcript.Children.Count >= 13)
        {
            offset = Math.Max(0, offset - ((FrameworkElement)transcript.Children[0]).ActualHeight - transcript.Spacing);
            transcript.Children.RemoveAt(0);
        }
        var exchange = new StackPanel { Spacing = 12 };
        responseNumber++;
        AddTurn(exchange, "You", message);
        AddTurn(exchange, plan is null ? "TypeOn" : WritingAssistant.Engine.AiEndpoint.IsCustom(PlanAccountId) ? "API" : "ChatGPT", response);
        transcript.Children.Add(exchange);
        history.Visibility = Visibility.Visible;
        emptyState.Visibility = Visibility.Collapsed;
        panel.UpdateLayout();
        // Position the entire Copy button immediately, including during rapid replies.
        history.ChangeView(null, follow ? history.ScrollableHeight : offset, null, disableAnimation: true);
    }

    private void AddTurn(StackPanel exchange, string speaker, string text)
    {
        var turn = new StackPanel { Spacing = 5 };
        turn.Children.Add(new TextBlock
        {
            Text = speaker, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = secondary,
        });
        turn.Children.Add(new TextBlock
        {
            Text = text, FontSize = 15, TextWrapping = TextWrapping.Wrap,
            Foreground = primary,
            IsTextSelectionEnabled = true,
        });
        var bubble = Card(turn, speaker == "You" ? ownMessage : surface, stroke);
        bubble.MaxWidth = 900;
        bubble.HorizontalAlignment = speaker == "You" ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        exchange.Children.Add(bubble);
        if (speaker != "You")
        {
            var copy = new Button
            {
                Content = "Copy",
                HorizontalAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(8, 4, 8, 4),
                Background = new SolidColorBrush(Color.FromArgb(0, 255, 255, 255)),
                BorderThickness = new Thickness(0),
            };
            AutomationProperties.SetName(copy, $"Copy response {responseNumber}");
            AutomationProperties.SetAutomationId(copy, $"ChatCopy{responseNumber}");
            copy.Click += (_, _) =>
            {
                status.Text = WritingClipboard.TryCopy(text, privateContent: true)
                    ? "Response copied." : "The clipboard is unavailable. Try again.";
            };
            exchange.Children.Add(copy);
        }
    }

    private void Remove(string message)
    {
        Stop();
        chat.RemoveAttachment();
        offered = null;
        status.Text = message;
        trace("ChatAttachmentRemoved");
        ShowState();
    }

    private void Reset()
    {
        Remove("");
        transcript.Children.Clear();
        readingEarlier = false;
        lastChatOffset = 0;
        latest.Visibility = Visibility.Collapsed;
        responseNumber = 0;
        draftAction = null;
        prompt.Text = "";
        CloseCommands();
        ShowState();
        trace("ChatCleared");
        if (prompt.IsEnabled) prompt.Focus(FocusState.Programmatic);
    }

    private void Stop()
    {
        var turn = pending;
        pending = null;
        turn?.Cancel();
    }

    private void ShowState()
    {
        var attached = chat.Attachment;
        var candidate = access?.ChatAttachments == true ? offered : null;
        source.Text = attached is not null ? $"Attached text from {attached.Name}" : candidate is not null
            ? $"Selected text from {candidate.Name}" : "";
        passage.Text = (attached ?? candidate)?.Text ?? "";
        passage.Visibility = (attached ?? candidate) is not null ? Visibility.Visible : Visibility.Collapsed;
        if (contextCard is not null)
            contextCard.Visibility = (attached ?? candidate) is not null ? Visibility.Visible : Visibility.Collapsed;
        attach.IsEnabled = pending is null;
        bool restricted = access is { ChatAttachments: false };
        var passageVisibility = restricted ? Visibility.Collapsed : Visibility.Visible;
        attach.Visibility = commandsButton.Visibility = passageVisibility;
        emptyPrompt.Text = restricted ? "Ask a question about writing." : "Ask about a passage or choose a writing action above.";
        prompt.PlaceholderText = restricted ? "Ask about your writing…" : "Ask about your writing… (or type / for commands)";
        foreach (var action in writingActionButtons)
        {
            action.Visibility = passageVisibility;
            action.IsEnabled = pending is null && !checkingAccess;
        }
        remove.Visibility = (attached ?? candidate) is not null ? Visibility.Visible : Visibility.Collapsed;
        prompt.IsEnabled = send.IsEnabled = access?.Chat == true && pending is null && !checkingAccess;
        send.IsEnabled &= !string.IsNullOrWhiteSpace(prompt.Text) && !IsCommandInput;
        commandsButton.IsEnabled = prompt.IsEnabled;
        reset.IsEnabled = access?.Chat == true || !string.IsNullOrEmpty(prompt.Text) || transcript.Children.Count > 0;
        send.Visibility = pending is null ? Visibility.Visible : Visibility.Collapsed;
        cancel.IsEnabled = pending is not null;
        cancel.Visibility = pending is not null ? Visibility.Visible : Visibility.Collapsed;
        checkAccess.Visibility = account is not null && access?.ChatAttachments != true ? Visibility.Visible : Visibility.Collapsed;
        checkAccess.IsEnabled = !checkingAccess && pending is null;
        connections.Visibility = access?.Chat != true ? Visibility.Visible : Visibility.Collapsed;
        history.Visibility = transcript.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        emptyState.Visibility = history.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        UpdateConnectionStatus();
        RefreshPassageHint();
    }

    private static bool IsAccountError(Exception error) => error is ArgumentException or IOException or UnauthorizedAccessException
        or System.Runtime.InteropServices.COMException;

    private static Border Card(UIElement content, Brush background, Brush stroke) => new()
    {
        Background = background, BorderBrush = stroke, BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(16), Padding = new Thickness(14), Child = content,
    };

}
