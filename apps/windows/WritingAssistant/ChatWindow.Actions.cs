using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.UI.Core;

namespace WritingAssistant;

internal sealed partial class ChatWindow
{
    private sealed record WritingAction(string Command, string Label, string Icon, string Instruction)
    {
        public override string ToString() => $"/{Command}   {Label}";
    }

    private static readonly WritingAction[] WritingActions =
    [
        new("summarize", "Summarize", "\uE8A5", "Summarize the attached passage in a few clear points."),
        new("explain", "Explain", "\uE721", "Explain the attached passage in plain language."),
        new("brainstorm", "Brainstorm", "\uEA80", "Brainstorm ways to develop the idea in the attached passage. Give a short outline and keep the original draft intact."),
        new("feedback", "Give feedback", "\uE8BD", "Give concise feedback on the attached passage."),
        new("improve", "Improve tone & grammar", "\uE945", "Improve the tone and grammar of the attached passage while keeping its meaning and important details."),
        new("selection", "Summarize selected text", "\uE70F", "Summarize the selected passage. Keep its main point and important details."),
    ];

    private readonly TextBlock noCommands = new()
    {
        Text = "No matching commands.", Padding = new Thickness(8, 6, 8, 6), FontSize = 13,
    };
    private readonly List<Button> commandChoices = [];
    private int highlightedCommand;

    private string PassageInstruction => passageShortcut() is { } chord
        ? $"To choose a passage, select text in the editor and press {chord}."
        : "Set Open chat with selection in Preferences → Keyboard shortcuts to choose a passage.";

    internal void RefreshPassageHint()
    {
        passageHint.Text = PassageInstruction;
        passageHint.Visibility = access?.ChatAttachments == true && status.Text != passageHint.Text
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool TryAttachPassage()
    {
        if (offered is not { } candidate || access?.ChatAttachments != true || !CanOffer || !contextAllowed())
            return false;
        chat.Attach(candidate);
        offered = null;
        status.Text = "Passage attached.";
        trace("ChatAttached");
        ShowState();
        return true;
    }

    private void ShowAttachmentHint()
    {
        status.Text = chat.Attachment is not null ? "Remove the attached passage to choose another." :
            access?.Chat != true ? "Connect ChatGPT or a writing service to attach a passage." :
            access.ChatAttachments ? PassageInstruction : "This account can send messages without attachments.";
    }

    private void ApplyWritingAction(WritingAction action)
    {
        CloseCommands();
        draftAction = action;
        prompt.Text = action.Instruction;
        if (chat.Attachment is null && !TryAttachPassage())
            ShowAttachmentHint();
        prompt.Focus(FocusState.Programmatic);
        prompt.SelectionStart = prompt.Text.Length;
        ShowState();
    }

    private bool IsCommandInput => prompt.Text.StartsWith('/') && !prompt.Text.Contains('\n') && !prompt.Text.Contains('\r');

    private void PromptChanged()
    {
        if (draftAction is { } action && prompt.Text != action.Instruction)
            draftAction = null;
        if (IsCommandInput && prompt.IsEnabled)
            ShowCommands(prompt.Text[1..].Trim());
        else
            CloseCommands();
        ShowState();
    }

    private void ToggleCommands()
    {
        if (commandCard.Visibility == Visibility.Visible)
        {
            CloseCommands();
            return;
        }
        ShowCommands(IsCommandInput ? prompt.Text[1..].Trim() : "");
        if (commandChoices.Count > 0)
            commandChoices[0].Focus(FocusState.Programmatic);
    }

    private void ShowCommands(string query)
    {
        if (access is { ChatAttachments: false })
        {
            CloseCommands();
            ShowAttachmentHint();
            return;
        }
        commandChoices.Clear();
        commandList.Children.Clear();
        foreach (var action in WritingActions.Where(action => action.Command.StartsWith(query, StringComparison.OrdinalIgnoreCase) ||
            action.Label.Contains(query, StringComparison.OrdinalIgnoreCase)))
        {
            var choice = new Button
            {
                Content = new TextBlock { Text = action.ToString(), TextWrapping = TextWrapping.Wrap }, Tag = action, Foreground = primary,
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(8, 4, 8, 4), FontSize = 13, BorderThickness = new Thickness(0),
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(choice, action.ToString());
            choice.Click += (_, _) => ApplyWritingAction(action);
            commandChoices.Add(choice);
            commandList.Children.Add(choice);
        }
        HighlightCommand(0);
        noCommands.Visibility = commandChoices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        commandCard.Visibility = Visibility.Visible;
    }

    private void HighlightCommand(int index)
    {
        highlightedCommand = index;
        for (int position = 0; position < commandChoices.Count; position++)
            commandChoices[position].Background = position == index ? ownMessage : transparent;
    }

    private void CloseCommands() => commandCard.Visibility = Visibility.Collapsed;

    private async void HandlePromptKey(object sender, KeyRoutedEventArgs args)
    {
        if (commandCard.Visibility == Visibility.Visible)
        {
            if (args.Key == VirtualKey.Escape)
            {
                args.Handled = true;
                CloseCommands();
                return;
            }
            if (args.Key is VirtualKey.Down or VirtualKey.Up && commandChoices.Count > 0)
            {
                args.Handled = true;
                int offset = args.Key == VirtualKey.Down ? 1 : -1;
                HighlightCommand(Math.Clamp(highlightedCommand + offset, 0, commandChoices.Count - 1));
                commandChoices[highlightedCommand].StartBringIntoView();
                return;
            }
        }
        if (args.Key != VirtualKey.Enter || (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift) & CoreVirtualKeyStates.Down) != 0)
            return;
        args.Handled = true;
        if (commandCard.Visibility == Visibility.Visible && commandChoices.Count > 0)
            ApplyWritingAction((WritingAction)commandChoices[highlightedCommand].Tag);
        else if (IsCommandInput)
            ShowCommands(prompt.Text[1..].Trim());
        else if (commandCard.Visibility != Visibility.Visible)
            await Send();
    }

    private void HandleCommandKey(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Escape)
        {
            args.Handled = true;
            CloseCommands();
            prompt.Focus(FocusState.Programmatic);
        }
    }
}
