using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Windows.System;
using Windows.UI.Text;
using WritingAssistant.Engine;
using static WritingAssistant.FloatingSurface;

namespace WritingAssistant;

internal sealed partial class SelectionToolsWindow
{
    private static readonly SelectionTab askTab = new(SelectionAction.Ask, "Ask");
    private bool IsAsk => !showingFixes && selectedAction == SelectionAction.Ask;
    private readonly TextBox question = Identify(new TextBox
    {
        PlaceholderText = "Ask about this selection…", TextWrapping = TextWrapping.Wrap,
        AcceptsReturn = true, MinHeight = 40, MaxHeight = 90, MaxLength = 1024,
        VerticalContentAlignment = VerticalAlignment.Top, Padding = new Thickness(11, 8, 11, 8)
    }, "SelectionQuestion", "Ask about this selection");
    private readonly TextBlock disclosure = WorkspaceLayout.Note("");
    private Button sendQuestion = null!;
    private readonly TextBlock tracked = new() { TextWrapping = TextWrapping.Wrap, FontSize = 16, LineHeight = 26, IsTextSelectionEnabled = true };
    private readonly ScrollViewer changes = new() { MaxHeight = 188, Padding = new Thickness(0) };

    private void InitializeSelectionDetails()
    {
        changes.Content = tracked;
        disclosure.FontSize = 12;
        fixes.MinHeight = 32;
        fixes.FontSize = 13;
        fixes.HorizontalAlignment = HorizontalAlignment.Left;
        fixes.Padding = new Thickness(10, 4, 10, 4);
        question.GotFocus += (_, _) => { if (IsAsk && !CardHasFocus) FocusQuestion(); };
        AutomationProperties.SetAutomationId(tracked, "SelectionChanges");
        sendQuestion = MakeButton("Send", async () => await GeneratePreview());
        question.TextChanged += (_, _) =>
        {
            if (!IsAsk || context is null) return;
            StopRequest();
            SetResult(null, "", connectRequired: !context.UsesChatGpt);
        };
        question.PreviewKeyDown += async (_, args) =>
        {
            // Read Shift for the queued Enter event, even if the keys have since been released.
            if (args.Key != VirtualKey.Enter || Microsoft.UI.Input.InputKeyboardSource
                .GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) return;
            args.Handled = true;
            if (sendQuestion.IsEnabled) await GeneratePreview();
        };
    }

    private void FocusQuestion()
    {
        SetForegroundWindow(Handle);
        if (!CardHasFocus) return;
        island.Enter();
        question.Focus(FocusState.Programmatic);
    }

    private Microsoft.UI.Xaml.Media.Brush ChangeBrush(bool addition)
    {
        if (new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast) return tracked.Foreground;
        var color = addition
            ? (dark ? (0x73, 0xE2, 0xC1) : (0x00, 0x68, 0x57))
            : (dark ? (0xFF, 0xA0, 0xA8) : (0xAB, 0x22, 0x35));
        return new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255,
            (byte)color.Item1, (byte)color.Item2, (byte)color.Item3));
    }

    private void RenderChanges(string? result)
    {
        tracked.Inlines.Clear();
        AutomationProperties.SetName(tracked, "");
        if (result is null || context is null || !showingFixes && selectedAction != SelectionAction.Proofread) return;
        string original = context.Source.Passage;
        AutomationProperties.SetName(tracked, $"Original: {original}. Corrected: {result}");
        var removedBrush = ChangeBrush(false);
        var addedBrush = ChangeBrush(true);
        foreach (var (removed, added, common) in DraftCorrection.Track(original, result))
        {
            if (removed.Length > 0)
                tracked.Inlines.Add(new Run { Text = removed, TextDecorations = TextDecorations.Strikethrough, Foreground = removedBrush });
            if (removed.Length > 0 && added.Length > 0 && !char.IsWhiteSpace(removed[^1]) && !char.IsWhiteSpace(added[0]))
                tracked.Inlines.Add(new Run { Text = " " });
            if (added.Length > 0)
                tracked.Inlines.Add(new Run { Text = added, TextDecorations = TextDecorations.Underline,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = addedBrush });
            if (common.Length > 0) tracked.Inlines.Add(new Run { Text = common });
        }
        changes.ChangeView(null, 0, null, true);
    }
}
