using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using static WritingAssistant.FloatingSurface;
using Forms = System.Windows.Forms;
using CreateParams = System.Windows.Forms.CreateParams;
using Message = System.Windows.Forms.Message;
using Point = System.Drawing.Point;
using TypeOn.Inference;
using WritingAssistant.Engine;
using WritingAssistant.Focus;

namespace WritingAssistant;

internal sealed record SelectionPreviewContext(RewriteSelection Source, bool UsesChatGpt, Func<bool> Permitted,
    Func<SelectionAction, WritingRequest, Action<string>?, CancellationToken, Task<WritingPreview>> Generate,
    Action<string> Trace, Func<bool> EditPermitted, Action RefreshEditor, Func<Task<WritingPreview>> CheckLocal,
    Func<string, CancellationToken, Task<SelectionTone?>> AssessTone, string DefaultProvider = "ChatGPT",
    AiChoice[]? Choices = null, Action<AiChoice>? SelectModel = null)
{
    public string Provider { get; set; } = DefaultProvider;
}

internal sealed partial class SelectionToolsWindow : Forms.Form
{
    private readonly Func<WritingSelectionAnchor, CancellationToken, Task<SelectionPreviewContext?>> capture;
    private CancellationTokenSource? opening;
    private bool keyboardOpening;
    private readonly Func<WritingSelectionAnchor, RewriteSelection?, CancellationToken, Task<SelectionTone?>> analyzeTone;
    private readonly Action openConnections;
    private readonly Action<string, WritingSelectionAnchor>? trace;
    private readonly bool taskbarForQa;
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 40 };
    private readonly FloatingSurface island;
    private readonly Canvas canvas = new();
    private readonly StackPanel body = new() { Spacing = 12, Padding = new Thickness(15, 12, 15, 14) };
    private readonly Border resultPanel = new();
    private readonly Border divider = new() { Height = 1, Style = WorkspaceLayout.Style("PopupDividerStyle") };
    private readonly Border surface = new() { Style = WorkspaceLayout.Style("FloatingCard") };
    private readonly ActionRow actions = new();
    private readonly ActionRow footer = new();
    private readonly Dictionary<SelectionAction, Button> actionButtons = [];
    private readonly Dictionary<SelectionTab, Button> tabButtons = [];
    private readonly Button launcher, moreButton, close, connect, accept, copy, cancel;
    private readonly TextBlock status = Label("SelectionStatus");
    private readonly TextBlock previewModel = Label("SelectionModel");
    private readonly TextBox preview = Identify(new TextBox
    {
        IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true,
        AllowFocusOnInteraction = false, MaxHeight = 188, MinHeight = 25, FontSize = 17,
        VerticalContentAlignment = VerticalAlignment.Top, BorderThickness = new Thickness(0),
        Padding = new Thickness(0), Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
    }, "SelectionPreview", "Suggested text");
    private readonly ComboBox aiModel = Identify(new SelectionPicker
    {
        HorizontalAlignment = HorizontalAlignment.Stretch, MaxDropDownHeight = 220, FontSize = 13, MaxWidth = 260,
    }, "SelectionAiModel", "AI model for this selection");
    private readonly SelectionPicker language = Identify(new SelectionPicker
    {
        Header = "Translate into", PlaceholderText = "Choose a language",
        HorizontalAlignment = HorizontalAlignment.Stretch,
    }, "SelectionLanguage", "Translate into");
    private readonly SelectionPicker sourceLanguage = Identify(new SelectionPicker
    {
        Header = "Source language", PlaceholderText = "Choose the language of your selection",
        HorizontalAlignment = HorizontalAlignment.Stretch,
    }, "SelectionSourceLanguage", "Source language");
    private bool chooseSource;
    private readonly Button retrySource;
    private readonly TextBlock pasteNotice = Label("SelectionPasteNotice");
    private WritingSelectionAnchor? anchor;
    private SelectionPreviewContext? context;
    private readonly Button fixes;
    private WritingPreview? localFixes;
    private bool showingFixes, actionChosen;
    private bool awaitingManualCheck;
    private CancellationTokenSource? request;
    private ReviewEdit? edit;
    private IDisposable? watch;
    private int selectionCheck;
    private IReadOnlyList<SelectionTab> tabs = SelectionTabs.Default;
    private SelectionTab selectedTab = SelectionTabs.Default[0];
    private SelectionAction selectedAction => selectedTab.Action;
    private long changedAt;
    private long restoringAt;
    private bool expanded;
    private bool dismissed;
    private bool dark;
    private bool positive;
    private bool applying;
    private bool pointerInsideCard;
    private bool receivingText;
    private bool needsConnection;
    private string? replacement;

    internal SelectionToolsWindow(Func<WritingSelectionAnchor, CancellationToken, Task<SelectionPreviewContext?>> capture,
        Func<WritingSelectionAnchor, RewriteSelection?, CancellationToken, Task<SelectionTone?>> analyzeTone,
        Action openConnections, IReadOnlyList<SelectionTab> initialTabs, bool taskbarForQa,
        Action<string, WritingSelectionAnchor>? trace = null)
    {
        this.capture = capture;
        this.analyzeTone = analyzeTone;
        this.openConnections = openConnections;
        this.taskbarForQa = taskbarForQa;
        this.trace = trace;
        Text = "TypeOn Selection Tools";
        AccessibleName = "TypeOn selection tools";
        FormBorderStyle = Forms.FormBorderStyle.None;
        StartPosition = Forms.FormStartPosition.Manual;
        Icon = TypeOnIcon.Large;
        ShowInTaskbar = taskbarForQa;
        AutoScaleMode = Forms.AutoScaleMode.None;
        island = new FloatingSurface(this);
        island.Root.Children.Add(canvas);
        surface.Child = WorkspaceLayout.Scroll(body);
        canvas.Children.Add(surface);
        canvas.Children.Add(pointer);
        launcher = MakeButton("Open writing tools for selection", OpenMarker);
        launcher.ClickMode = ClickMode.Press;
        launcher.Content = new FontIcon { Glyph = "\uE73E", FontSize = 15 };
        launcher.MinHeight = launcher.MinWidth = 0;
        launcher.Padding = new Thickness(0);
        launcher.CornerRadius = new CornerRadius(20);
        ToolTipService.SetToolTip(launcher, "Review selection · Ctrl+Shift+F9");
        canvas.Children.Add(launcher);

        moreButton = CreateMoreButton();
        close = MakeButton("Close writing tools", CloseDropdown);
        close.Style = WorkspaceLayout.Style("ShellActionStyle");
        close.Width = close.Height = 32;
        close.Padding = new Thickness(0);
        fixes = MakeButton("Review fixes", ShowLocalFixes);
        close.Content = new FontIcon { Glyph = "\uE8BB", FontSize = 13 };
        ToolTipService.SetToolTip(close, "Close writing tools (Esc)");
        foreach (var tab in SelectionTabs.Default.Append(askTab))
            actionButtons.Add(tab.Action, MakeButton(tab.Name, async () => await SelectTab(tab)));

        InitializeToneControls();
        InitializeSelectionDetails();
        foreach (var picker in new[] { language, sourceLanguage })
        {
            // Keep the editor active for pointer use. Taking foreground focus
            // invalidates the captured selection in some browser editors.
            picker.DropDownOpened += (_, _) => context?.Trace(picker.HasIsolatedScroll
                ? "SelectionLanguageListOpened" : "SelectionLanguageListScrollUnavailable");
            picker.DropDownClosed += (_, _) =>
            {
                context?.Trace("SelectionLanguageListClosed");
                if (GetAsyncKeyState(0x1b) != 0) consumedEscape = true;
                if (layoutPending && expanded && Visible)
                    picker.DispatcherQueue.TryEnqueue(() =>
                    {
                        if (layoutPending && expanded && Visible && !IsDisposed) LayoutCard();
                    });
            };
        }
        language.ItemsSource = WritingLanguages.Translation.Select(entry => entry.Label).ToArray();
        retrySource = MakeButton("Retry with this language", async () => await GeneratePreview());
        sourceLanguage.SelectionChanged += (_, _) =>
        {
            if (!chooseSource || sourceLanguage.SelectedIndex < 0 || context is null || applying || request is not null) return;
            SetResult(null, "Review the source language, then retry.");
        };
        // SelectionChanged can run while WinUI's transient list still owns
        // focus. Wait for dismissal before restoring and checking the editor.
        int originalTarget = -1;
        language.DropDownOpened += (_, _) => originalTarget = language.SelectedIndex;
        language.DropDownClosed += (_, _) =>
        {
            if (language.SelectedIndex != originalTarget) TranslateChoice();
        };
        language.SelectionChanged += (_, _) =>
        {
            if (!language.Browsing) TranslateChoice();
        };
        void TranslateChoice()
        {
            if (language.SelectedIndex < 0 || selectedAction != SelectionAction.Translate || context is null || applying) return;
            var active = context;
            int index = language.SelectedIndex;
            language.DispatcherQueue.TryEnqueue(async () =>
            {
                if (!expanded || !ReferenceEquals(context, active) || selectedAction != SelectionAction.Translate ||
                    language.Browsing || index != language.SelectedIndex || applying) return;
                active.Trace("SelectionLanguageSelected");
                await GeneratePreview();
            });
        }
        connect = MakeButton("Open Connections", () =>
        {
            CloseDropdown();
            this.openConnections();
        });
        accept = MakeButton("Accept", async () => await AcceptPreview());
        preview.AddHandler(UIElement.TappedEvent, new TappedEventHandler(async (_, args) =>
        {
            if (showingFixes || RewriteAction || context?.Source.Snapshot.UsesComposerPaste == true || preview.SelectionLength != 0 ||
                accept.Visibility != Visibility.Visible || !accept.IsEnabled) return;
            args.Handled = true;
            await AcceptPreview();
        }), true);
        retryRewrite = MakeButton("Try again", async () =>
        {
            if (RewriteAction && request is null && !awaitingManualCheck && context?.UsesChatGpt == true)
                await GeneratePreview(retry: true);
        });
        retryRewrite.Content = Caption("Try again", leading: "\uE72C");
        retryRewrite.Style = WorkspaceLayout.Style("ShellActionStyle");
        retryRewrite.HorizontalAlignment = HorizontalAlignment.Left;
        copy = MakeButton("Copy", CopyPreview);
        cancel = MakeButton("Cancel", () =>
        {
            var previous = retryPreview;
            StopRequest();
            if (!RestoreRetry(previous, "Retry cancelled."))
                SetResult(null, "Request cancelled.");
        });
        copy.Content = Caption("Copy", leading: "\uE8C8");
        copy.MinHeight = accept.MinHeight = 36;
        foreach (var button in new[] { sendQuestion, retrySource, copy, connect, cancel, accept }) footer.Children.Add(button);
        footer.HorizontalAlignment = HorizontalAlignment.Right;
        var bottom = new Grid { ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
        previewModel.VerticalAlignment = VerticalAlignment.Center;
        bottom.ColumnSpacing = 8;
        previewModel.FontSize = 12;
        aiModel.HorizontalAlignment = HorizontalAlignment.Left;
        var modelRow = new Grid { ColumnSpacing = 6, ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition() } };
        modelRow.Children.Add(shield);
        Grid.SetColumn(previewModel, 1);
        modelRow.Children.Add(previewModel);
        var identity = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center, Children = { retryRewrite, aiModel, modelRow } };
        bottom.Children.Add(identity);
        Grid.SetColumn(footer, 1);
        bottom.Children.Add(footer);
        var top = new Grid { ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
        top.Children.Add(actions);
        Grid.SetColumn(close, 1);
        close.VerticalAlignment = VerticalAlignment.Top;
        top.Children.Add(close);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var heading = new Grid { ColumnSpacing = 6, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
        heading.Children.Add(status);
        status.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(comparison, 1);
        heading.Children.Add(comparison);
        var results = new StackPanel { Spacing = 6, Children = { heading, changes, preview, versionList, summaryRow } };
        resultPanel.Child = results;
        foreach (var element in new FrameworkElement[] { top, divider, tonePanel, language, question, disclosure, resultPanel, sourceLanguage, pasteNotice, bottom })
            body.Children.Add(element);
        aiModel.SelectionChanged += (_, _) =>
        {
            if (context is not { Choices: { } choices } active || aiModel.SelectedIndex < 0 ||
                aiModel.SelectedIndex >= choices.Length || request is not null || applying) return;
            var choice = choices[aiModel.SelectedIndex];
            active.SelectModel?.Invoke(choice);
            active.Provider = choice.Endpoint?.Label ?? "ChatGPT";
            UpdateProviderHints();
            selectedTone = null;
            if (!showingFixes) PrepareAction();
        };
        timer.Tick += (_, _) => UpdateVisibility();
        island.Root.KeyDown += (_, args) =>
        {
            if (args.Key == VirtualKey.Enter && !args.Handled && (showingFixes || RewriteAction) && !applying &&
                accept.IsEnabled && accept.Visibility == Visibility.Visible && (preview.FocusState != Microsoft.UI.Xaml.FocusState.Unfocused ||
                    versions.Children.OfType<Border>().Any(row => row.Child is RadioButton { FocusState: not Microsoft.UI.Xaml.FocusState.Unfocused })))
            {
                args.Handled = true;
                _ = AcceptPreview();
                return;
            }
            if (args.Key != VirtualKey.Escape || applying || language.IsDropDownOpen || sourceLanguage.IsDropDownOpen || aiModel.IsDropDownOpen) return;
            args.Handled = true;
            HandleEscape();
        };
        SetTabs(initialTabs);
    }

    private static Button MakeButton(string label, Action invoke)
    {
        var button = new Button { Content = label, Padding = new Thickness(10, 6, 10, 6),
            CornerRadius = new CornerRadius(8), AllowFocusOnInteraction = false };
        AutomationProperties.SetName(button, label);
        button.Click += (_, _) => invoke();
        return button;
    }

    internal void SetTabs(IReadOnlyList<SelectionTab> configured)
    {
        Dismiss();
        anchor = null;
        tabButtons.Clear();
        actions.Children.Clear();
        extras.Children.Clear();
        actions.Children.Add(fixes);
        tabs = configured;
        selectedTab = tabs[0];
        for (int i = 0; i < tabs.Count; i++)
        {
            var tab = tabs[i];
            var button = tab.Action == SelectionAction.Custom ?
                MakeButton(tab.Name.Equals("Ask", StringComparison.OrdinalIgnoreCase) ? "Ask (custom)" : tab.Name,
                    async () => await SelectTab(tab)) : actionButtons[tab.Action];
            if (i < SelectionTabs.VisibleCount)
            {
                button.Content = tab.Action == SelectionAction.Tone
                    ? Caption("Tone", trailing: "\uE70D") : AutomationProperties.GetName(button);
                button.HorizontalAlignment = HorizontalAlignment.Left;
                button.HorizontalContentAlignment = HorizontalAlignment.Center;
                actions.Children.Add(button);
            }
            else
            {
                AddMoreAction(button, tab, i > SelectionTabs.VisibleCount && tabs[i - 1].Action != SelectionAction.Custom);
                if (i == SelectionTabs.VisibleCount)
                    AddMoreAction(actionButtons[SelectionAction.Ask], askTab, false);
            }
            tabButtons.Add(tab, button);
        }
        tabButtons.Add(askTab, actionButtons[SelectionAction.Ask]);
        if (tabs.Count <= SelectionTabs.VisibleCount) AddMoreAction(tabButtons[askTab], askTab, false);
        actions.Children.Add(moreButton);
        moreButton.Visibility = Display(extras.Children.Count > 0);
        SetTheme(dark);
    }

    private async Task SelectTab(SelectionTab tab)
    {
        if (applying)
            return;
        moreMenu.Hide();
        actionChosen = true;
        bool switched = showingFixes || tab != selectedTab;
        showingFixes = false;
        if (!switched && (selectedAction == SelectionAction.Tone || request is not null || replacement is not null || positive))
        {
            LayoutCard();
            return;
        }

        StopRequest();
        selectedTab = tab;
        if (switched) ResetSourceLanguage();
        selectedTone = null;
        if (switched && selectedAction == SelectionAction.Translate)
            language.SelectedIndex = -1;
        context?.Trace($"Selection{selectedAction}Selected");
        if (IsAsk)
        {
            SetResult(null, context?.UsesChatGpt == true ? "" : "Connect an AI provider to ask about your selection.",
                connectRequired: context?.UsesChatGpt != true);
            FocusQuestion();
            return;
        }
        PrepareAction();
        if (selectedAction != SelectionAction.Tone &&
            (selectedAction != SelectionAction.Translate || language.SelectedIndex >= 0))
            await GeneratePreview();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE
            if (!taskbarForQa)
                parameters.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW
            return parameters;
        }
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x0021) // WM_MOUSEACTIVATE
        {
            message.Result = 3; // MA_NOACTIVATE
            return;
        }
        if (message.Msg == 0x0046 && message.LParam != 0) // WM_WINDOWPOSCHANGING
        {
            var position = Marshal.PtrToStructure<WindowPosition>(message.LParam);
            position.Flags |= 0x0010 | 0x0200; // SWP_NOACTIVATE | SWP_NOOWNERZORDER
            Marshal.StructureToPtr(position, message.LParam, fDeleteOld: false);
        }
        base.WndProc(ref message);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPosition
    {
        public nint Window, InsertAfter;
        public int X, Y, Width, Height;
        public uint Flags;
    }

    private bool CardHasFocus => IsHandleCreated && NativeEditHost.IsReviewForeground(Handle);
    private bool RestoringEditor => restoringAt != 0 && Stopwatch.GetElapsedTime(restoringAt) < TimeSpan.FromMilliseconds(900);
    private void UpdateProviderHints()
    {
        // A tab can start a request on the first click. Describe its actual
        // destination before the user chooses it, including on keyboard focus.
        foreach (var (tab, button) in tabButtons)
        {
            var action = tab.Action;
            if (!LocalWriting.Supports(action) && action != SelectionAction.Custom)
                continue;
            string hint = context switch
            {
                null => "Select editable text to use writing tools.",
                { UsesChatGpt: true } when action == SelectionAction.Custom =>
                    $"Send this selection and the {tab.Name} instructions to {context.Provider} for a preview.",
                _ when action == SelectionAction.Custom => "Connect an AI provider to use this custom tab.",
                { UsesChatGpt: true } => $"Send this selection to {context.Provider} for a preview.",
                _ when action == SelectionAction.Shorten => "Preview shorter wording on this device.",
                _ when action == SelectionAction.Proofread => "Check spelling, grammar and punctuation on this device.",
                _ => "Preview corrections and clarity suggestions on this device.",
            };
            AutomationProperties.SetHelpText(button, hint);
            ToolTipService.SetToolTip(button, hint);
        }
    }

    private void PrepareAction()
    {
        if (context is null)
            SetResult(null, "Select editable text to use writing tools.");
        else if (IsAsk)
            SetResult(null, "", connectRequired: !context.UsesChatGpt);
        else if (selectedAction == SelectionAction.Tone)
            SetResult(null, "Choose a tone to preview.");
        else if (!context.UsesChatGpt && LocalWriting.Supports(selectedAction))
            SetResult(null, "Preview corrections on this device.");
        else if (!context.UsesChatGpt)
            SetResult(null, "Connect an AI provider to rewrite or translate this selection.", connectRequired: true);
        else
            SetResult(null, selectedAction == SelectionAction.Translate ? "Choose a target language." :
                $"Select a tab to preview a rewrite with {context?.Provider}.");
    }
    private bool StreamingAction => context?.UsesChatGpt == true && SelectionTabs.StreamsPreview(selectedAction);

    private long markerRefresh;
    private bool markerPressed;

    private void OpenMarker()
    {
        markerPressed = true;
        // A pointer press can synchronously invalidate the host snapshot.
        // Let the focus monitor publish the refreshed range before capture.
        launcher.DispatcherQueue.TryEnqueue(() =>
        {
            if (!markerPressed || markerRefresh != 0 || IsDisposed) return;
            OpenActions("SelectionArrowClicked");
        });
    }

    internal void UpdateAnchor(WritingSelectionAnchor? next, bool toneEnabled = false)
    {
        selectionCheck++;
        if (!expanded && Visible && !dismissed && anchor is { } marker &&
            GetForegroundWindow() == marker.Field.Window.Handle)
        {
            if (next is null && (markerRefresh != 0 || Bounds.Contains(Forms.Cursor.Position)))
            {
                if (markerRefresh == 0) markerRefresh = Stopwatch.GetTimestamp();
                return;
            }
            if (next is { } refreshed && refreshed.Field == marker.Field &&
                refreshed.Bounds == marker.Bounds && refreshed.FirstLine == marker.FirstLine)
            {
                markerRefresh = 0;
                anchor = refreshed;
                if (markerPressed && opening is null) OpenActions("SelectionArrowClicked");
                return;
            }
        }
        if (anchor == next)
            return;
        if (context is { } active && active.Permitted() && (CardHasFocus || RestoringEditor || applying))
        {
            if (next is null)
                return;
            if (anchor is { } before && next.Value.Field == before.Field && next.Value.Bounds == before.Bounds)
            {
                anchor = next;
                return;
            }
        }

        if (next is { } current && anchor is { } previous && current.Field == previous.Field && current.Revision == previous.Revision)
        {
            anchor = next;
            if (Visible)
                LayoutCard();
            return;
        }

        if (expanded && context is { } open && open.Permitted() && anchor is { } displayed &&
            (next is null || next.Value.Field == displayed.Field) &&
            GetForegroundWindow() == displayed.Field.Window.Handle)
        {
            _ = RecheckSelection(open, next, toneEnabled);
            return;
        }
        ResetAnchor(next, toneEnabled);
    }

    private async Task RecheckSelection(SelectionPreviewContext active, WritingSelectionAnchor? next, bool toneEnabled)
    {
        int check = ++selectionCheck;
        // The focus monitor can clear the anchor before reporting the same native selection at a new revision.
        if (next is null)
            await Task.Delay(160);
        if (check != selectionCheck || applying || !ReferenceEquals(context, active))
            return;
        bool matches = await Task.Run(active.Source.SelectionStillMatches);
        if (check != selectionCheck || applying || !ReferenceEquals(context, active))
            return;
        if (!matches || !active.Permitted())
            ResetAnchor(next, toneEnabled);
        else if (next is not null)
        {
            anchor = next;
            LayoutCard();
        }
    }

    private void ResetAnchor(WritingSelectionAnchor? next, bool toneEnabled)
    {
        Dismiss();
        anchor = next;
        InitializeToneFeedback(toneEnabled);
        dismissed = false;
        changedAt = Stopwatch.GetTimestamp();
        if (next is not null)
            timer.Start();
    }

    internal bool OpenFromKeyboard()
    {
        if (anchor is not { } selection || GetForegroundWindow() != selection.Field.Window.Handle)
            return false;
        if (!expanded)
        {
            dismissed = false;
            OpenActions("SelectionKeyboardOpened", keyboard: true);
        }
        else if (context is not null)
            FocusActions();
        else
            return false;
        return true;
    }

    private void FocusActions()
    {
        // The explicit shortcut lets keyboard and assistive-technology users operate the same dropdown.
        Reveal();
        timer.Start();
        SetForegroundWindow(Handle);
        if (CardHasFocus)
        {
            island.Enter();
            FloatingSurface.Focus(tabButtons[tabs[0]]);
        }
    }

    private async void OpenActions(string trigger, bool keyboard = false)
    {
        if (expanded || dismissed || anchor is not { } current || GetForegroundWindow() != current.Field.Window.Handle)
            return;
        if (opening is not null)
        {
            keyboardOpening |= keyboard;
            return;
        }
        trace?.Invoke(trigger, current);
        using var pending = new CancellationTokenSource();
        opening = pending;
        keyboardOpening = keyboard;
        SelectionPreviewContext? captured;
        try { captured = await capture(current, pending.Token); }
        finally { if (ReferenceEquals(opening, pending)) opening = null; }
        if (markerPressed && !pending.IsCancellationRequested && !IsDisposed && !dismissed && !expanded)
        {
            if (markerRefresh != 0) return;
            if (anchor is { } updated && updated.Revision != current.Revision)
            {
                OpenActions("SelectionArrowClicked");
                return;
            }
            markerPressed = false;
        }
        if (pending.IsCancellationRequested || IsDisposed || dismissed ||
            anchor is not { } live || live.Field != current.Field || live.Revision != current.Revision ||
            GetForegroundWindow() != current.Field.Window.Handle || captured?.Permitted() == false)
            return;
        aiModel.ItemsSource = captured?.Choices?.Select(c => c.Label).ToArray();
        aiModel.SelectedIndex = captured?.Choices is { Length: > 0 } ? 0 : -1;
        context = captured;
        // The marker can predate the verified passage or a browser selection update.
        if (captured is not null && toneEnabled)
        {
            StopToneFeedback();
            InitializeToneFeedback(true);
            StartToneFeedback();
        }
        expanded = true;
        UpdateProviderHints();
        if (context is { } active)
        {
            watch = active.Source.Watch(() =>
            {
                if (!applying && !CardHasFocus && ReferenceEquals(context, active))
                    _ = RecheckSelection(active, null, toneEnabled);
            });
        }
        selectedTab = tabs[0];
        ResetSourceLanguage();
        selectedTone = null;
        language.SelectedIndex = -1;
        fixes.Content = "Fix";
        AutomationProperties.SetName(fixes, "Fix");
        AutomationProperties.SetHelpText(fixes, "Check the selection on this device.");
        ToolTipService.SetToolTip(fixes, "Check the selection on this device.");
        PrepareAction();
        trace?.Invoke("SelectionCardVisible", current);
        if (keyboardOpening && context is not null)
            FocusActions();
        if (captured is null) return;
        var result = await captured.CheckLocal();
        if (!ReferenceEquals(context, captured) || IsDisposed || !captured.Permitted()) return;
        if (result.WholeSelection is null || result.LocalFixSummary is null)
        {
            localCheckMessage = result.Failure is null ? "No local fixes found for this selection." : RewriteWindow.Explain(result.Failure);
            if (showingFixes) ShowLocalFixes();
            return;
        }
        localFixes = result;
        fixes.Content = Caption($"Fix {result.LocalFixCount}", leading: "\uE930");
        ToolTipService.SetToolTip(fixes, result.LocalFixSummary);
        AutomationProperties.SetName(fixes, $"Fix {result.LocalFixCount}");
        AutomationProperties.SetHelpText(fixes, result.LocalFixSummary);
        if ((!actionChosen || showingFixes) && !moreMenu.IsOpen && !applying && request is null)
            ShowLocalFixes();
        else
            LayoutCard();
    }

    private void ShowLocalFixes()
    {
        if (applying || context is not { } active || !active.Permitted()) return;
        actionChosen = true;
        StopRequest();
        moreMenu.Hide();
        showingFixes = true;
        selectedTone = null;
        ResetSourceLanguage();
        language.SelectedIndex = -1;
        if (localFixes?.WholeSelection is { } text)
        {
            active.Trace("SelectionLocalFixesReady");
            SetResult(text, "Preview", model: localFixes.Model);
        }
        else SetResult(null, localCheckMessage, model: "Local Rust engine");
    }

    private void ResetSourceLanguage()
    {
        chooseSource = false;
        sourceLanguage.SelectedIndex = -1;
        sourceLanguage.ItemsSource = null;
    }

    private async Task GeneratePreview(bool retry = false)
    {
        if (context is not { } active || !active.Permitted() || applying ||
            IsAsk && (!sendQuestion.IsEnabled || string.IsNullOrWhiteSpace(question.Text)) ||
            selectedAction == SelectionAction.Translate && language.SelectedIndex < 0 ||
            selectedAction == SelectionAction.Tone && selectedTone is null)
            return;
        if (!active.UsesChatGpt && selectedTone != TonePreset.Diplomatic && !LocalWriting.Supports(selectedAction))
        {
            SetResult(null, "Connect an AI provider to rewrite or translate this selection.", connectRequired: true);
            return;
        }
        StopRequest();
        using var run = new CancellationTokenSource();
        request = run;
        var tab = selectedTab;
        var action = tab.Action;
        var style = action switch
        {
            SelectionAction.Rephrase => RewriteStyle.Rephrase,
            SelectionAction.Proofread => RewriteStyle.Proofread,
            SelectionAction.Shorten => RewriteStyle.Shorter,
            SelectionAction.Custom => RewriteStyle.Custom,
            _ => RewriteStyle.Improve,
        };
        string? target = action == SelectionAction.Translate ? WritingLanguages.Translation[language.SelectedIndex].Tag : null;
        var sources = target is null ? WritingLanguages.RewriteSources : WritingLanguages.Translation;
        int index = sourceLanguage.SelectedIndex;
        string? source = chooseSource && index >= 0 && index < sources.Count
            ? sources[index].Tag : null;
        TonePreset? tone = action == SelectionAction.Tone ? selectedTone : null;
        long lastChunk = 0;
        bool waitingForChunk = false;
        int nextElapsedUpdate = 2;
        IProgress<string>? progress = StreamingAction ? new Progress<string>(ShowDraft) : null;
        Microsoft.UI.Dispatching.DispatcherQueueTimer? feedback = null;
        string? completed = null;
        if (retry && RewriteAction && replacement is { } prior)
            retryPreview = new(prior, previewModel.Text, changeSwitch.IsOn);
        SetResult(null, tone is not null ? $"Preparing {tone} wording…" : active.UsesChatGpt && tone != TonePreset.Diplomatic
            ? $"Waiting for {active.Provider}…" : "Preparing suggestion…", keepVersions: retryPreview is not null);
        try
        {
            bool returnToQuestion = action == SelectionAction.Ask && CardHasFocus;
            bool confirmed = await ConfirmSelection(active);
            if (returnToQuestion && IsCurrent() && !moreMenu.IsOpen && Visible && anchor is { } sourceAnchor &&
                GetForegroundWindow() == sourceAnchor.Field.Window.Handle)
                FocusQuestion();
            if (!confirmed || !IsCurrent())
            {
                if (IsCurrent())
                {
                    active.Trace($"Selection{action}SelectionChanged");
                    SetResult(null, "The selection changed. Select the text again.");
                }
                return;
            }

            active.Trace($"Selection{action}Requested");
            feedback = status.DispatcherQueue.CreateTimer();
            feedback.Interval = TimeSpan.FromSeconds(1);
            var started = System.Diagnostics.Stopwatch.StartNew();
            feedback.Tick += (_, _) =>
            {
                if (!IsCurrent()) return;
                if (receivingText)
                {
                    if (waitingForChunk || Stopwatch.GetElapsedTime(lastChunk).TotalSeconds < 3) return;
                    waitingForChunk = true;
                    status.Text = "Waiting for more text. You can cancel.";
                }
                else
                {
                    int seconds = (int)started.Elapsed.TotalSeconds;
                    if (seconds < nextElapsedUpdate) return;
                    // Avoid relayout and live-region announcements every second.
                    nextElapsedUpdate = seconds + 5;
                    status.Text = $"Preparing {tone?.ToString() ?? action.ToString()} preview ({seconds}s). You can cancel.";
                }
                LayoutCard();
            };
            feedback.Start();
            var result = await active.Generate(action, new(style, action == SelectionAction.Ask ? question.Text.Trim() : tab.Prompt, source, target, "") { Tone = tone, Retry = retry },
                progress is null ? null : progress.Report, run.Token);
            if (!IsCurrent())
                return;
            string? suggestion = result.WholeSelection ??
                (result.Paragraphs is { Length: 1 } single ? single[0].Alternatives.FirstOrDefault() : null);
            string? failure = result.Failure ?? result.Paragraphs.FirstOrDefault(part => part.Failure is not null &&
                part.Failure is not ("no_improvement" or "no_corrections"))?.Failure;
            bool noChange = suggestion is null && failure is null && result.Paragraphs.Length > 0 &&
                result.Paragraphs.All(part => part.Failure is "no_improvement" or "no_corrections");
            string message = noChange && !active.UsesChatGpt && LocalWriting.Supports(action)
                ? action == SelectionAction.Shorten ? "No shorter wording found locally." : "No local fixes found for this selection." :
                noChange ? "This selection already reads well." :
                suggestion is not null ? "Suggested text" : RewriteWindow.Explain(failure ?? "invalid_response");
            if (failure is "source_uncertain" or "source_region_required" or "unsupported_language" or "unsupported_rewrite_language" or "same_language")
            {
                if (!chooseSource)
                {
                    sourceLanguage.ItemsSource = sources.Select(entry => entry.Label).ToArray();
                    chooseSource = true;
                }
                message = failure == "same_language" ? "Choose different source and target languages." :
                    "Choose the source language below, then retry. For mixed text, select one language at a time.";
            }
            if (suggestion is null && (noChange || failure is "timeout" or "invalid_response" or "details_changed" or
                "rate_limit" or "chatgpt_limit" or "api_limit" or "chatgpt_unavailable" or "api_unavailable" or "unavailable") &&
                RestoreRetry(retryPreview, message))
            {
                completed = $"Selection{action}" + (noChange ? "NoChange" : "PreviewRejected");
                return;
            }
            if (suggestion is not null && action == SelectionAction.Ask) message = "Answer";
            if (tone is { } preset && suggestion is not null)
            {
                var assessment = await active.AssessTone(suggestion, run.Token);
                if (!IsCurrent()) return;
                message = SelectionTone.PreviewLabel(preset, assessment);
            }
            if (tone is not null && noChange) message = $"No wording changes returned for {tone}.";
            if (suggestion is not null && action == SelectionAction.Improve) message = "Improved text";
            if (suggestion is not null && action == SelectionAction.Rephrase)
            {
                if (result.AlternateSelection is { } second)
                {
                    CreateOptions(suggestion, second);
                    message = "";
                }
                else versions.Children.Clear();
            }
            SetResult(suggestion, message, noChange, result.Model, connectRequired: failure is "chatgpt_sign_in" or "api_key" or "api_model");
            completed = $"Selection{action}" + (noChange ? "NoChange" : suggestion is null ? "PreviewRejected" : "PreviewReady");
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or HttpRequestException or
            InvalidDataException or System.Text.Json.JsonException or COMException or OperationCanceledException)
        {
            if (IsCurrent())
            {
                if (!RestoreRetry(retryPreview, "Couldn’t prepare a preview."))
                    SetResult(null, "Couldn’t prepare a preview. Select the option again to retry.");
                active.Trace($"Selection{action}PreviewFailed{error.GetType().Name}");
            }
        }
        finally
        {
            feedback?.Stop();
            if (ReferenceEquals(request, run))
            {
                request = null;
                retryPreview = null;
                if (!active.Permitted())
                    Dismiss();
                else
                {
                    LayoutCard();
                    if (completed is not null)
                    {
                        preview.UpdateLayout();
                        active.Trace(completed);
                    }
                }
            }
        }

        bool IsCurrent() => ReferenceEquals(request, run) && ReferenceEquals(context, active) &&
            selectedTab == tab && active.Permitted();

        void ShowDraft(string text)
        {
            if (!Visible || !IsCurrent() || replacement is not null)
                return;
            bool first = !receivingText;
            lastChunk = Stopwatch.GetTimestamp();
            receivingText = true;
            preview.Text = text.ReplaceLineEndings(Environment.NewLine);
            if (first || waitingForChunk)
            {
                waitingForChunk = false;
                preview.IsEnabled = false;
                status.Text = tone is null ? "Preview in progress…" : $"{tone} preview in progress…";
                LayoutCard();
            }
            if (first)
            {
                preview.UpdateLayout();
                active.Trace($"Selection{action}FirstText");
            }
            else
                active.Trace($"Selection{action}StreamTextUpdated");
        }
    }

    private async Task<bool> ConfirmSelection(SelectionPreviewContext active)
    {
        if (!active.Permitted())
            return false;
        if (CardHasFocus)
        {
            restoringAt = Stopwatch.GetTimestamp();
            if (!NativeEditHost.TryRestore(active.Source.Snapshot, Handle))
                return false;
        }
        return await Task.Run(active.Source.WaitForMatchingSelection);
    }

    private async Task AcceptPreview()
    {
        if (IsAsk || awaitingManualCheck || context is not { } active || replacement is not { } text || !active.Source.CanReplace(text) ||
            request is not null || applying || !active.Permitted())
            return;
        string operation = showingFixes ? "LocalFixes" : selectedAction.ToString();
        active.Trace("SelectionAcceptRequested");
        applying = true;
        status.Text = "Checking the selection and applying changes…";
        string? failureHint = null;
        LayoutCard();
        EditOutcome outcome = EditOutcome.Stale;
        try
        {
            if (await ConfirmSelection(active) && ReferenceEquals(active, context) && active.Permitted())
            {
                edit = active.Source.Replacement(text);
                var pending = edit;
                outcome = await pending.ApplyFromReviewAsync(active.EditPermitted);
                failureHint = pending.ComposerFailureHint;
            }
            active.Trace($"Selection{operation}{outcome}");
            if (outcome is EditOutcome.Applied or EditOutcome.Unconfirmed) active.RefreshEditor();
        }
        finally
        {
            applying = false;
            edit = null;
        }
        if (!ReferenceEquals(active, context))
            return;
        if (outcome == EditOutcome.Applied || !active.Permitted())
            Dismiss();
        else if (outcome == EditOutcome.Unconfirmed)
        {
            // A dispatched edit can still arrive. Keep the user's preview but
            // never issue a second edit from this selection, even after a tab switch.
            awaitingManualCheck = true;
            SetResult(text, "TypeOn couldn’t confirm the change. Select the text again to retry.",
                model: previewModel.Text);
        }
        else if (outcome == EditOutcome.Unavailable && active.Source.Snapshot.UsesComposerPaste)
            SetResult(text, $"No paste was sent. {failureHint ?? "Check the selection."} You can also use Copy.", model: previewModel.Text);
        else
            SetResult(null, "The selection changed. Select the text again.");
    }

    private void CopyPreview()
    {
        if (context is not { } active || !active.Permitted() || request is not null || applying || replacement is not { } text)
            return;
        SetResult(text, WritingClipboard.TryCopy(text, privateContent: awaitingManualCheck) ? "Copied." : "The clipboard is unavailable. Try again.",
            model: previewModel.Text);
    }

    private void SetResult(string? text, string message, bool success = false, string? model = null,
        bool connectRequired = false, bool keepVersions = false)
    {
        // During a retry keep the selected radio row mounted but hidden.
        if (!keepVersions && (text is null || showingFixes || selectedAction != SelectionAction.Rephrase))
            versions.Children.Clear();
        if (replacement != text) changeSwitch.IsOn = false;
        replacement = text;
        RenderChanges(text);
        receivingText = false;
        preview.IsEnabled = true;
        preview.Text = (text ?? "").ReplaceLineEndings(Environment.NewLine);
        status.Text = selectedAction == SelectionAction.Tone ? message.Replace(" preview · Detected:", " · Detected:") : message;
        AutomationProperties.SetHelpText(status, showingFixes ? "Use Show changes to compare original and corrected text." : "");
        positive = success;
        previewModel.Text = model == "Local Rust engine" ? "On device" : model ?? "";
        AutomationProperties.SetName(previewModel, model is null ? "" : $"Model used {model}");
        needsConnection = connectRequired;
        LayoutCard();
    }

    private void StopRequest()
    {
        var pending = request;
        request = null;
        retryPreview = null;
        pending?.Cancel();
    }

    private void CloseDropdown()
    {
        if (applying)
            return;
        if (CardHasFocus && context is { } active)
            NativeEditHost.TryRestore(active.Source.Snapshot, Handle);
        Dismiss();
    }

    private void Dismiss()
    {
        opening?.Cancel();
        opening = null;
        selectionCheck++;
        if (Visible && anchor is { } previous)
            trace?.Invoke(expanded ? "SelectionCardHidden" : "SelectionArrowHidden", previous);
        markerRefresh = 0;
        markerPressed = false;
        dismissed = true;
        expanded = false;
        layoutPending = false;
        language.IsDropDownOpen = sourceLanguage.IsDropDownOpen = false;
        consumedEscape = false;
        moreMenu.Hide();
        StopToneFeedback();
        pointerInsideCard = false;
        restoringAt = 0;
        context = null;
        question.Text = "";
        tracked.Inlines.Clear();
        localFixes = null;
        localCheckMessage = "Checking the selection…";
        versions.Children.Clear();
        changeSummary.Text = "";
        showingFixes = actionChosen = false;
        awaitingManualCheck = false;
        replacement = null;
        receivingText = false;
        previewMeasure.Text = "";
        preview.Text = "";
        StopRequest();
        edit?.Revoke();
        watch?.Dispose();
        watch = null;
        Hide();
        timer.Stop();
    }

    private void UpdateVisibility()
    {
        if (markerRefresh != 0 && Stopwatch.GetElapsedTime(markerRefresh) > TimeSpan.FromMilliseconds(300))
        {
            ResetAnchor(null, false);
            return;
        }
        if (anchor is not { } live || !(GetForegroundWindow() == live.Field.Window.Handle || CardHasFocus && expanded) ||
            context?.Permitted() == false)
        {
            Dismiss();
            return;
        }
        if (Visible)
        {
            short escape = GetAsyncKeyState(0x1b);
            if (escape != 0 && !language.IsDropDownOpen && !sourceLanguage.IsDropDownOpen && !aiModel.IsDropDownOpen)
                HandleEscape();
            if (escape >= 0) consumedEscape = false;
            if (trace is { } report && expanded && Visible)
            {
                bool inside = card.Contains(PointToClient(Forms.Cursor.Position));
                if (inside != pointerInsideCard)
                {
                    pointerInsideCard = inside;
                    report(inside ? "SelectionPointerEnteredCard" : "SelectionPointerLeftCard", live);
                }
            }
            return;
        }
        if (dismissed || Forms.Control.MouseButtons != Forms.MouseButtons.None ||
            Stopwatch.GetElapsedTime(changedAt) < TimeSpan.FromMilliseconds(160))
            return;
        Point reference = new(live.FirstLine.Left + live.FirstLine.Width / 2, live.FirstLine.Top + live.FirstLine.Height / 2);
        if (GetAncestor(WindowFromPoint(reference), 2) == live.Field.Window.Handle)
        {
            Reveal();
            if (Visible)
                trace?.Invoke("SelectionArrowVisible", live);
        }
    }

    private void Reveal()
    {
        LayoutCard();
        if (!Visible)
            ShowWindow(Handle, 8); // SW_SHOWNA
        SetWindowPos(Handle, -1, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
        StartToneFeedback();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            opening?.Cancel();
            StopRequest();
            StopToneFeedback();
            edit?.Revoke();
            watch?.Dispose();
            timer.Dispose();
            island?.Dispose();
        }
        base.Dispose(disposing);
    }

    [DllImport("user32.dll", ExactSpelling = true)] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern nint GetAncestor(nint window, uint relation);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool SetWindowPos(nint window, nint insertAfter,
        int x, int y, int width, int height, uint flags);
}
