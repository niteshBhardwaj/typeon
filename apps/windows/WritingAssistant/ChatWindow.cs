using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media;
using TypeOn.Inference;
using TypeOn.Preferences;
using Windows.ApplicationModel.DataTransfer;
using WritingAssistant.Engine;
using Windows.UI;

namespace WritingAssistant;

internal sealed class ChatWindow : UserControl, IDisposable
{
    internal sealed record Plan(string AccountId, Func<InferenceRequest, CancellationToken, Task<InferenceAttempt>> Send);

    private readonly InferenceClient client;
    private readonly PreferenceAccount? account;
    private readonly Func<PreferenceAccount, string> readKey;
    private readonly Plan? plan;
    private readonly Func<bool> contextAllowed;
    private readonly Action<string> trace;
    private readonly string locale;
    private readonly DesktopChat chat = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly Grid panel = new() { Padding = new(28, 24, 28, 28), MaxWidth = 1280, RowSpacing = 18,
        RequestedTheme = ElementTheme.Light, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly StackPanel transcript = new() { Spacing = 12 };
    private readonly ScrollViewer history = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private Border? historyCard;
    private Border? contextCard;
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 13 };
    private readonly TextBlock emptyState = new() { Text = "Ask about a passage or choose a writing action above.",
        TextWrapping = TextWrapping.Wrap, FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock source = new() { TextWrapping = TextWrapping.Wrap, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
    private readonly TextBlock passage = new() { TextWrapping = TextWrapping.Wrap, FontSize = 13, MaxHeight = 76,
        MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBox prompt = new() { PlaceholderText = "Ask about your writing", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
        MaxLength = 1024, MinHeight = 64, MaxHeight = 120, Padding = new(14), FontSize = 15 };
    private readonly Button attach = new() { Content = "Attach passage" };
    private readonly Button remove = new() { Content = "×", Width = 30, Height = 30, Padding = new Thickness(0),
        FontSize = 20, Background = new SolidColorBrush(Color.FromArgb(0, 255, 255, 255)), BorderThickness = new Thickness(0) };
    private readonly Button send = new() { Content = "Send" };
    private readonly Button cancel = new() { Content = "Cancel response" };
    private readonly Button reset = new() { Content = "New chat" };
    private readonly Button checkAccess = new() { Content = "Check access" };
    private readonly Button connections = new() { Content = "Open Connections" };
    private readonly Button back = new() { Content = "‹ Writing tools" };
    private InferenceCapabilities? access;
    private ChatAttachment? offered;
    private CancellationTokenSource? pending;
    private bool checkingAccess;
    private bool closed;

    public ChatWindow(InferenceClient client, PreferenceAccount? account, Func<PreferenceAccount, string> readKey,
        string locale, Func<bool> contextAllowed, Action<string> trace, Plan? plan, Action openConnections, Action returnToTools)
    {
        (this.client, this.account, this.readKey, this.locale, this.contextAllowed, this.trace, this.plan) =
            (client, account, readKey, locale, contextAllowed, trace, plan);
        var canvas = ThemeBrush("ApplicationPageBackgroundThemeBrush", Color.FromArgb(255, 242, 245, 250));
        var surface = ThemeBrush("CardBackgroundFillColorDefaultBrush", Color.FromArgb(255, 255, 255, 255));
        var inset = ThemeBrush("SubtleFillColorSecondaryBrush", Color.FromArgb(255, 244, 247, 252));
        var stroke = ThemeBrush("CardStrokeColorDefaultBrush", Color.FromArgb(255, 225, 231, 240));
        var primary = ThemeBrush("TextFillColorPrimaryBrush", Color.FromArgb(255, 32, 37, 45));
        var secondary = ThemeBrush("TextFillColorSecondaryBrush", Color.FromArgb(255, 80, 89, 104));
        panel.Background = canvas;
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foreach (GridLength height in new[]
        {
            GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto,
        })
            panel.RowDefinitions.Add(new RowDefinition { Height = height });
        transcript.ChildrenTransitions.Add(new EntranceThemeTransition { FromVerticalOffset = 8 });

        var heading = new Grid { ColumnSpacing = 12 };
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        back.Padding = new Thickness(10, 6, 10, 6);
        back.Background = new SolidColorBrush(Color.FromArgb(0, 255, 255, 255));
        back.BorderThickness = new Thickness(0);
        back.Foreground = secondary;
        AutomationProperties.SetName(back, "Return to Writing tools");
        back.Click += (_, _) => returnToTools();
        heading.Children.Add(back);
        var title = new TextBlock
        {
            Text = "Chat", FontSize = 34, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = primary, VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(title, 1);
        heading.Children.Add(title);
        var connection = new Border
        {
            Background = inset, BorderBrush = stroke, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14), Padding = new Thickness(12, 7, 12, 7),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var connectionStatus = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        connectionStatus.Children.Add(new Ellipse
        {
            Width = 9, Height = 9,
            Fill = new SolidColorBrush(plan is not null || account is not null
                ? Color.FromArgb(255, 37, 166, 104) : Color.FromArgb(255, 143, 153, 168)),
            VerticalAlignment = VerticalAlignment.Center,
        });
        connectionStatus.Children.Add(new TextBlock
        {
            Text = plan is not null ? "ChatGPT connected" : account is not null ? "TypeOn connected" : "Connect a service",
            Foreground = primary, FontSize = 13, VerticalAlignment = VerticalAlignment.Center,
        });
        connection.Child = connectionStatus;
        reset.Content = "New chat";
        reset.Background = surface;
        reset.BorderBrush = stroke;
        reset.Foreground = primary;
        reset.CornerRadius = new CornerRadius(10);
        var headerActions = Buttons(reset);
        headerActions.Children.Add(connection);
        headerActions.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(headerActions, 2);
        heading.Children.Add(headerActions);
        Grid.SetRow(heading, 0);
        panel.Children.Add(heading);

        var context = new Grid { RowSpacing = 7, ColumnSpacing = 8 };
        context.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        context.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        context.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        context.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        context.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        context.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        source.Foreground = primary;
        source.FontSize = 13;
        var documentIcon = new FontIcon { Glyph = "\uE8A5", FontSize = 18, Foreground = secondary,
            VerticalAlignment = VerticalAlignment.Center };
        Grid.SetRow(documentIcon, 0);
        Grid.SetColumn(documentIcon, 0);
        context.Children.Add(documentIcon);
        Grid.SetRow(source, 0);
        Grid.SetColumn(source, 1);
        context.Children.Add(source);
        passage.Foreground = primary;
        remove.Foreground = secondary;
        Grid.SetRow(remove, 0);
        Grid.SetColumn(remove, 2);
        AutomationProperties.SetName(remove, "Remove attached text");
        ToolTipService.SetToolTip(remove, "Remove attached text");
        context.Children.Add(remove);
        Grid.SetRow(passage, 1);
        Grid.SetColumnSpan(passage, 3);
        context.Children.Add(passage);
        Grid.SetRow(attach, 2);
        Grid.SetColumn(attach, 1);
        context.Children.Add(attach);
        contextCard = Card(context, inset, stroke);
        contextCard.Padding = new Thickness(10);
        contextCard.CornerRadius = new CornerRadius(12);
        contextCard.Visibility = Visibility.Collapsed;

        var quick = Buttons();
        foreach (var (label, instruction) in new[]
        {
            ("Summarize", "Summarize the attached passage."),
            ("Explain", "Explain the attached passage in plain language."),
            ("Brainstorm", "Brainstorm ways to develop the idea in the attached passage. Give a short outline and keep the original draft intact."),
            ("Give feedback", "Give concise feedback on the attached passage."),
        })
        {
            var button = new Button { Content = label };
            button.Click += (_, _) => { prompt.Text = instruction; prompt.Focus(FocusState.Programmatic); };
            quick.Children.Add(button);
        }
        quick.Spacing = 6;
        var discussion = new Grid { RowSpacing = 8 };
        discussion.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        discussion.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        discussion.Children.Add(quick);
        history.Content = transcript;
        history.Visibility = Visibility.Collapsed;
        AutomationProperties.SetName(history, "Conversation");
        historyCard = Card(history, surface, stroke);
        historyCard.Visibility = Visibility.Collapsed;
        Grid.SetRow(historyCard, 1);
        discussion.Children.Add(historyCard);
        emptyState.Foreground = secondary;
        Grid.SetRow(emptyState, 1);
        discussion.Children.Add(emptyState);
        Grid.SetRow(discussion, 1);
        panel.Children.Add(discussion);

        var composer = new Grid { RowSpacing = 8, ColumnSpacing = 10 };
        composer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        composer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        composer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        composer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(contextCard, 0);
        Grid.SetColumnSpan(contextCard, 2);
        composer.Children.Add(contextCard);
        prompt.BorderBrush = stroke;
        prompt.Background = surface;
        prompt.Foreground = primary;
        prompt.MinHeight = 52;
        prompt.MaxHeight = 96;
        prompt.Padding = new Thickness(12, 9, 12, 9);
        prompt.MinWidth = 100;
        prompt.PlaceholderText = "Ask about your writing";
        Grid.SetRow(prompt, 1);
        composer.Children.Add(prompt);
        var sendActions = Buttons(send, cancel);
        sendActions.VerticalAlignment = VerticalAlignment.Bottom;
        sendActions.Spacing = 6;
        Grid.SetRow(sendActions, 1);
        Grid.SetColumn(sendActions, 1);
        composer.Children.Add(sendActions);
        var composerCard = Card(composer, surface, stroke);
        composerCard.BorderBrush = stroke;
        composerCard.BorderThickness = new Thickness(2);
        prompt.GotFocus += (_, _) => composerCard.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 35, 90, 212));
        prompt.LostFocus += (_, _) => composerCard.BorderBrush = stroke;
        Grid.SetRow(composerCard, 2);
        panel.Children.Add(composerCard);

        status.Foreground = secondary;
        var footer = new StackPanel { Spacing = 6 };
        footer.Children.Add(status);
        footer.Children.Add(Buttons(checkAccess, connections));
        Grid.SetRow(footer, 3);
        panel.Children.Add(footer);
        Content = panel;

        send.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        attach.Content = "Attach text";
        attach.Foreground = secondary;
        attach.Background = new SolidColorBrush(Color.FromArgb(0, 255, 255, 255));
        attach.BorderThickness = new Thickness(0);
        attach.Padding = new Thickness(3, 1, 3, 1);
        remove.Content = "×";
        cancel.Visibility = Visibility.Collapsed;

        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        checkAccess.Content = "Check access";
        connections.Content = "Open Connections";
        checkAccess.Visibility = connections.Visibility = Visibility.Collapsed;
        attach.Click += (_, _) =>
        {
            if (offered is { } candidate && access?.ChatAttachments == true && contextAllowed())
            {
                chat.Attach(candidate);
                offered = null;
                trace("ChatAttached");
                status.Text = "Passage attached.";
                ShowState();
            }
        };
        remove.Click += (_, _) => Remove("Attachment removed.");
        send.Click += async (_, _) => await Send();
        cancel.Click += (_, _) =>
        {
            Stop();
            trace("ChatCancelled");
            status.Text = "Response cancelled.";
            ShowState();
        };
        reset.Click += (_, _) => Reset();
        checkAccess.Click += async (_, _) => await CheckAccess();
        connections.Click += (_, _) => openConnections();
        prompt.TextChanged += (_, _) => ShowState();
        ShowState();
        _ = CheckAccess();
    }

    public string? PlanAccountId => plan?.AccountId;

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
            status.Text = "Connect your ChatGPT plan to use chat.";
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
        access = settings;
        if (settings?.ChatAttachments != true)
        {
            chat.RemoveAttachment();
            offered = null;
        }
        status.Text = settings switch
        {
            null => "TypeOn couldn’t verify chat access. Try Check access again.",
            { Chat: false } => "Chat is unavailable for this account.",
            { ChatAttachments: false } => "This account can send messages without attachments.",
            _ => "To choose a passage, focus the editor and press Ctrl+Shift+F10.",
        };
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
        using var turn = new CancellationTokenSource();
        pending = turn;
        string message = prompt.Text.Trim();
        status.Text = plan is null ? "Waiting for the writing service…" : "Waiting for ChatGPT…";
        ShowState();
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
                if (checkedAccess?.Chat != true || chat.Attachment is not null && !checkedAccess.ChatAttachments)
                {
                    ApplyAccess(checkedAccess);
                    return;
                }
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
                AddTurn("You", message + (attachment is null ? "" : $"\nAttached: {attachment.Name}"));
                AddTurn(plan is null ? "TypeOn" : "ChatGPT", string.Join("\n\n", response.Alternatives));
                prompt.Text = "";
                status.Text = "";
                trace("ChatResponseShown");
            }
            else
            {
                status.Text = reply.Failure switch
                {
                    "inference_not_allowed" => "Chat is unavailable for this account.",
                    "chat_attachment_not_allowed" => "This account can send messages without attachments.",
                    "daily_limit" or "rate_limit" or "usage_limit" => "The chat allowance was reached.",
                    "chatgpt_limit" => "Your ChatGPT plan’s current chat limit was reached. Try again later.",
                    "chatgpt_sign_in" => "Open Connections to reconnect your ChatGPT plan.",
                    "chatgpt_no_model" => "Your connected ChatGPT plan has no model available for chat.",
                    "policy_changed" => "Chat access changed. Review your connection and try again.",
                    "sensitive_passage" => "Your settings protect some of this text. Remove it before sending.",
                    "timeout" => "The writing service timed out. You can send the message again.",
                    _ => "TypeOn couldn’t get a chat response. You can send the message again.",
                };
                if (account is not null && reply.Failure is ("inference_not_allowed" or "chat_attachment_not_allowed"))
                    ApplyAccess(new(account.Id, reply.Failure == "chat_attachment_not_allowed", false));
                if (reply.Failure == "chatgpt_sign_in")
                {
                    access = null;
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
                pending = null;
                ShowState();
            }
        }
    }

