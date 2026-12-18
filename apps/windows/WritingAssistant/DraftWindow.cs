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

internal sealed record DraftProvider(string Name, Func<InferenceRequest, CancellationToken, Task<InferenceAttempt>> Send);

internal sealed record DraftDestination(string Name, DraftContext Context, string Locale, ulong Revision,
    Func<bool> Permitted, Action<string> Trace, DraftInsertion? Insertion = null, Func<string, Task<EditOutcome>>? Desk = null);

internal sealed class DraftWindow : LauncherToolWindow
{
    private readonly DraftDestination target;
    private readonly IReadOnlyList<DraftProvider> providers;
    private readonly IDisposable? watch;
    private readonly DraftVersions history = new();
    private readonly StackPanel body = new() { Spacing = 12, Padding = new Thickness(18, 12, 18, 16) };
    private readonly StackPanel input = new() { Spacing = 10 };
    private readonly StackPanel suggestions = new() { Spacing = 4 };
    private readonly StackPanel output = new() { Spacing = 10 };
    private readonly ComboBox context = Identify(new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch },
        "WritingContext", "Writing for");
    private readonly ComboBox provider = Identify(new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch },
        "WritingProvider", "Writing service");
    private readonly ComboBox options = Identify(new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch },
        "WritingOptions", "Optional direction");
    private readonly TextBox prompt = Identify(new TextBox {
        PlaceholderText = "Ask TypeOn to help me write…", MaxLength = 1024, AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap, MinHeight = 84, MaxHeight = 150, CornerRadius = new(10)
    }, "WritingPrompt", "Ask TypeOn to help me write");
    private readonly TextBox preview = Identify(new TextBox {
        Header = "Your draft", MaxLength = 4096, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
        MinHeight = 140, MaxHeight = 235, CornerRadius = new(10)
    }, "WritingPreview", "Editable draft");
    private readonly TextBlock status = Label("WritingStatus");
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
    private DraftProvider? Service => provider.SelectedIndex >= 0 ? providers[provider.SelectedIndex] : null;
    private bool detached, closed, applying, reviewing, confirmLeave;
    private string? starter;
    internal bool Applied { get; private set; }
    internal bool IsDesk => target.Desk is not null;

    internal DraftWindow(DraftDestination target, IReadOnlyList<DraftProvider> providers, Action connections)
    {
        (this.target, this.providers) = (target, providers);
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
        context.SelectedIndex = (int)target.Context;
        provider.ItemsSource = providers.Select(p => p.Name).ToArray();
        if (providers.Count > 0) provider.SelectedIndex = 0;
        provider.Visibility = Display(providers.Count > 1);
        body.Children.Add(provider);
        input.Children.Add(context);
        input.Children.Add(prompt);
        input.Children.Add(suggestions);
        input.Children.Add(options);
        output.Children.Add(preview);
        if (providers.Count > 0)
        {
            var followUp = new Grid { ColumnSpacing = 8 };
            followUp.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            followUp.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            followUp.Children.Add(changes);
            Grid.SetColumn(revise, 1);
            followUp.Children.Add(revise);
            output.Children.Add(followUp);
            changes.TextChanged += (_, _) => Refresh();
            revise.Command = new CommunityToolkit.Mvvm.Input.AsyncRelayCommand(() => Generate(DraftAction.Revise),
                CommunityToolkit.Mvvm.Input.AsyncRelayCommandOptions.AllowConcurrentExecutions);
        }
        output.Children.Add(WorkspaceLayout.Actions(shorter, another, previous, edit));
        output.Children.Add(hint);
        body.Children.Add(input);
        body.Children.Add(output);
        body.Children.Add(disclosure);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        WorkspaceLayout.CollapseWhenEmpty(status);
        body.Children.Add(status);
        body.Children.Add(WorkspaceLayout.Actions(submit, manual, ideas, connect, insert, copy, stop));
        Content = WorkspaceLayout.Scroll(body);
        body.Loaded += (_, _) => { WorkspaceLayout.Reveal(body); FocusHostedTool(); };
        body.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnKey), true);
        context.SelectionChanged += (_, _) => { starter = null; LoadStarters(); Refresh(); };
        provider.SelectionChanged += (_, _) => { LoadStarters(); Refresh(); };
        prompt.TextChanged += (_, _) =>
        {
            if (prompt.Text.Length == 0) starter = null;
            ResetLeave();
            Refresh();
        };
        preview.TextChanged += (_, _) => Refresh();
        options.SelectionChanged += (_, _) => Refresh();
        submit.Click += async (_, _) => await Generate(DraftAction.Start);
        ideas.Click += async (_, _) => await Generate(DraftAction.Ideas);
        shorter.Click += async (_, _) => await Generate(DraftAction.Shorten);
        another.Click += async (_, _) => await Generate(DraftAction.Alternative);
        previous.Click += (_, _) => { if (history.Back() is { } prior) ShowDraft(prior, false); };
        edit.Click += (_, _) => { reviewing = false; status.Text = ""; Refresh(); FocusHostedTool(); };
        manual.Click += (_, _) => ShowDraft(preview.Text.Length > 0 ? preview.Text : prompt.Text, false);
        copy.Click += (_, _) =>
        {
            if (target.Permitted() && !applying)
                status.Text = WritingClipboard.TryCopy(preview.Text, true) ? "Draft copied." : "Couldn’t copy. Try again.";
        };
        connect.Click += (_, _) =>
        {
            if (!confirmLeave && (prompt.Text.Length > 0 || preview.Text.Length > 0))
            {
                confirmLeave = true;
                status.Text = "Opening Connections will discard this prompt and draft. You can still write manually.";
                connect.Content = "Discard and open Connections";
                return;
            }
            Close();
            connections();
        };
        stop.Click += (_, _) => Cancel();
        insert.Click += async (_, _) => await Insert();
        close.Click += (_, _) => Dismiss();
        Closed += (_, _) =>
        {
            closed = true;
            CancelRequest();
            target.Insertion?.Revoke();
            watch?.Dispose();
        };
        if (target.Insertion is { } insertion)
        {
            watch = insertion.Watch(() => DispatcherQueue.TryEnqueue(() => Detach()));
            if (watch is null) Detach("TypeOn couldn’t watch this field. Copy the draft instead.");
        }
        LoadStarters();
        Refresh();
    }

    internal void ShowNear(Rectangle anchor, bool dark)
    {
        SetTheme(dark);
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsMaximizable = presenter.IsMinimizable = presenter.IsResizable = false;
            presenter.SetBorderAndTitleBar(true, false);
        }
        var display = System.Windows.Forms.Screen.FromRectangle(anchor);
        double scale = DisplayDpi(display, SurfaceHandle) / 96d;
        var bounds = FloatingPlacement.Panel(display.WorkingArea, anchor,
            new((int)(420 * scale), (int)(550 * scale)), (int)(10 * scale));
        AppWindow.MoveAndResize(new RectInt32(bounds.X, bounds.Y, bounds.Width, bounds.Height));
        Activate();
        FocusHostedTool();
    }

    internal void SetTheme(bool dark)
    {
        if (Content is ScrollViewer view)
        {
            view.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
            view.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(InlineCardPalette.ToXamlColor(InlineCardPalette.For(dark).Surface));
        }
    }

    internal override void FocusHostedTool() =>
        WorkspaceLayout.FocusAfterLayout(reviewing ? preview : prompt, () => !closed && !applying);

    private async void OnKey(object sender, KeyRoutedEventArgs args)
    {
        if (applying || closed) return;
        if (args.Key == Windows.System.VirtualKey.Escape && !context.IsDropDownOpen && !options.IsDropDownOpen && !provider.IsDropDownOpen)
        {
            args.Handled = true;
            if (pending is not null) Cancel();
            else Dismiss();
        }
        else if (args.Key == Windows.System.VirtualKey.Enter &&
            Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down))
        {
            if (!reviewing && submit.IsEnabled || reviewing && revise.IsEnabled && changes.FocusState != Microsoft.UI.Xaml.FocusState.Unfocused)
            {
                args.Handled = true;
                await Generate(reviewing ? DraftAction.Revise : DraftAction.Start);
            }
        }
    }

    private void ResetLeave()
    {
        if (!confirmLeave) return;
        confirmLeave = false;
        connect.Content = "Connections";
        status.Text = "";
    }

    private void LoadStarters(DraftStarter[]? choices = null)
    {
        suggestions.Children.Clear();
        foreach (var choice in choices ?? DraftWriting.Starters(Context))
        {
            var button = ActionButton("WritingStarter" + suggestions.Children.Count, choice.Label);
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            button.Content = new TextBlock { Text = choice.Label, TextWrapping = TextWrapping.Wrap };
            AutomationProperties.SetName(button, choice.Label);
            button.Click += (_, _) =>
            {
                if (pending is not null || prompt.Text.Length != 0) return;
                starter = choice.Seed;
                prompt.Text = starter;
                prompt.SelectionStart = prompt.Text.Length;
                prompt.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
                status.Text = "Add the details you want to include.";
            };
            suggestions.Children.Add(button);
        }
        options.ItemsSource = new[] { DraftWriting.Question(Context) + " (optional)" }.Concat(DraftWriting.Options(Context)).ToArray();
        options.SelectedIndex = 0;
    }

    private InferenceRequest? Build(DraftAction action) => DraftWriting.Request(action, Context,
        action == DraftAction.Revise ? changes.Text : prompt.Text,
        options.SelectedIndex > 0 ? options.SelectedItem as string : null, preview.Text, target.Locale, target.Revision,
        target.Insertion?.Multiline != false, target.Insertion?.Limit ?? 4096);

    private async Task Generate(DraftAction action)
    {
        if (closed || pending is not null || applying || Service is not { } service || !target.Permitted() ||
            Build(action) is not { } request) return;
        using var run = new CancellationTokenSource();
        pending = run;
        status.Text = action == DraftAction.Ideas ? "Finding starting points…" : "Writing a draft…";
        target.Trace("DraftRequested");
        Refresh();
        try
        {
            var result = await service.Send(request, run.Token);
            if (closed || pending != run || !target.Permitted()) return;
            if (result.Preview is not { } response || !response.Matches(request) || result.PassageRedacted)
            {
                status.Text = result.Failure switch
                {
                    "sensitive_passage" => "Remove sensitive details before sharing this text.",
                    "timeout" => "The request timed out. Try again or write manually.",
                    "policy_changed" or "chatgpt_sign_in" => "Check your account and writing permissions.",
                    "chatgpt_limit" or "rate_limited" or "daily_limit" => "The service limit was reached. Try again later.",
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
            ShowDraft(response.Alternatives[0], true);
            target.Trace("DraftPreviewShown");
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested) { }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or
            InvalidOperationException or HttpRequestException or OperationCanceledException or System.Runtime.InteropServices.COMException)
        {
            if (!closed && pending == run) status.Text = "Writing service unavailable. Your text is still here.";
        }
        finally
        {
            if (pending == run)
            {
                pending = null;
                if (!closed) { Refresh(); FocusHostedTool(); }
            }
        }
    }

    private void ShowDraft(string value, bool remember)
    {
        ResetLeave();
        if (remember) history.Remember(preview.Text);
        reviewing = true;
        changes.Text = "";
        preview.Text = value;
        status.Text = detached ? "The field changed. Copy your draft instead." :
            target.Insertion is null && !IsDesk ? "Review and edit before copying." : "Review and edit before inserting.";
        Refresh();
        WorkspaceLayout.Reveal(output);
        if (pending is null) FocusHostedTool();
    }

    internal void Observe(FocusObservation observation)
    {
        if (target.Insertion is not { } insertion || observation.State is EditorFocus.SelfOwned or EditorFocus.Changed) return;
        if (observation.Paragraph is not { } p || p.Field != insertion.Snapshot.Field || p.Text != insertion.Snapshot.Text)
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
        if (!insert.IsEnabled || applying || detached || !target.Permitted() || !NativeEditHost.IsReviewForeground(SurfaceHandle)) return;
        applying = true;
        Refresh();
        string text = preview.Text;
        var outcome = EditOutcome.Stale;
        try
        {
            if (target.Insertion is { } insertion && NativeEditHost.TryRestore(insertion.Snapshot, SurfaceHandle))
                outcome = await insertion.ApplyAsync(text);
            else if (target.Desk is { } desk)
                outcome = await desk(text);
        }
        finally { applying = false; }
        if (closed) return;
        target.Trace("Draft" + outcome);
        if (outcome == EditOutcome.Applied)
        {
            Applied = true;
            Close();
        }
        else Detach(outcome == EditOutcome.Unconfirmed ? "Check the field before trying again. TypeOn couldn’t confirm the edit." :
            "The field is no longer available. Copy the draft instead.");
    }

    private void CancelRequest()
    {
        var run = pending;
        pending = null;
        run?.Cancel();
    }

    private void Cancel()
    {
        CancelRequest();
        status.Text = "Request stopped.";
        Refresh();
        FocusHostedTool();
    }

    private void Dismiss()
    {
        if (applying || closed) return;
        if (!detached && target.Permitted() && target.Insertion is { } insertion)
            NativeEditHost.TryRestore(insertion.Snapshot, SurfaceHandle);
        Close();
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
        revise.IsEnabled = idle && connected && reviewing && valid && !string.IsNullOrWhiteSpace(changes.Text);
        foreach (Button button in suggestions.Children) button.IsEnabled = idle;
        submit.Visibility = Display(!reviewing && connected && idle);
        bool typed = !string.IsNullOrWhiteSpace(prompt.Text);
        bool requestFits = connected && !reviewing && typed && Build(DraftAction.Start) is not null;
        submit.IsEnabled = idle && requestFits && prompt.Text.Trim() != starter?.Trim();
        manual.Visibility = Display(!reviewing && idle);
        manual.Content = preview.Text.Length > 0 ? "Return to draft" : "Write myself";
        ideas.Visibility = Display(empty && connected && idle && !reviewing);
        connect.Visibility = Display(!connected && !reviewing);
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
        insert.Content = paste ? "Paste into T3 Code" : "Insert into " + target.Name;
        insert.IsEnabled = idle && valid && fits && canInsert;
        hint.Text = !canInsert ? detached ? "Copy only. The original destination is unavailable." :
            "Copy your draft and paste it where you want to write." :
            valid && !fits ? $"Use {(target.Insertion?.Multiline == false ? "one line, " : "")}up to {target.Insertion?.Limit} characters without tabs." :
            paste ? "Paste replaces the clipboard. Your message stays unsent." : "One edit. Undo with Ctrl+Z in the editor.";
        disclosure.Text = Service is { } current
            ? reviewing ? $"Revising shares your draft and change request with {current.Name}." :
                empty ? $"AI suggestions share only the writing category and language with {current.Name}." :
                !requestFits && typed ? "Shorten the instruction to fit the request limit." :
                $"Draft shares your prompt and choices with {current.Name}."
            : "Write manually, or connect a writing service for AI drafts.";
    }
}
