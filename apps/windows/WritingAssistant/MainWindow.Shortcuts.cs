using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using TypeOn.Preferences;
using WritingAssistant.Engine;

namespace WritingAssistant;

public sealed partial class MainWindow
{
    private static readonly ShortcutModifiers[] shortcutModifiers =
    [
        ShortcutModifiers.Ctrl | ShortcutModifiers.Shift,
        ShortcutModifiers.Alt | ShortcutModifiers.Shift,
        ShortcutModifiers.Ctrl | ShortcutModifiers.Alt,
        ShortcutModifiers.Ctrl | ShortcutModifiers.Alt | ShortcutModifiers.Shift,
    ];

    private readonly ShortcutPreferences shortcutPreferences;
    private string shortcutLoadStatus = "";
    private PreferenceWriter<InlineJumpOption> jumpWriter = null!;
    private InlineJumpOption inlineJumpOption = new(false);

    private void InitializeInlineJumpOption(StartupSetting<InlineJumpOption> setting)
    {
        inlineJumpOption = setting.Value ?? inlineJumpOption;
        jumpWriter = new(inlineJumpOption, value => PreferenceFiles.Save(setting.Path, value), (previous, _) =>
        {
            inlineJumpOption = previous;
            ShowInlineJumpOptions();
            ShortcutStatus.Text = "TypeOn couldn’t save the Notepad review options.";
        });
        if (setting.Error is not null)
        {
            ShortcutStatus.Text = "TypeOn couldn’t load the Notepad review options.";
        }
        ShowInlineJumpOptions();
    }

    private void SaveInlineJumpOption(object sender, RoutedEventArgs args)
    {
        inlineJumpOption = new(OpenInlineAfterJump.IsChecked == true, ContinueAfterAccept.IsChecked == true);
        ShortcutStatus.Text = "";
        jumpWriter.Queue(inlineJumpOption);
    }

    private void ShowInlineJumpOptions()
    {
        OpenInlineAfterJump.IsChecked = inlineJumpOption.OpenReplacements;
        ContinueAfterAccept.IsChecked = inlineJumpOption.ContinueAfterAccept;
    }

    internal sealed record InlineJumpOption(bool OpenReplacements, bool ContinueAfterAccept = false);

    private void InitializeShortcuts(bool loaded)
    {
        if (!loaded)
        {
            shortcutLoadStatus = "TypeOn couldn’t load saved shortcuts. Defaults are selected.";
        }
        ShortcutModifierChoice.ItemsSource = shortcutModifiers.Select(ShortcutChord.ModifierName).ToArray();
        ShortcutCommand.ItemsSource = shortcutPreferences.Actions.Select(action => action switch
        {
            ShortcutAction.Review => "Open review",
            ShortcutAction.ReviewDocument => "Open whole-document review in Notepad",
            ShortcutAction.ReviewAtCaret => "Open inline suggestions at the caret",
            ShortcutAction.NextIssue => "Jump to the next issue in Notepad",
            ShortcutAction.PreviousIssue => "Jump to the previous issue in Notepad",
            ShortcutAction.UndoInlineDismiss => "Undo the last inline dismissal in Notepad",
            ShortcutAction.PickSnippet => "Open snippet picker",
            ShortcutAction.CreateSnippet => "Create a snippet",
            ShortcutAction.Rewrite => "Draft or rewrite",
            ShortcutAction.ChatWithSelection => "Open chat with selection",
            _ => throw new ArgumentOutOfRangeException(nameof(action)),
        }).ToArray();
        ShortcutCommand.SelectedIndex = 0;
    }

    private void OnShortcutActionChanged(object sender, SelectionChangedEventArgs args)
    {
        RefreshShortcutEditor();
        ShortcutStatus.Text = shortcutLoadStatus;
    }

    private void RefreshShortcutEditor()
    {
        if (ShortcutCommand.SelectedIndex < 0)
            return;
        ShortcutAction action = shortcutPreferences.Actions[ShortcutCommand.SelectedIndex];
        ShortcutChord? saved = shortcutPreferences.Get(action);
        ShortcutChord? active = tray?.ActiveShortcut(action);
        CurrentShortcut.Text = active is { } chord ? $"Current shortcut · {chord}" :
            saved is not null ? $"{saved} is unavailable" : "No shortcut assigned";
        ShortcutModifierChoice.SelectedIndex = saved is { } selected ? Array.IndexOf(shortcutModifiers, selected.Modifiers) : 0;
        ShortcutKey.Text = saved?.KeyName ?? "";
        SaveShortcutButton.IsEnabled = tray is not null;
        bool hasDefault = shortcutPreferences.Default(action) is not null;
        RestoreShortcutButton.Content = hasDefault ? "Restore default" : "Remove shortcut";
        RestoreShortcutButton.IsEnabled = tray is not null && (hasDefault || saved is not null);
    }