    private void AddTurn(string speaker, string text)
    {
        if (transcript.Children.Count == 40)
            transcript.Children.RemoveAt(0);
        var turn = new StackPanel { Spacing = 5 };
        turn.Children.Add(new TextBlock
        {
            Text = speaker, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = ThemeBrush("TextFillColorSecondaryBrush", Color.FromArgb(255, 80, 89, 104)),
        });
        turn.Children.Add(new TextBlock
        {
            Text = text, FontSize = 15, TextWrapping = TextWrapping.Wrap,
            Foreground = ThemeBrush("TextFillColorPrimaryBrush", Color.FromArgb(255, 32, 37, 45)),
            IsTextSelectionEnabled = true,
        });
        var bubble = Card(turn,
            speaker == "You" ? ThemeBrush("SubtleFillColorSecondaryBrush", Color.FromArgb(255, 228, 237, 255)) :
                ThemeBrush("CardBackgroundFillColorDefaultBrush", Color.FromArgb(255, 255, 255, 255)),
            ThemeBrush("CardStrokeColorDefaultBrush", Color.FromArgb(255, 225, 231, 240)));
        bubble.MaxWidth = 900;
        bubble.HorizontalAlignment = speaker == "You" ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        transcript.Children.Add(bubble);
        emptyState.Visibility = Visibility.Collapsed;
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
            copy.Click += (_, _) =>
            {
                var package = new DataPackage();
                package.SetText(text);
                Clipboard.SetContent(package);
                status.Text = "Response copied.";
            };
            transcript.Children.Add(copy);
        }
        if (historyCard is not null)
            historyCard.Visibility = Visibility.Visible;
        history.Visibility = Visibility.Visible;
        panel.UpdateLayout();
        history.ChangeView(null, history.ScrollableHeight, null);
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
        history.Visibility = Visibility.Collapsed;
        if (historyCard is not null)
            historyCard.Visibility = Visibility.Collapsed;
        prompt.Text = "";
        trace("ChatCleared");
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
        attach.Visibility = candidate is not null ? Visibility.Visible : Visibility.Collapsed;
        attach.IsEnabled = candidate is not null && CanOffer;
        remove.Visibility = (attached ?? candidate) is not null ? Visibility.Visible : Visibility.Collapsed;
        prompt.IsEnabled = send.IsEnabled = access?.Chat == true && pending is null && !checkingAccess;
        send.IsEnabled &= !string.IsNullOrWhiteSpace(prompt.Text);
        reset.IsEnabled = access?.Chat == true;
        cancel.IsEnabled = pending is not null;
        cancel.Visibility = pending is not null ? Visibility.Visible : Visibility.Collapsed;
        checkAccess.Visibility = account is not null && access?.ChatAttachments != true ? Visibility.Visible : Visibility.Collapsed;
        checkAccess.IsEnabled = !checkingAccess && pending is null;
        connections.Visibility = access?.Chat != true ? Visibility.Visible : Visibility.Collapsed;
    }

    private static bool IsAccountError(Exception error) => error is ArgumentException or IOException or UnauthorizedAccessException
        or System.Runtime.InteropServices.COMException;

    private static Border Card(UIElement content, Brush background, Brush stroke) => new()
    {
        Background = background, BorderBrush = stroke, BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(16), Padding = new Thickness(14), Child = content,
    };

    private static Brush ThemeBrush(string key, Color fallback) => new SolidColorBrush(fallback);
}
