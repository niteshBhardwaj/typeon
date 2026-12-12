using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace WritingAssistant;

internal sealed partial class ChatWindow
{
    private readonly Button commandsButton = new();
    private readonly List<Button> writingActionButtons = [];
    private readonly StackPanel commandList = new() { Spacing = 2 };
    private Border commandCard = null!;
    private readonly SolidColorBrush connectionSurface = new();
    private readonly SolidColorBrush connectionStroke = new();
    private readonly SolidColorBrush connectionInk = new();
    private readonly SolidColorBrush shadowInk = new();
    private readonly SolidColorBrush transparent = new(Color.FromArgb(0, 0, 0, 0));
    private readonly TextBlock connectionLabel = new() { FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
    private readonly Ellipse connectionDot = new() { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
    private Border connectionBadge = null!;
    private Microsoft.UI.Xaml.Shapes.Path emptyMark = null!;
    private readonly LinearGradientBrush emptyMarkInk = new() { StartPoint = new(0, 1), EndPoint = new(1, 0) };

    private void InitializeLayout(Action openConnections, Action returnToTools)
    {
        panel.Background = canvas;
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.Children.Add(BuildHeader(returnToTools));

        var conversation = new Grid();
        history.Content = transcript;
        AutomationProperties.SetName(history, "Conversation");
        conversation.Children.Add(history);
        emptyState.Content = BuildEmptyState();
        conversation.Children.Add(emptyState);
        Grid.SetRow(conversation, 1);
        panel.Children.Add(conversation);

        var composer = BuildComposer();
        Grid.SetRow(composer, 2);
        panel.Children.Add(composer);

        status.Foreground = secondary;
        status.Visibility = Visibility.Collapsed;
        status.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
        {
            status.Visibility = status.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            RefreshPassageHint();
        });
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        passageHint.Foreground = secondary;
        var footer = new StackPanel { Spacing = 6 };
        footer.Children.Add(status);
        footer.Children.Add(Buttons(checkAccess, connections));
        footer.Children.Add(passageHint);
        Grid.SetRow(footer, 3);
        panel.Children.Add(footer);
        Content = panel;

        attach.Click += (_, _) =>
        {
            if (!TryAttachPassage())
                ShowAttachmentHint();
        };
        commandsButton.Click += (_, _) => ToggleCommands();
        remove.Click += (_, _) => Remove("Attachment removed.");
        send.Click += async (_, _) => await Send();
        cancel.Click += (_, _) =>
        {
            Stop();
            trace("ChatCancelled");
            status.Text = "Response cancelled.";
            ShowState();
            prompt.Focus(FocusState.Programmatic);
        };
        reset.Click += (_, _) => Reset();
        checkAccess.Click += async (_, _) => await CheckAccess();
        connections.Click += (_, _) => openConnections();
        prompt.TextChanged += (_, _) => PromptChanged();
        prompt.AddHandler(KeyDownEvent, new KeyEventHandler(HandlePromptKey), handledEventsToo: true);
    }

    private StackPanel BuildHeader(Action returnToTools)
    {
        var header = new StackPanel { Spacing = 14 };
        var back = new Button
        {
            Content = IconLabel("\uE72B", "Writing tools", secondary), Style = WorkspaceLayout.Style("ToolBackButtonStyle"),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        AutomationProperties.SetName(back, "Return to Writing tools");
        back.Click += (_, _) => returnToTools();
        header.Children.Add(back);

        var heading = new Grid { ColumnSpacing = 12 };
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        heading.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        heading.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var title = WorkspaceLayout.Heading("Chat");
        title.Foreground = primary;
        title.VerticalAlignment = VerticalAlignment.Center;
        heading.Children.Add(title);
        ConfigureActionButton(reset, "\uE710", "New chat", 8);
        connectionBadge = new Border
        {
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(16),
            Padding = new Thickness(11, 6, 11, 6), VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 7,
                Children = { connectionDot, connectionLabel },
            },
        };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        actions.Children.Add(reset);
        actions.Children.Add(connectionBadge);
        Grid.SetColumn(actions, 1);
        heading.Children.Add(actions);
        heading.SizeChanged += (_, args) =>
        {
            bool compact = args.NewSize.Width < 335;
            Grid.SetColumn(actions, compact ? 0 : 1);
            Grid.SetRow(actions, compact ? 1 : 0);
            Grid.SetColumnSpan(actions, compact ? 2 : 1);
            actions.Margin = compact ? new Thickness(0, 6, 0, 0) : new Thickness(0);
        };
        header.Children.Add(heading);

        var quick = new Grid { ColumnSpacing = 7, RowSpacing = 6 };
        var quickActions = WritingActions.Take(4).Select(action => CreateActionButton(action, pill: true)).ToArray();
        foreach (var button in quickActions)
        {
            quick.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            quick.Children.Add(button);
        }
        quick.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        quick.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        void PlaceQuickActions(int columns)
        {
            for (int index = 0; index < quickActions.Length; index++)
            {
                Grid.SetColumn(quickActions[index], index % columns);
                Grid.SetRow(quickActions[index], index / columns);
            }
        }
        PlaceQuickActions(4);
        quick.SizeChanged += (_, args) => PlaceQuickActions(args.NewSize.Width < 444 ? 2 : 4);
        header.Children.Add(quick);
        return header;
    }

    private Grid BuildEmptyState()
    {
        var graphic = new PathGeometry();
        void Draw(params Point[] points)
        {
            var figure = new PathFigure { StartPoint = points[0] };
            foreach (var point in points.Skip(1))
                figure.Segments.Add(new LineSegment { Point = point });
            graphic.Figures.Add(figure);
        }
        Draw(new(19, 39), new(12, 39), new(4, 46), new(4, 11), new(6, 6), new(11, 4), new(42, 4), new(47, 7), new(49, 11), new(49, 17));
        Draw(new(15, 17), new(37, 17));
        Draw(new(15, 26), new(28, 26));
        Draw(new(29, 51), new(32, 42), new(49, 26), new(52, 26), new(57, 31), new(57, 34), new(40, 51), new(29, 55), new(29, 51));
        Draw(new(46, 29), new(54, 37));
        emptyMark = new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = graphic, Width = 57, Height = 57, Stretch = Stretch.Uniform, Stroke = emptyMarkInk, StrokeThickness = 3.5,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        emptyMarkInk.GradientStops.Add(new GradientStop { Offset = 0, Color = Color.FromArgb(255, 130, 109, 248) });
        emptyMarkInk.GradientStops.Add(new GradientStop { Offset = 1, Color = Color.FromArgb(255, 77, 196, 207) });
        var content = new StackPanel
        {
            Spacing = 19, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 14, 4, 14),
        };
        content.Children.Add(emptyMark);
        content.Children.Add(new TextBlock
        {
            Text = "Ask about a passage or choose a writing action above.",
            TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
            FontSize = 17, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = primary, MaxWidth = 300, LineHeight = 24,
        });
        var suggestions = new StackPanel { Spacing = 7, HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var action in WritingActions.Skip(4))
        {
            var button = CreateActionButton(action, pill: false);
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            suggestions.Children.Add(button);
        }
        content.Children.Add(suggestions);
        var frame = new Grid { Children = { content } };
        emptyState.SizeChanged += (_, args) => frame.MinHeight = Math.Max(0, args.NewSize.Height - 2);
        return frame;
    }

