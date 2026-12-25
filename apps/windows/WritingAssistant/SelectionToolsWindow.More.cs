using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using WritingAssistant.Engine;

namespace WritingAssistant;

internal sealed partial class SelectionToolsWindow
{
    private readonly StackPanel extras = new() { Spacing = 2 };
    private readonly Flyout moreMenu = new()
    {
        Placement = FlyoutPlacementMode.Bottom,
        ShouldConstrainToRootBounds = false,
        FlyoutPresenterStyle = WorkspaceLayout.Style("SelectionMenuStyle")
    };
    private bool consumedEscape;

    private Button CreateMoreButton()
    {
        var list = WorkspaceLayout.Scroll(extras);
        list.Width = 236;
        list.MaxHeight = 300;
        moreMenu.Content = list;
        var button = new Button
        {
            AllowFocusOnInteraction = false,
            CornerRadius = new CornerRadius(8),
            Flyout = moreMenu,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 7,
                Children = { new TextBlock { Text = "More" }, new FontIcon { Glyph = "\uE70D", FontSize = 11 } }
            }
        };
        AutomationProperties.SetName(button, "More");
        moreMenu.Opened += (_, _) =>
        {
            context?.Trace("SelectionMoreOpened");
            HighlightTabs();
            list.ChangeView(null, 0, null, true);
            if (CardHasFocus && extras.Children.OfType<Button>().FirstOrDefault() is { } first)
                FloatingSurface.Focus(first);
        };
        moreMenu.Closed += (_, _) =>
        {
            context?.Trace("SelectionMoreClosed");
            // Escape can also reach the selection window's polling timer.
            if (GetAsyncKeyState(0x1b) != 0) consumedEscape = true;
            if (expanded) HighlightTabs();
            if (layoutPending && expanded && Visible) LayoutCard();
        };
        extras.PreviewKeyDown += NavigateMore;
        return button;
    }

    private void AddMoreAction(Button button, SelectionTab tab, bool followsBuiltIn)
    {
        var (glyph, description) = tab.Action switch
        {
            SelectionAction.Ask => ("\uE8BD", "Ask about the selection"),
            SelectionAction.Proofread => ("\uE930", "Fix spelling and grammar"),
            SelectionAction.Shorten => ("\uE8E4", "Say it in fewer words"),
            SelectionAction.Improve => ("\uE945", "Polish clarity and wording"),
            SelectionAction.Tone => ("\uE899", "Change how your text sounds"),
            SelectionAction.Rephrase => ("\uE8AB", "Express the same idea differently"),
            SelectionAction.Translate => ("\uF2B7", "Choose a target language"),
            _ => ("\uE70F", "")
        };
        if (tab.Action == SelectionAction.Custom && followsBuiltIn)
            extras.Children.Add(new Border { Height = 1, Margin = new Thickness(8, 3, 8, 3),
                Style = WorkspaceLayout.Style("PopupDividerStyle") });

        var labels = new StackPanel { Spacing = 2 };
        labels.Children.Add(new TextBlock { Text = AutomationProperties.GetName(button),
            TextWrapping = TextWrapping.Wrap, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        if (description.Length > 0)
        {
            var note = WorkspaceLayout.Note(description);
            note.FontSize = 12;
            note.TextWrapping = TextWrapping.Wrap;
            labels.Children.Add(note);
        }
        var row = new Grid { ColumnSpacing = 12, ColumnDefinitions =
            { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition() } };
        row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 17, Width = 20 });
        Grid.SetColumn(labels, 1);
        row.Children.Add(labels);
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Content = row;
        extras.Children.Add(button);
    }

    private void NavigateMore(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Escape)
        {
            args.Handled = true;
            HandleEscape();
            return;
        }
        if (args.Key is not (VirtualKey.Down or VirtualKey.Up or VirtualKey.Home or VirtualKey.End)) return;
        var items = extras.Children.OfType<Button>().ToArray();
        if (items.Length == 0) return;
        int current = Array.FindIndex(items, item => item.FocusState != FocusState.Unfocused);
        int next = args.Key switch
        {
            VirtualKey.Home => 0,
            VirtualKey.End => items.Length - 1,
            VirtualKey.Up => current <= 0 ? items.Length - 1 : current - 1,
            _ => (current + 1) % items.Length
        };
        args.Handled = true;
        FloatingSurface.Focus(items[next]);
        items[next].StartBringIntoView();
    }

    private void HandleEscape()
    {
        if (consumedEscape) return;
        if (!moreMenu.IsOpen)
        {
            CloseDropdown();
            return;
        }
        consumedEscape = true;
        moreMenu.Hide();
        if (CardHasFocus) FloatingSurface.Focus(moreButton);
    }
}
