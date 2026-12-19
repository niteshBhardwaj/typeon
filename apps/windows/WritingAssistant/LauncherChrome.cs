using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace WritingAssistant;

// A single navigation state serves both the compact and expanded layouts.
// The owner decides when changing pages is safe during an editor operation.
internal sealed class LauncherNavigation : ObservableObject
{
    private LauncherDestination? current;
    private bool expanded;
    internal LauncherDestination? Current { get => current; set => SetProperty(ref current, value); }
    internal bool Expanded { get => expanded; set => SetProperty(ref expanded, value); }
    internal IRelayCommand<LauncherDestination> Navigate { get; }

    internal LauncherNavigation(Action<LauncherDestination> navigate) => Navigate = new RelayCommand<LauncherDestination>(navigate);
}

internal sealed class LauncherChrome
{
    internal const int HeaderHeight = 56;
    internal const int CompactWidth = 64;
    internal const int ExpandedWidth = 190;
    private static readonly (LauncherDestination Page, string Title, string Glyph)[] Pages =
    [
        (LauncherDestination.Proofread, "Proofread", "\uE70F"),
        (LauncherDestination.Suggestions, "Suggestions", "\uE9D5"),
        (LauncherDestination.Chat, "Chat", "\uE8BD"),
        (LauncherDestination.WritingTools, "Writing tools", "\uE8A5"),
        (LauncherDestination.Preferences, "Preferences", "\uE713"),
        (LauncherDestination.Privacy, "Privacy and apps", "\uE72E"),
        (LauncherDestination.Connections, "Connections", "\uE71B"),
        (LauncherDestination.GetStarted, "Get started", "\uE82D"),
    ];

    internal Grid Root { get; } = new();
    internal Grid Review { get; } = new();
    internal Grid Workspace { get; } = new();
    internal LauncherNavigation Navigation { get; }
    private readonly Dictionary<LauncherDestination, (Button Button, TextBlock Label, Border Marker)> links = [];
    private readonly ColumnDefinition rail = new();
    private readonly Button width;
    private readonly Button theme;
    private readonly MenuFlyout themeMenu = new();
    private readonly TextBlock message = WorkspaceLayout.Note("");
    private readonly StackPanel empty = new() { Spacing = 12, Margin = new Thickness(28), MaxWidth = 360,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

    private readonly AutoSuggestBox search = new()
    {
        PlaceholderText = "Search",
        QueryIcon = new SymbolIcon(Symbol.Find), MaxWidth = 370, MinWidth = 0,
        VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = true,
    };

    private void ConfigureSearch(string[] settings, Action<int> preferences)
    {
        AutomationProperties.SetName(search, "Find a tool or setting");
        AutomationProperties.SetAutomationId(search, "LauncherSearch");
        ToolTipService.SetToolTip(search, "Search TypeOn (Ctrl+K)");
        var options = Pages.Select(p => p.Title).Concat(settings).ToArray();
        string[] Matches(string text) => options.Where(name => name.Contains(text.Trim(), StringComparison.CurrentCultureIgnoreCase))
            .OrderByDescending(name => name.StartsWith(text.Trim(), StringComparison.CurrentCultureIgnoreCase)).ToArray();
        search.TextChanged += (_, args) =>
        {
            if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
            var matches = Matches(search.Text);
            search.ItemsSource = matches;
            search.IsSuggestionListOpen = matches.Length > 0;
        };
        search.QuerySubmitted += (_, args) =>
        {
            var result = args.ChosenSuggestion as string ?? Matches(args.QueryText).FirstOrDefault();
            if (result is null || string.IsNullOrWhiteSpace(args.QueryText) && args.ChosenSuggestion is null)
            {
                search.ItemsSource = options;
                search.IsSuggestionListOpen = true;
                return;
            }
            ClearSearch();
            int section = Array.IndexOf(settings, result);
            if (section >= 0) preferences(section);
            else Navigation.Navigate.Execute(Pages.First(page => page.Title == result).Page);
        };
        var accelerator = new Microsoft.UI.Xaml.Input.KeyboardAccelerator
            { Key = VirtualKey.K, Modifiers = VirtualKeyModifiers.Control };
        accelerator.Invoked += (_, args) =>
        {
            if (search.Focus(FocusState.Keyboard))
            {
                search.ItemsSource = Matches(search.Text);
                search.IsSuggestionListOpen = true;
                args.Handled = true;
            }
        };
        Root.KeyboardAccelerators.Add(accelerator);
    }

    internal void ClearSearch()
    {
        search.IsSuggestionListOpen = false;
        search.Text = "";
    }

    internal bool DismissSearch()
    {
        if (!search.IsSuggestionListOpen && search.Text.Length == 0) return false;
        ClearSearch();
        FocusCurrent();
        return true;
    }

    internal bool MenuOpen => themeMenu.IsOpen || search.IsSuggestionListOpen;
    internal void CloseMenu()
    {
        themeMenu.Hide();
        ClearSearch();
    }

    internal LauncherChrome(Action<LauncherDestination> navigate, Action resize, Action close,
        Action<AppearanceMode> switchTheme, string[] settings, Action<int> preferences)
    {
        Navigation = new(navigate);
        Navigation.PropertyChanged += (_, _) => UpdateNavigation();
        var frame = new Border { Style = WorkspaceLayout.Style("ShellBackgroundStyle") };
        Root.Children.Add(frame);
        var grid = new Grid();
        frame.Child = grid;
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, MinHeight = HeaderHeight });
        grid.RowDefinitions.Add(new RowDefinition());
        grid.ColumnDefinitions.Add(rail);
        grid.ColumnDefinitions.Add(new ColumnDefinition());