    private Grid BuildComposer()
    {
        var context = new Grid { RowSpacing = 4, ColumnSpacing = 8 };
        context.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        context.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        context.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        context.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        source.Foreground = passage.Foreground = primary;
        source.VerticalAlignment = VerticalAlignment.Center;
        context.Children.Add(source);
        remove.Foreground = secondary;
        SetControlName(remove, "Remove attached text");
        Grid.SetColumn(remove, 1);
        context.Children.Add(remove);
        Grid.SetRow(passage, 1);
        Grid.SetColumnSpan(passage, 2);
        context.Children.Add(passage);
        contextCard = Card(context, inset, stroke);
        contextCard.Padding = new Thickness(10, 4, 8, 8);
        contextCard.CornerRadius = new CornerRadius(10);

        noCommands.Foreground = secondary;
        var commandScroll = new ScrollViewer { Content = commandList, MaxHeight = 176, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        commandCard = Card(new StackPanel { Children = { noCommands, commandScroll } }, inset, stroke);
        commandCard.Padding = new Thickness(4, 2, 4, 2);
        commandCard.CornerRadius = new CornerRadius(10);
        commandCard.Visibility = Visibility.Collapsed;
        AutomationProperties.SetName(commandList, "Writing commands");
        commandCard.AddHandler(KeyDownEvent, new KeyEventHandler(HandleCommandKey), handledEventsToo: true);

        prompt.Background = surface;
        prompt.Foreground = primary;
        prompt.BorderThickness = new Thickness(0);
        prompt.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0);
        prompt.Resources["TextControlBackgroundFocused"] = surface;
        AutomationProperties.SetName(prompt, "Chat message");

        ConfigureIconButton(attach, "\uE723", "Attach passage");
        ConfigureIconButton(commandsButton, "\uE756", "Writing commands");
        send.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        ConfigureIconButton(send, "↑", "Send message", primaryAction: true);
        ConfigureIconButton(cancel, "\uE71A", "Cancel response");

        var tools = new Grid();
        tools.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tools.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        tools.Children.Add(Buttons(attach, commandsButton));
        var sendActions = Buttons(send, cancel);
        Grid.SetColumn(sendActions, 1);
        tools.Children.Add(sendActions);

        var contents = new StackPanel { Spacing = 5 };
        contents.Children.Add(contextCard);
        contents.Children.Add(commandCard);
        contents.Children.Add(prompt);
        contents.Children.Add(tools);
        var card = Card(contents, surface, stroke);
        card.CornerRadius = new CornerRadius(12);
        card.Padding = new Thickness(8, 7, 9, 7);
        if (!System.Windows.Forms.SystemInformation.HighContrast)
        {
            prompt.GotFocus += (_, _) => card.BorderBrush = accent;
            prompt.LostFocus += (_, _) => card.BorderBrush = stroke;
        }
        var shadow = new Border { Background = shadowInk, CornerRadius = new CornerRadius(12), Margin = new Thickness(1, 3, 1, -3) };
        return new Grid { Children = { shadow, card } };
    }

