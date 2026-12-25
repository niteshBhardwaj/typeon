using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using TypeOn.Inference;
using Windows.Graphics;
using WritingAssistant.Badge;
using WritingAssistant.Engine;
using WritingAssistant.Focus;
using static WritingAssistant.FloatingSurface;
using Rectangle = System.Drawing.Rectangle;
using EditorFocus = WritingAssistant.Focus.FocusState;

namespace WritingAssistant;

internal sealed record DraftProvider(string Name, Func<InferenceRequest, CancellationToken, Task<InferenceAttempt>> Send,
    string? PlanAccountId = null,
    Func<InferenceRequest, CancellationToken, Action<string>, Task<InferenceAttempt>>? Stream = null);

internal sealed record DraftDestination(string Name, DraftContext Context, string Locale, ulong Revision,
    Func<bool> Permitted, Action<string> Trace, DraftInsertion? Insertion = null, Func<string, Task<EditOutcome>>? Desk = null,
    bool FromExternalMarker = false);

// Navigation retains text only, never an editor handle, credentials or write permission.
internal sealed record PausedWriting(string Prompt, string Preview, string Changes,
    DraftContext Context, int Option, bool Reviewing, string? Starter, DraftVersions History);

internal sealed partial class DraftWindow : LauncherToolWindow
{
    private DraftDestination? target;
    private IReadOnlyList<DraftProvider> providers = [];
    private IDisposable? watch;
    private DraftVersions history = new();
    private bool waitingForFrame, waitingForSurface;

    // Activate immediately for keyboard routing, but keep the native
    // background out of the desktop composition until XAML has painted.
    private async void PrepareFirstPaint()
    {
        uint cloak = 1;
        if (DwmSetWindowAttribute(SurfaceHandle, 13, ref cloak, sizeof(uint)) != 0) return;
        waitingForSurface = true;
        TraceFirstFrame();
        var session = target;
        await Task.Delay(250);
        if (waitingForSurface && ReferenceEquals(target, session)) RevealSurface();
    }