        var header = new Grid { Padding = new Thickness(16, 0, 10, 0), ColumnSpacing = 10 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        brand.Children.Add(new Border { Style = WorkspaceLayout.Style("BrandTileStyle"), Width = 32, Height = 32,
            Child = new FontIcon { Glyph = "\uE70F", FontSize = 17, Style = WorkspaceLayout.Style("BrandGlyphStyle") } });
#if TYPEON_QA
        const string product = "TypeOn test";
#else
        const string product = "TypeOn";
#endif
        brand.Children.Add(new TextBlock { Text = product, CharacterSpacing = -20, FontSize = 20,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        header.Children.Add(brand);
        ConfigureSearch(settings, preferences);
        Grid.SetColumn(search, 1);
        header.Children.Add(search);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        width = IconButton("PopupWidth", "Expand workspace", "\uE8A7");
        width.Command = new RelayCommand(resize);
        theme = IconButton("PopupTheme", "Change theme", "\uE706");
        foreach (var mode in Enum.GetValues<AppearanceMode>())
        {
            var item = new RadioMenuFlyoutItem { Text = mode.ToString(), Tag = mode, GroupName = "Appearance" };
            item.Click += (_, _) => switchTheme(mode);
            themeMenu.Items.Add(item);
        }
        theme.Flyout = themeMenu;
        var dismiss = IconButton("PopupClose", "Close TypeOn popup", "\uE8BB");
        dismiss.Command = new RelayCommand(close);
        actions.Children.Add(width);
        actions.Children.Add(theme);
        actions.Children.Add(dismiss);
        Grid.SetColumn(actions, 2);
        header.Children.Add(actions);
        var top = new Border { Style = WorkspaceLayout.Style("ShellDividerStyle"), BorderThickness = new Thickness(0, 0, 0, 1), Child = header };
        Grid.SetColumnSpan(top, 2);
        grid.Children.Add(top);

        var stack = new StackPanel { Spacing = 5, Padding = new Thickness(9, 14, 9, 14) };
        AutomationProperties.SetName(stack, "TypeOn navigation");
        foreach (var (page, caption, glyph) in Pages)
        {
            if (page == LauncherDestination.Preferences)
                stack.Children.Add(new Border { Style = WorkspaceLayout.Style("ShellDividerStyle"),
                    BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(6, 10, 6, 10) });
            var button = new Button { Command = new RelayCommand(() => Navigation.Navigate.Execute(page)),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            var line = new Grid { ColumnSpacing = 1 };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
            line.ColumnDefinitions.Add(new ColumnDefinition());
            line.Children.Add(new FontIcon { Glyph = glyph, FontSize = 18, HorizontalAlignment = HorizontalAlignment.Center });
            var text = new TextBlock { Text = caption, FontSize = 14, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 6, 6), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(text, 1);
            line.Children.Add(text);
            var marker = new Border { Width = 3, Height = 18, CornerRadius = new CornerRadius(2),
                HorizontalAlignment = HorizontalAlignment.Left, Style = WorkspaceLayout.Style("BrandTileStyle") };
            line.Children.Add(marker);
            button.Content = line;
            AutomationProperties.SetAutomationId(button, "Open" + page);
            AutomationProperties.SetName(button, caption);
            ToolTipService.SetToolTip(button, caption);
            button.KeyDown += (_, args) =>
            {
                int index = Array.FindIndex(Pages, p => p.Page == page);
                int next = args.Key switch
                {
                    VirtualKey.Up => (index + Pages.Length - 1) % Pages.Length,
                    VirtualKey.Down => (index + 1) % Pages.Length,
                    VirtualKey.Home => 0, VirtualKey.End => Pages.Length - 1, _ => -1,
                };
                if (next >= 0) args.Handled = links[Pages[next].Page].Button.Focus(FocusState.Keyboard);
            };
            WorkspaceLayout.AttachFeedback(button);
            links.Add(page, (button, text, marker));
            stack.Children.Add(button);
        }
        var strip = new Border { Style = WorkspaceLayout.Style("ShellDividerStyle"), BorderThickness = new Thickness(0, 0, 1, 0),
            Child = WorkspaceLayout.Scroll(stack) };
        Grid.SetRow(strip, 1);
        grid.Children.Add(strip);
        var canvas = new Grid();
        Grid.SetRow(canvas, 1);
        Grid.SetColumn(canvas, 1);
        grid.Children.Add(canvas);
        canvas.Children.Add(new Border { Style = WorkspaceLayout.Style("ShellCanvasStyle") });
        canvas.Children.Add(Workspace);
        canvas.Children.Add(Review);
        // Constrain scroll viewers and their popups to the island's viewport.
        // A long menu item can otherwise widen a page past the visible edge.
        canvas.SizeChanged += (_, args) =>
        {
            Review.MaxWidth = Workspace.MaxWidth = args.NewSize.Width;
            Review.MaxHeight = Workspace.MaxHeight = args.NewSize.Height;
        };
        canvas.Children.Add(empty);
        empty.Children.Add(new FontIcon { Glyph = "\uE9D5", FontSize = 30, Style = WorkspaceLayout.Style("AccentGlyphStyle") });
        var heading = WorkspaceLayout.Heading("Suggestions", AutomationHeadingLevel.Level2);
        heading.HorizontalAlignment = HorizontalAlignment.Center;
        empty.Children.Add(heading);
        message.TextAlignment = TextAlignment.Center;
        AutomationProperties.SetLiveSetting(message, AutomationLiveSetting.Polite);
        empty.Children.Add(message);
        var write = new Button { Content = "Open writing desk", Style = WorkspaceLayout.Style("PagePrimaryButtonStyle"),
            Command = new RelayCommand(() => Navigation.Navigate.Execute(LauncherDestination.Proofread)), HorizontalAlignment = HorizontalAlignment.Center };
        empty.Children.Add(write);
        Root.KeyDown += (_, args) =>
        {
            if (args.Key == VirtualKey.F6 && Navigation.Current is { } page)
                args.Handled = links[page].Button.Focus(FocusState.Keyboard);
        };
        UpdateNavigation();
    }

    private static Button IconButton(string id, string name, string glyph)
    {
        var button = new Button { Style = WorkspaceLayout.Style("ShellActionStyle"), Content = new FontIcon { Glyph = glyph, FontSize = 15 },
            Width = 36, Height = 36 };
        AutomationProperties.SetName(button, name);
        AutomationProperties.SetAutomationId(button, id);
        ToolTipService.SetToolTip(button, name);
        WorkspaceLayout.AttachFeedback(button);
        return button;
    }

    internal void Resize(bool expanded, bool canExpand, bool labels)
    {
        Navigation.Expanded = labels;
        width.Visibility = canExpand ? Visibility.Visible : Visibility.Collapsed;
        string hint = expanded ? "Use compact view" : "Expand workspace";
        ((FontIcon)width.Content).Glyph = expanded ? "\uE923" : "\uE8A7";
        AutomationProperties.SetName(width, hint);
        ToolTipService.SetToolTip(width, hint);
    }

    private (bool Dark, AppearanceMode Mode)? appliedAppearance;

    internal void Appearance(bool dark, AppearanceMode mode)
    {
        if (appliedAppearance == (dark, mode)) return;
        appliedAppearance = (dark, mode);
        Root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        foreach (RadioMenuFlyoutItem item in themeMenu.Items)
            item.IsChecked = Equals(item.Tag, mode);
        ((FontIcon)theme.Content).Glyph = dark ? "\uE708" : "\uE706";
        ToolTipService.SetToolTip(theme, $"Change theme · {mode}");
        AutomationProperties.SetHelpText(theme, $"Current theme: {mode}");
    }

    internal void Show(LauncherDestination? page, bool hasReview, string notice, bool writingDesk = false)
    {
        if (Navigation.Current != page) ClearSearch();
        Navigation.Current = page;
        message.Text = notice;
        bool draftReview = page == LauncherDestination.Suggestions && writingDesk && !hasReview;
        empty.Visibility = FloatingSurface.Display(page == LauncherDestination.Suggestions && !hasReview && !draftReview);
        Review.Visibility = FloatingSurface.Display(page == LauncherDestination.Suggestions && hasReview);
        Workspace.Visibility = FloatingSurface.Display(draftReview || page is not (null or LauncherDestination.Suggestions));
    }

    internal void FocusCurrent()
    {
        if (Navigation.Current is { } page)
            links[page].Button.Focus(FocusState.Programmatic);
    }

    private void UpdateNavigation()
    {
        bool full = Navigation.Expanded;
        rail.Width = new GridLength(full ? ExpandedWidth : CompactWidth);
        foreach (var (page, link) in links)
        {
            bool selected = Navigation.Current == page;
            link.Button.Style = WorkspaceLayout.Style(selected ? "ShellCurrentStyle" : "ShellNavigationStyle");
            link.Label.Visibility = full ? Visibility.Visible : Visibility.Collapsed;
            link.Marker.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
            AutomationProperties.SetItemStatus(link.Button, selected ? "Current page" : "");
            if (selected)
            {
                WorkspaceLayout.Reveal(link.Marker);
            }
        }
    }
}