    private Button CreateActionButton(WritingAction action, bool pill)
    {
        var button = new Button();
        ConfigureActionButton(button, action.Icon, action.Label, pill ? 18 : 8);
        button.Click += (_, _) => ApplyWritingAction(action);
        writingActionButtons.Add(button);
        return button;
    }

    private void ConfigureActionButton(Button button, string glyph, string label, int radius)
    {
        button.Content = IconLabel(glyph, label, secondary);
        button.Padding = new Thickness(9, 6, 10, 6);
        button.Background = surface;
        button.Foreground = primary;
        button.BorderBrush = stroke;
        button.BorderThickness = new Thickness(1);
        button.CornerRadius = new CornerRadius(radius);
        AutomationProperties.SetName(button, label);
    }

    private void ConfigureIconButton(Button button, string glyph, string label, bool primaryAction = false)
    {
        button.Content = primaryAction ? new TextBlock { Text = glyph, FontSize = 21, LineHeight = 22 } :
            new FontIcon { Glyph = glyph, FontSize = 16 };
        button.Width = button.Height = 31;
        button.Padding = new Thickness(0);
        button.CornerRadius = new CornerRadius(8);
        button.BorderThickness = new Thickness(0);
        if (!primaryAction)
        {
            button.Background = transparent;
            button.Foreground = secondary;
        }
        SetControlName(button, label);
    }

    private static void SetControlName(Button button, string label)
    {
        AutomationProperties.SetName(button, label);
        ToolTipService.SetToolTip(button, label);
    }

    private static StackPanel IconLabel(string glyph, string label, Brush iconInk) => new()
    {
        Orientation = Orientation.Horizontal, Spacing = 6,
        Children =
        {
            new FontIcon { Glyph = glyph, FontSize = 14, Foreground = iconInk, VerticalAlignment = VerticalAlignment.Center },
            new TextBlock { Text = label, FontSize = 13, VerticalAlignment = VerticalAlignment.Center },
        },
    };

    private void ApplyLayoutTheme(bool dark)
    {
        bool contrast = System.Windows.Forms.SystemInformation.HighContrast;
        connectionSurface.Color = contrast ? surface.Color : dark ? Color.FromArgb(255, 22, 52, 44) : Color.FromArgb(255, 235, 249, 242);
        connectionStroke.Color = contrast ? stroke.Color : dark ? Color.FromArgb(255, 45, 99, 78) : Color.FromArgb(255, 165, 224, 196);
        connectionInk.Color = contrast ? primary.Color : dark ? Color.FromArgb(255, 154, 229, 195) : Color.FromArgb(255, 15, 111, 74);
        shadowInk.Color = Color.FromArgb(contrast ? (byte)0 : dark ? (byte)65 : (byte)16, 0, 0, 0);
        emptyMark.Stroke = contrast ? primary : emptyMarkInk;
    }

    private void UpdateConnectionStatus()
    {
        bool connected = access?.Chat == true;
        connectionBadge.Background = connected ? connectionSurface : inset;
        connectionBadge.BorderBrush = connected ? connectionStroke : stroke;
        connectionDot.Fill = connected ? connectionInk : secondary;
        connectionLabel.Foreground = connected ? connectionInk : secondary;
        connectionLabel.Text = connected ? plan is null ? "TypeOn connected" : "ChatGPT connected" :
            checkingAccess ? "Checking access…" : plan is null && account is null ? "Connect a service" : "Chat unavailable";
    }
}