    private void SaveShortcut(object sender, RoutedEventArgs args)
    {
        if (ShortcutCommand.SelectedIndex < 0 || ShortcutModifierChoice.SelectedIndex < 0)
            return;
        if (!ShortcutChord.TryParse(shortcutModifiers[ShortcutModifierChoice.SelectedIndex], ShortcutKey.Text, out var chord))
        {
            ShortcutStatus.Text = "Enter a key from A to Z, 0 to 9, or F1 to F11.";
            ShortcutKey.Focus(FocusState.Programmatic);
            return;
        }
        ChangeShortcut(shortcutPreferences.Actions[ShortcutCommand.SelectedIndex], chord, restoring: false);
    }

    private void RestoreShortcut(object sender, RoutedEventArgs args)
    {
        if (ShortcutCommand.SelectedIndex < 0)
            return;
        ShortcutAction action = shortcutPreferences.Actions[ShortcutCommand.SelectedIndex];
        ChangeShortcut(action, shortcutPreferences.Default(action), restoring: true);
    }

    private void ChangeShortcut(ShortcutAction action, ShortcutChord? chord, bool restoring)
    {
        if (tray is null)
            return;
        if (chord is { } chosen && shortcutPreferences.Conflicts(action, chosen))
        {
            ShortcutStatus.Text = $"{chord} is already used by TypeOn. Choose another shortcut.";
            return;
        }
        ShortcutChange result = tray.ChangeShortcut(action, chord, () =>
        {
            try
            {
                shortcutPreferences.Save(action, chord);
                return true;
            }
            catch (Exception error) when (IsPreferenceError(error)) { return false; }
        });
        if (result == ShortcutChange.Applied)
        {
            shortcutLoadStatus = "";
            RefreshShortcutEditor();
            UpdateShortcutHints();
        }
        ShortcutStatus.Text = result switch
        {
            ShortcutChange.Applied when chord is null => "Shortcut removed.",
            ShortcutChange.Applied => restoring ? $"Default restored · {chord}" : $"Shortcut saved · {chord}",
            ShortcutChange.InUse => $"{chord} is already in use. Choose another shortcut.",
            ShortcutChange.NotSaved => "TypeOn couldn’t save your shortcut. Your previous setting is still in place.",
            _ => $"Windows couldn’t register {chord}. Choose another shortcut.",
        };
    }

    private void UpdateShortcutHints()
    {
        ShortcutChord? review = tray?.ActiveShortcut(ShortcutAction.Review) ??
            (tray?.HasAlternateReview == true ? ShortcutPreferences.AlternateReview : null);
        string route = review is { } chord ? $"Quick review in other apps · {chord}" :
            FloatingLauncherActive ? "Open review from the floating TypeOn icon." :
            "Set a review shortcut or enable the floating icon.";
        TrayStatus.Text = tray is { IsRegistered: true } ? route : $"The notification icon is unavailable. {route}";
        FirstUseNotepadHint.Text = (FloatingLauncherActive, review) switch
        {
            (true, { } key) => $"Open the sample, then click the floating TypeOn icon or press {key} in Notepad.",
            (false, { } key) => $"Open the sample, then press {key} in Notepad.",
            (true, null) => "Open the sample, then click the floating TypeOn icon.",
            _ => "Enable the floating icon or set a keyboard shortcut before trying review in Notepad.",
        };

        var snippets = new List<string>();
        if (tray?.ActiveShortcut(ShortcutAction.PickSnippet) is { } pick)
            snippets.Add($"{pick} opens the picker.");
        if (tray?.ActiveShortcut(ShortcutAction.CreateSnippet) is { } create)
            snippets.Add($"{create} creates a snippet.");
        AutomationProperties.SetHelpText(SnippetTool, string.Join(" ", snippets));
        AutomationProperties.SetHelpText(ChatTool, tray?.ActiveShortcut(ShortcutAction.ChatWithSelection) is { } chat
            ? $"{chat} offers the focused passage for attachment." : "");
        RewriteShortcutHint.Text = tray?.ActiveShortcut(ShortcutAction.Rewrite) is { } rewrite
            ? $"Press {rewrite} in a supported field to draft or rewrite." : "";
        string pencilHint = tray?.ActiveShortcut(ShortcutAction.Rewrite) is { } binding
            ? $"Write with TypeOn ({binding})" : "Write with TypeOn";
        Microsoft.UI.Xaml.Controls.ToolTipService.SetToolTip(DeskWritingDot, pencilHint);
        writingDot?.SetHint(pencilHint);
        RewriteShortcutHint.Visibility = RewriteShortcutHint.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }
}