    private void RevealSurface()
    {
        if (!waitingForSurface) return;
        waitingForSurface = false;
        uint cloak = 0;
        DwmSetWindowAttribute(SurfaceHandle, 13, ref cloak, sizeof(uint));
    }
    private TextBox? composing;
    private readonly Action<DraftWindow> ended;
    private readonly Grid followUp = new() { ColumnSpacing = 8 };
    private readonly StackPanel body = new() { Spacing = 12, Padding = new Thickness(18, 12, 18, 8) };
    private readonly ScrollViewer contentScroll;
    private readonly StackPanel input = new() { Spacing = 10 };
    private readonly Panel suggestions;
    private readonly StackPanel output = new() { Spacing = 10 };
    private readonly ComboBox context = Identify(new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch },
        "WritingContext", "Writing for");
    private readonly ComboBox provider = Identify(new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch },
        "WritingProvider", "Writing service");
    private readonly ComboBox options = Identify(new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch },
        "WritingOptions", "Optional direction");
    private readonly TextBox prompt = Identify(new TextBox {
        PlaceholderText = "Ask TypeOn to help me write…", AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap, MinHeight = 84, MaxHeight = 150, CornerRadius = new(10)
    }, "WritingPrompt", "Ask TypeOn to help me write");
    private readonly TextBox preview = Identify(new TextBox {
        Header = "Your draft", MaxLength = 4096, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
        MinHeight = 140, MaxHeight = 235, CornerRadius = new(10)
    }, "WritingPreview", "Editable draft");
    private readonly TextBlock status = Label("WritingStatus");
    private readonly TextBlock budget = Label("WritingBudget");
    private readonly Button starters = ActionButton("WritingBackToStarters", "Choose another starter");
    private readonly TextBox changes = Identify(new TextBox {
        PlaceholderText = "Ask for a change…", MaxLength = 500, TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center, MaxHeight = 96, CornerRadius = new(8)
    }, "WritingChanges", "Ask for a change to this draft");
    private readonly Button revise = ActionButton("WritingRevise", "Revise");
    private readonly TextBlock disclosure = Label("WritingDisclosure");
    private readonly TextBlock hint = Label("WritingLimit");
    private readonly Button submit = ActionButton("WritingGenerate", "Draft", true);
    private readonly Button ideas = ActionButton("WritingIdeas", "Suggest with AI");
    private readonly Button manual = ActionButton("WritingManual", "Write myself");
    private readonly Button connect = ActionButton("WritingConnect", "Connections");
    private readonly Button stop = ActionButton("WritingStop", "Stop");
    private readonly Button shorter = ActionButton("WritingShorter", "Shorter");
    private readonly Button another = ActionButton("WritingAlternative", "Another version");
    private readonly Button previous = ActionButton("WritingPrevious", "Previous");
    private readonly Button edit = ActionButton("WritingEdit", "Edit prompt");
    private readonly Button copy = ActionButton("WritingCopy", "Copy");
    private readonly Button insert = ActionButton("WritingInsert", "Insert", true);
    private readonly Button close = ActionButton("WritingClose", "Close");
    private CancellationTokenSource? pending;
    private DraftContext Context => (DraftContext)Math.Max(0, context.SelectedIndex);
    private string? Direction => options.SelectedIndex > 0 ? options.SelectedItem as string : null;
    private int briefLimit;
    private DraftProvider? Service => providers.ElementAtOrDefault(provider.SelectedIndex);
    // TextChanged can still be queued when Ctrl+Enter follows an edit.
    private bool CanRevise => reviewing && pending is null && !applying && Service is not null &&
        !string.IsNullOrWhiteSpace(preview.Text) && !string.IsNullOrWhiteSpace(changes.Text);
    private const string StoppedMessage = "Request stopped.";
    private bool serviceError, needsAccount;
    private bool detached, applying, reviewing, confirmLeave, opening;
    [System.Diagnostics.CodeAnalysis.MemberNotNullWhen(false, nameof(target))]
    private bool closed => target is null;
    private string? starter;
    private bool builtInVideoStarters;
    internal bool Applied { get; private set; }
    internal bool IsDesk => target?.Desk is not null;
    internal string? PlanAccountId => providers.FirstOrDefault(p => p.PlanAccountId is not null)?.PlanAccountId;

    internal DraftWindow(Func<PausedWriting?, bool> connections, Action<DraftWindow> ended, bool inline)
    {
        this.inline = inline;
        suggestions = inline ? new ActionRow() : new StackPanel { Spacing = 4 };
        this.ended = ended;
        Title = "Write with TypeOn";
        var title = new Grid();
        title.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        title.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var heading = new TextBlock { Text = Title, FontSize = 19, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level1);
        title.Children.Add(heading);
        close.Content = new FontIcon { Glyph = "\uE8BB", FontSize = 13 };
        AutomationProperties.SetName(close, "Close writing prompt");
        ToolTipService.SetToolTip(close, "Close (Esc)");
        Grid.SetColumn(close, 1);
        title.Children.Add(close);
        body.Children.Add(title);
        context.ItemsSource = Enum.GetValues<DraftContext>().Select(DraftWriting.Name).ToArray();
        body.Children.Add(provider);
        input.Children.Add(context);
        input.Children.Add(prompt);
        input.Children.Add(budget);
        input.Children.Add(suggestions);
        for (int i = 0; i < 3; i++)
        {
            var button = ActionButton("WritingStarter" + i, "");
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            button.Content = new TextBlock { TextWrapping = TextWrapping.Wrap };
            button.Click += ChooseStarter;
            suggestions.Children.Add(button);
        }
        input.Children.Add(starters);
        input.Children.Add(options);
        starters.Click += (_, _) =>
        {
            // A starter can be dismissed until the writer edits it.
            if (pending is not null || starter is null || prompt.Text != starter) return;
            prompt.Text = "";
            status.Text = "";
            FocusHostedTool();
        };
        ToolTipService.SetToolTip(submit, "Draft (Ctrl+Enter)");
        ToolTipService.SetToolTip(revise, "Revise (Ctrl+Enter)");
        AutomationProperties.SetAcceleratorKey(submit, "Ctrl+Enter");
        AutomationProperties.SetAcceleratorKey(revise, "Ctrl+Enter");
        output.Children.Add(preview);
        followUp.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        followUp.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        followUp.Children.Add(changes);
        Grid.SetColumn(revise, 1);
        followUp.Children.Add(revise);
        output.Children.Add(followUp);
        changes.TextChanged += (_, _) => { ClearAttempt(); Refresh(); };
        revise.Command = new CommunityToolkit.Mvvm.Input.AsyncRelayCommand(() => Generate(DraftAction.Revise),
            CommunityToolkit.Mvvm.Input.AsyncRelayCommandOptions.AllowConcurrentExecutions);
        output.Children.Add(WorkspaceLayout.Actions(shorter, another, previous, edit));
        output.Children.Add(hint);
        body.Children.Add(input);
        body.Children.Add(output);
        body.Children.Add(disclosure);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        WorkspaceLayout.CollapseWhenEmpty(status);
        status.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
        {
            if (!closed && status.IsLoaded && status.Text.Length != 0 &&
                AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
                FrameworkElementAutomationPeer.CreatePeerForElement(status)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        });
        body.Children.Add(status);
        // Keep the primary actions reachable when large system text pushes
        // the draft and status beyond the visible height of the writer.
        var layout = new Grid();
        layout.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        contentScroll = WorkspaceLayout.Scroll(body);
        layout.Children.Add(contentScroll);
        var actions = WorkspaceLayout.Actions(submit, manual, ideas, connect, insert, copy, stop);
        actions.Margin = new Thickness(18, 4, 18, 16);
        Grid.SetRow(actions, 1);
        layout.Children.Add(actions);
        if (inline)
        {
            ConfigureInline(layout, title, actions);
            ConfigureCardSurface(layout);
        }
        Content = layout;
        if (inline && AppWindow.Presenter is OverlappedPresenter card)
        {
            card.IsMaximizable = card.IsMinimizable = card.IsResizable = false;
            card.SetBorderAndTitleBar(false, false);
        }
        body.Loaded += (_, _) => { if (!inline) WorkspaceLayout.Reveal(body); FocusHostedTool(); };
        foreach (var editor in new[] { prompt, preview, changes })
        {
            editor.TextCompositionStarted += (_, _) => composing = editor;
            editor.TextCompositionEnded += (_, _) => EndComposition(editor);
            editor.LostFocus += (_, _) => EndComposition(editor);
        }
        layout.PreviewKeyDown += OnKey;
        context.SelectionChanged += (_, _) => { ClearAttempt(); LoadStarters(); Refresh(); };
        provider.SelectionChanged += (_, _) => { ClearAttempt(); LoadStarters(); Refresh(); };
        prompt.TextChanged += (_, _) =>
        {
            if (starter is not null && prompt.Text != starter)
            {
                if (prompt.Text.Length == 0) starter = null;
                if (!reviewing && pending is null && !detached) status.Text = "";
            }
            ClearAttempt();
            Refresh();
        };
        preview.TextChanged += (_, _) => { ClearAttempt(); Refresh(); };
        options.SelectionChanged += (_, _) => { ClearAttempt(); UpdateBudget(); Refresh(); };
        submit.Click += async (_, _) => await Generate(DraftAction.Start);
        ideas.Click += async (_, _) => await Generate(DraftAction.Ideas);
        shorter.Click += async (_, _) => await Generate(DraftAction.Shorten);
        another.Click += async (_, _) => await Generate(DraftAction.Alternative);
        previous.Click += (_, _) => { if (history.Back() is { } prior) ShowDraft(prior, false); };
        edit.Click += (_, _) => { reviewing = false; status.Text = ""; Refresh(); FocusHostedTool(); };
        manual.Click += (_, _) =>
        {
            if (preview.Text.Length == 0 && prompt.Text.Length > preview.MaxLength)
            {
                status.Text = $"Shorten the text to {preview.MaxLength:N0} characters to open the editor.";
                return;
            }
            ShowDraft(preview.Text.Length > 0 ? preview.Text : prompt.Text, false);
        };
        copy.Click += (_, _) =>
        {
            if (!closed && target.Permitted() && !applying)
                status.Text = WritingClipboard.TryCopy(preview.Text, true) ? "Draft copied." : "Couldn’t copy. Try again.";
        };
        connect.Click += (_, _) =>
        {
            if (closed || pending is not null || applying || !target.Permitted()) return;
            bool hasWork = prompt.Text.Length + preview.Text.Length + changes.Text.Length > 0;
            if (!confirmLeave && hasWork)
            {
                confirmLeave = true;
                status.Text = "Resume from Connections to copy your work. Locking Windows, switching profiles or quitting clears this temporary draft.";
                connect.Content = "Keep draft and continue";
                return;
            }
            var paused = hasWork ? new PausedWriting(prompt.Text, preview.Text, changes.Text,
                Context, options.SelectedIndex, reviewing, starter, history) : null;
            if (!connections(paused))
                status.Text = "Another draft is waiting in Connections. Finish or copy your work first.";
        };
        stop.Click += (_, _) => Cancel();
        insert.Click += async (_, _) => await Insert();
        close.Click += (_, _) => Dismiss();
        Closed += (_, _) => ReleaseSession();
    }

    // Each host keeps one view. Only the active session owns a destination.
    internal void BeginSession(DraftDestination destination, IReadOnlyList<DraftProvider> services)
    {
        if (!closed) throw new InvalidOperationException("The previous writing session is still active.");
        AutomationProperties.SetAutomationId(contentScroll,
            destination.FromExternalMarker ? "WritingMarkerSession" : "WritingSession");
        Applied = detached = applying = reviewing = false;
        if (inline) ResetInline();
        context.SelectedIndex = (int)destination.Context;
        providers = services;
        provider.ItemsSource = services.Select(p => p.Name).ToArray();
        provider.SelectedIndex = services.Count > 0 ? 0 : -1;
        provider.Visibility = Display(services.Count > 1);
        followUp.Visibility = Display(services.Count > 0);
        target = destination;
        opening = destination.Insertion is not null;
        if (destination.Insertion is { } insertion)
        {
            watch = insertion.Watch(() => DispatcherQueue.TryEnqueue(() =>
            {
                if (ReferenceEquals(destination, target)) SourceChanged();
            }));
            if (watch is null) Detach("TypeOn couldn’t watch this field. Copy the draft instead.");
        }
        LoadStarters();
        Refresh();
        contentScroll.ChangeView(null, 0, null, true);
    }

    internal void EndSession()
    {
        if (closed) return;
        if (LauncherHost == 0) AppWindow.Hide();
        ReleaseSession();
    }

    internal void TraceFirstFrame()
    {
        if (closed || waitingForFrame) return;
        waitingForFrame = true;
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendered += OnFrame;
    }

    private void OnFrame(object? sender, object args)
    {
        if (!body.IsLoaded || prompt.ActualWidth <= 0 || prompt.ActualHeight <= 0) return;
        StopTracingFrame();
        target?.Trace("DraftFrameRendered");
    }

    private void StopTracingFrame()
    {
        RevealSurface();
        if (!waitingForFrame) return;
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendered -= OnFrame;
        waitingForFrame = false;
    }

    private void ReleaseSession()
    {
        if (target is not { } destination) return;
        if (inline) StopInline();
        target = null;
        composing = null;
        StopTracingFrame();
        CancelRequest();
        destination.Insertion?.Revoke();
        watch?.Dispose();
        watch = null;
        providers = [];
        history = new();
        starter = null;
        ClearAttempt();
        provider.ItemsSource = null;
        foreach (Button button in suggestions.Children)
        {
            button.Tag = null;
            ((TextBlock)button.Content).Text = "";
            AutomationProperties.SetName(button, "");
        }
        prompt.Text = preview.Text = changes.Text = status.Text = budget.Text = "";
        ended(this);
    }

    internal void ShowNear(Rectangle anchor, bool dark, Rectangle? editorBounds)
    {
        SetTheme(dark);
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            // A nonactivating marker leaves the editor in the foreground.
            // Raise the writer before showing it, including on a warm reuse.
            presenter.IsAlwaysOnTop = target?.Desk is not null || editorBounds.HasValue;
            if (!inline)
            {
                presenter.IsMaximizable = presenter.IsMinimizable = presenter.IsResizable = false;
                presenter.SetBorderAndTitleBar(true, false);
            }
        }
        var display = System.Windows.Forms.Screen.FromRectangle(anchor);
        double scale = DisplayDpi(display, SurfaceHandle) / 96d;
        var bounds = FloatingPlacement.Panel(display.WorkingArea, anchor,
            new((int)(420 * scale), (int)(550 * scale)), (int)(10 * scale));
        if (inline) bounds = StartInline(anchor, display.WorkingArea, scale, editorBounds);
        AppWindow.MoveAndResize(new RectInt32(bounds.X, bounds.Y, bounds.Width, bounds.Height));
        if (!inline && body.IsLoaded) WorkspaceLayout.Reveal(body);
        if (inline)
        {
            PrepareFirstPaint();
            Content.UpdateLayout();
            RevealCard(bounds);
        }
        Activate();
        if (inline) WatchEditorCapture();
        FocusHostedTool();
    }

    private bool EmptyWriter => !reviewing && !applying && pending is null &&
        prompt.Text.Length == 0 && preview.Text.Length == 0 && changes.Text.Length == 0;

    internal void FinishEditorActivation(DraftDestination destination, nint editor, Func<nint, bool> activate)
    {
        if (!ReferenceEquals(target, destination) || destination.Desk is not null) return;
        _ = SettleAsync();
        async Task SettleAsync()
        {
            // Pointer-up can give Chrome activation back even after a successful
            // SetForegroundWindow. Check the real HWND through the first layout.
            for (int attempt = 0; attempt < 4; attempt++)
            {
                if (attempt > 0) await Task.Delay(75);
                if (!ReferenceEquals(target, destination)) return;
                if (!EmptyWriter || detached || details || !destination.Permitted()) break;
                if (!NativeEditHost.IsReviewForeground(SurfaceHandle))
                {
                    if (!FloatingLauncher.IsForeground(editor)) break;
                    if (attempt == 3) break;
                    activate(SurfaceHandle);
                }
                if (NativeEditHost.IsReviewForeground(SurfaceHandle) &&
                    prompt.FocusState == Microsoft.UI.Xaml.FocusState.Unfocused &&
                    prompt.XamlRoot is { } root && Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root) is not Control)
                    prompt.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
            }
            if (!ReferenceEquals(target, destination)) return;
            // Bound the handoff even if UIA never posts SelfOwned. Later
            // loss of the field must still invalidate this session.
            opening = false;
            if (EmptyWriter && !NativeEditHost.IsReviewForeground(SurfaceHandle))
            {
                destination.Trace("DraftActivationDenied");
                EndSession();
                return;
            }
            if (ReferenceEquals(target, destination) && AppWindow.Presenter is OverlappedPresenter presenter)
                presenter.IsAlwaysOnTop = false;
        }
    }

    internal void SetTheme(bool dark)
    {
        if (Content is Grid view)
        {
            view.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
            if (inline) return;
            view.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(InlineCardPalette.ToXamlColor(InlineCardPalette.For(dark).Surface));
        }
    }

    internal override void FocusHostedTool()
    {
        if (target is not { } destination) return;
        WorkspaceLayout.FocusAfterLayout(reviewing ? inline && Service is not null ? changes : preview : prompt,
            () => ReferenceEquals(destination, target) && !applying);
    }

    private void EndComposition(TextBox editor)
    {
        if (composing == editor) composing = null;
    }

    private async void OnKey(object sender, KeyRoutedEventArgs args)
    {
        // Leave candidate confirmation and cancellation to the input method.
        if (applying || closed || composing is not null) return;
        if (context.IsDropDownOpen || options.IsDropDownOpen || provider.IsDropDownOpen) return;
        if (args.Key == Windows.System.VirtualKey.Escape)
        {
            args.Handled = true;
            if (pending is not null) Cancel();
            else Dismiss();
        }
        else if (args.Key == Windows.System.VirtualKey.Enter &&
            Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down))
        {
            if (!reviewing && submit.IsEnabled && prompt.FocusState != Microsoft.UI.Xaml.FocusState.Unfocused ||
                CanRevise && changes.FocusState != Microsoft.UI.Xaml.FocusState.Unfocused)
            {
                args.Handled = true;
                await Generate(reviewing ? DraftAction.Revise : DraftAction.Start);
            }
        }
    }

    internal void Restore(PausedWriting saved)
    {
        prompt.Text = saved.Prompt;
        preview.Text = saved.Preview;
        changes.Text = saved.Changes;
        options.SelectedIndex = saved.Option;
        starter = saved.Starter;
        history = saved.History;
        reviewing = saved.Reviewing;
        status.Text = "Draft restored. Copy it to the destination you choose.";
        Refresh();
        FocusHostedTool();
    }

    private void ClearAttempt()
    {
        ResetLeave();
        if (pending is null && (serviceError || status.Text == StoppedMessage)) status.Text = "";
        serviceError = needsAccount = false;
    }

    private void ResetLeave()
    {
        if (!confirmLeave) return;
        confirmLeave = false;
        connect.Content = "Connections";
        status.Text = "";
    }

    private async void ChooseStarter(object sender, RoutedEventArgs args)
    {
        if (closed || pending is not null || prompt.Text.Length != 0 || sender is not Button { Tag: DraftStarter choice }) return;
        if (builtInVideoStarters && ReferenceEquals(sender, suggestions.Children[0]))
        {
            starter = null;
            prompt.Text = choice.Seed;
            if (Service is not null && !inline) prompt.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
            else if (Service is not null) await Generate(DraftAction.Start);
            else
            {
                ShowDraft(DraftWriting.VideoExample, false);
                status.Text = "Offline example. Connect a writing service for a custom video prompt.";
            }
            return;
        }
        prompt.Text = starter = choice.Seed;
        prompt.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
        int start = starter.IndexOf('[');
        int end = starter.IndexOf(']');
        if (start >= 0 && end > start)
        {
            prompt.Select(start, end - start + 1);
            status.Text = "Replace the highlighted text with your details.";
        }
        else
        {
            prompt.Select(starter.Length, 0);
            status.Text = "Add the details you want to include.";
        }
    }

    private void LoadStarters(DraftStarter[]? choices = null)
    {
        if (closed) return;
        builtInVideoStarters = choices is null && VideoMode;
        choices ??= DraftWriting.Starters(Context);
        int index = 0;
        foreach (Button button in suggestions.Children)
        {
            var choice = choices.ElementAtOrDefault(index++);
            button.Tag = choice;
            button.Visibility = Display(choice is not null);
            ((TextBlock)button.Content).Text = choice?.Label ?? "";
            AutomationProperties.SetName(button, choice?.Label ?? "");
        }
        options.ItemsSource = new[] { DraftWriting.Question(Context) + " (optional)" }.Concat(DraftWriting.Options(Context)).ToArray();
        options.SelectedIndex = 0;
        UpdateBudget();
    }

    private void UpdateBudget()
    {
        if (!closed) briefLimit = DraftWriting.BriefLimit(Context, Direction,
            target.Insertion?.Multiline != false, target.Insertion?.Limit ?? 4096);
    }

    private InferenceRequest? Build(DraftAction action) => closed ? null : DraftWriting.Request(action, Context,
        action == DraftAction.Revise ? changes.Text : prompt.Text,
        Direction, preview.Text, target.Locale, target.Revision,
        target.Insertion?.Multiline != false, target.Insertion?.Limit ?? 4096);

    private async Task Generate(DraftAction action)
    {
        if (closed || pending is not null || applying || Service is not { } service || !target.Permitted()) return;
        if (action == DraftAction.Start && DraftWriting.NeedsStarterDetails(starter, prompt.Text)) return;
        if (Build(action) is not { } request)
        {
            status.Text = "Check the length and remove any unsupported control characters.";
            return;
        }
        using var run = new CancellationTokenSource();
        ClearAttempt();
        pending = run;
        status.Text = action == DraftAction.Ideas ? "Finding starting points…" : "Writing a draft…";
        target.Trace("DraftRequested");
        Refresh();
        try
        {
            var result = inline && action != DraftAction.Ideas && service.Stream is { } stream
                ? await stream(request, run.Token, BeginReveal(run))
                : await service.Send(request, run.Token);
            if (closed || pending != run || !target.Permitted()) return;
            if (result.Preview is not { } response || !response.Matches(request) || result.PassageRedacted)
            {
                serviceError = true;
                needsAccount = result.Failure == "chatgpt_sign_in";
                status.Text = result.Failure switch
                {
                    "sensitive_passage" => "Remove sensitive details before sharing this text.",
                    "timeout" => "The request timed out. Try again or write manually.",
                    string api when api.StartsWith("api_", StringComparison.Ordinal) => RewriteWindow.Explain(api),
                    "policy_changed" or "chatgpt_sign_in" => "Check your account and writing permissions.",
                    "chatgpt_limit" or "rate_limited" or "daily_limit" or "rate_limit" or "usage_limit"
                        when result.RetryAfter is { } wait && wait > TimeSpan.Zero =>
                        $"The service limit was reached. Try again in {Math.Ceiling(wait.TotalSeconds):N0} seconds.",
                    "chatgpt_limit" or "rate_limited" or "daily_limit" or "rate_limit" or "usage_limit" => "The service limit was reached. Try again later.",
                    _ => "Couldn’t get a draft. Try again or write manually."
                };
                return;
            }
            if (action == DraftAction.Ideas)
            {
                var choices = DraftWriting.ParseIdeas(response.Alternatives[0]);
                if (choices.Length > 0) LoadStarters(choices);
                status.Text = choices.Length > 0 ? "Choose a starting point." : "Keeping the original suggestions.";
                return;
            }
            if (inline) ClearReveal();
            ShowDraft(response.Alternatives[0], true);
            target.Trace("DraftPreviewShown");
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested) { }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or
            InvalidOperationException or HttpRequestException or OperationCanceledException or System.Runtime.InteropServices.COMException)
        {
            if (!closed && pending == run)
            {
                serviceError = true;
                status.Text = "Writing service unavailable. Your text is still here.";
            }
        }
        finally
        {
            if (pending == run)
            {
                if (inline) ClearReveal();
                pending = null;
                if (!closed) { Refresh(); FocusHostedTool(); }
            }
        }
    }

    private void ShowDraft(string value, bool remember)
    {
        if (closed) return;
        ResetLeave();
        if (remember) history.Remember(preview.Text);
        reviewing = true;
        changes.Text = "";
        preview.Text = value;
        status.Text = detached ? "The field changed. Copy your draft instead." :
            target.Insertion is null && !IsDesk ? "Review and edit before copying." : "Review and edit before inserting.";
        Refresh();
        WorkspaceLayout.Reveal(inline ? preview : output);
        if (pending is null) FocusHostedTool();
    }

    internal void Observe(FocusObservation observation)
    {
        if (target?.Insertion is not { } insertion || observation.State == EditorFocus.Changed) return;
        if (observation.State == EditorFocus.SelfOwned)
        {
            opening = false;
            return;
        }
        if (opening && insertion.IsOpeningHandoff(observation, NativeEditHost.IsReviewForeground(SurfaceHandle)))
        {
            if (!insertion.Snapshot.IsChromeComposer) opening = false;
            target.Trace("DraftFocusHandoff");
            return;
        }
        if (observation.Paragraph is not { } p || p.Field != insertion.Snapshot.Field || p.Text != insertion.Snapshot.Text)
            SourceChanged();
    }

    private void SourceChanged()
    {
        if (inline && target?.Insertion?.Snapshot.IsChromeComposer == true && EmptyWriter)
        {
            target.Trace("DraftEmptySourceLost");
            EndSession();
            return;
        }
        Detach();
    }

    internal void Detach(string message = "The field changed. You can still copy your draft.")
    {
        if (closed || applying || detached) return;
        detached = true;
        CancelRequest();
        target.Insertion?.Revoke();
        status.Text = message;
        target.Trace("DraftStale");
        Refresh();
    }

    private async Task Insert()
    {
        if (target is not { } destination || !insert.IsEnabled || applying || detached ||
            !destination.Permitted() || !NativeEditHost.IsReviewForeground(SurfaceHandle)) return;
        applying = true;
        var pastePresenter = inline && destination.Insertion?.Paste == true
            ? AppWindow.Presenter as OverlappedPresenter : null;
        if (pastePresenter != null) pastePresenter.IsAlwaysOnTop = true;
        Refresh();
        string text = preview.Text;
        var outcome = EditOutcome.Stale;
        try
        {
            if (destination.Insertion is { } insertion && NativeEditHost.TryRestore(insertion.Snapshot, SurfaceHandle))
                outcome = await insertion.ApplyAsync(text);
            else if (destination.Desk is { } desk)
                outcome = await desk(text);
        }
        finally { if (ReferenceEquals(destination, target)) applying = false; }
        if (!ReferenceEquals(destination, target)) return;
        destination.Trace("Draft" + outcome);
        if (outcome == EditOutcome.Applied)
        {
            Applied = true;
            if (inline && destination.Insertion?.Paste == true)
            {
                // The editor confirmed the text. Allow the browser to present
                // its next frame before exposing the field behind the card.
                applying = true;
                pasteWarning.Text = "Pasted";
                await Task.Delay(120);
                applying = false;
                if (!ReferenceEquals(destination, target)) return;
            }
            EndSession();
        }
        else
        {
            if (pastePresenter != null) pastePresenter.IsAlwaysOnTop = false;
            Detach(outcome switch
            {
                EditOutcome.Unconfirmed => "Check the field before trying again. TypeOn couldn’t confirm the edit.",
                EditOutcome.Unavailable when destination.Insertion?.ComposerFailureHint is { } hint =>
                    $"No paste was sent. {hint} You can still copy your draft.",
                _ => "The field is no longer available. Copy the draft instead."
            });
        }
    }

    private void CancelRequest()
    {
        if (inline) ClearReveal();
        var run = pending;
        pending = null;
        run?.Cancel();
    }

    private void Cancel()
    {
        CancelRequest();
        status.Text = StoppedMessage;
        Refresh();
        FocusHostedTool();
    }

    private void Dismiss()
    {
        if (applying || closed) return;
        if (!detached && target.Permitted() && target.Insertion is { } insertion)
            NativeEditHost.TryRestore(insertion.Snapshot, SurfaceHandle);
        EndSession();
    }

    private void Refresh()
    {
        if (closed) return;
        bool idle = pending is null && !applying;
        bool empty = prompt.Text.Length == 0;
        bool connected = Service is not null;
        bool valid = !string.IsNullOrWhiteSpace(preview.Text);
        bool fits = target.Insertion?.Fits(preview.Text) ?? true;
        bool paste = target.Insertion?.Paste == true;
        bool canInsert = !detached && (target.Insertion is not null || target.Desk is not null);
        input.Visibility = Display(!reviewing);
        output.Visibility = Display(reviewing);
        suggestions.Visibility = Display(empty);
        options.Visibility = Display(!empty && connected);
        prompt.IsEnabled = context.IsEnabled = options.IsEnabled = provider.IsEnabled = idle;
        preview.IsReadOnly = !idle;
        changes.IsReadOnly = !idle;
        revise.IsEnabled = CanRevise;
        foreach (Button button in suggestions.Children) button.IsEnabled = idle;
        submit.Visibility = Display(!reviewing && connected && idle);
        bool typed = !string.IsNullOrWhiteSpace(prompt.Text);
        int remaining = briefLimit - prompt.Text.AsSpan().Trim().Length;
        budget.Visibility = Display(connected && !empty && remaining <= 120);
        if (budget.Visibility == Visibility.Visible)
            budget.Text = remaining < 0 ? $"Shorten by {-remaining} characters." : $"{remaining} characters left";
        bool seeded = starter is not null && prompt.Text == starter;
        starters.Visibility = Display(seeded && idle);
        bool missingReference = VideoMode && DraftWriting.MissingReference(prompt.Text);
        bool needsDetails = DraftWriting.NeedsStarterDetails(starter, prompt.Text);
        submit.IsEnabled = idle && connected && !reviewing && typed && remaining >= 0 &&
            !missingReference && !needsDetails;
        const string referenceHint = "Add your reference or idea before generating.";
        const string detailsHint = "Fill in the starter details before generating.";
        if (!reviewing && idle && !detached && !confirmLeave && (missingReference || needsDetails && !seeded))
            status.Text = missingReference ? referenceHint : detailsHint;
        else if (status.Text is referenceHint or detailsHint) status.Text = "";
        manual.Visibility = Display(!reviewing && idle);
        manual.Content = preview.Text.Length > 0 ? "Return to draft" : "Write myself";
        ideas.Visibility = Display(empty && connected && idle && !reviewing);
        connect.Visibility = Display(idle && (needsAccount || !connected && !reviewing));
        stop.Visibility = Display(pending is not null);
        close.IsEnabled = !applying;
        shorter.Visibility = another.Visibility = Display(connected);
        shorter.IsEnabled = another.IsEnabled = idle && valid;
        previous.Visibility = Display(connected);
        previous.IsEnabled = idle && history.HasPrevious;
        edit.IsEnabled = idle;
        copy.Visibility = Display(reviewing && idle);
        copy.IsEnabled = valid;
        insert.Visibility = Display(reviewing && idle && canInsert);
        insert.Content = paste ? "Paste into " + target.Name : "Insert into " + target.Name;
        insert.IsEnabled = idle && valid && fits && canInsert;
        hint.Text = !canInsert ? detached ? "Copy only. The original destination is unavailable." :
            "Copy your draft and paste it where you want to write." :
            valid && !fits ? $"Use {(target.Insertion?.Multiline == false ? "one line, " : "")}up to {target.Insertion?.Limit} characters without tabs." :
            paste ? "Paste may replace your clipboard. Your message stays unsent." : "One edit. Undo with Ctrl+Z in the editor.";
        disclosure.Visibility = Display(connected || !reviewing);
        disclosure.Text = Service is { } current
            ? reviewing ? $"Revising shares your draft and change request with {current.Name}." :
                empty ? $"AI suggestions share only the writing category and language with {current.Name}." :
                $"Draft shares your prompt and choices with {current.Name}."
            : "Write manually, or connect a writing service for AI drafts.";
        if (inline) RefreshInline(empty, connected, idle);
    }
}
