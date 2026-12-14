using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using TypeOn.Inference;
using WritingAssistant.Engine;
using WritingAssistant.Focus;

namespace WritingAssistant;

internal sealed record SelectionPreviewContext(RewriteSelection Source, bool UsesChatGpt, Func<bool> Permitted,
    Func<SelectionAction, WritingRequest, Action<string>?, CancellationToken, Task<WritingPreview>> Generate,
    Action<string> Trace);

internal sealed partial class SelectionToolsWindow : Form
{
    private readonly Func<WritingSelectionAnchor, SelectionPreviewContext?> capture;
    private readonly Func<WritingSelectionAnchor, RewriteSelection?, CancellationToken, Task<SelectionTone?>> analyzeTone;
    private readonly Action openConnections;
    private readonly Action<string, WritingSelectionAnchor>? trace;
    private readonly bool taskbarForQa;
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 40 };
    private readonly Panel surface = new();
    private readonly Panel actions = new();
    private readonly FlowLayoutPanel extras = new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
    private readonly Panel footer = new();
    private readonly List<CardButton> buttons = [];
    private readonly Dictionary<SelectionAction, CardButton> actionButtons = new();
    private readonly Dictionary<SelectionTab, CardButton> tabButtons = new();
    private readonly ToolTip tabNames = new();
    private readonly CardButton launcher;
    private readonly CardButton moreButton;
    private readonly CardButton close;
    private readonly CardButton connect;
    private readonly CardButton accept;
    private readonly CardButton copy;
    private readonly CardButton cancel;
    private readonly SuccessLabel status = new() { AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Font cardFont = new("Segoe UI", 10);
    private readonly Font modelFont = new("Segoe UI", 8);
    private readonly Label previewModel = new() { AutoEllipsis = true, TextAlign = ContentAlignment.MiddleRight };
    private readonly TextBox preview = new() { Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None,
        AccessibleName = "Suggested text" };
    private Point? previewPress;
    private readonly ComboBox language = new() { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Translate into" };
    private WritingSelectionAnchor? anchor;
    private SelectionPreviewContext? context;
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
    private bool more;
    private bool dismissed;
    private bool dark;
    private bool positive;
    private bool applying;
    private bool pointerInsideCard;
    private bool receivingText;
    private bool needsConnection;
    private string? replacement;

    internal SelectionToolsWindow(Func<WritingSelectionAnchor, SelectionPreviewContext?> capture,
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
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = taskbarForQa;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        Font = cardFont;
        KeyPreview = true;
        launcher = Button("", () => OpenActions("SelectionArrowClicked"), Glyph.Chevron);
        launcher.AccessibleName = "Open writing tools for selection";
        launcher.MouseEnter += (_, _) => OpenActions("SelectionArrowHovered");
        moreButton = Button("More", () =>
        {
            more = !more;
            toneTip.Hide();
            context?.Trace(more ? "SelectionMoreOpened" : "SelectionMoreClosed");
            LayoutCard();
            if (more)
                extras.AutoScrollPosition = Point.Empty;
        });
        close = Button("", CloseDropdown, Glyph.Close);
        close.AccessibleName = "Close writing tools";
        Controls.Add(surface);
        Controls.Add(launcher);
        previewModel.Font = modelFont;
        surface.Controls.AddRange([actions, extras, tonePanel, language, status, preview, previewModel, footer, headerRule, footerRule]);
        actions.Controls.AddRange([moreButton, close, closeRule]);
        foreach (var tab in SelectionTabs.Default)
        {
            var glyph = tab.Action switch
            {
                SelectionAction.Proofread => Glyph.Check,
                SelectionAction.Shorten => Glyph.Shorten,
                _ => Glyph.None,
            };
            actionButtons.Add(tab.Action, Button(tab.Name, async () => await SelectTab(tab), glyph));
            if (LocalWriting.Supports(tab.Action))
            {
                var button = actionButtons[tab.Action];
                button.QueryAccessibilityHelp += (_, args) => args.HelpString = button.AccessibleDescription;
            }
        }
        InitializeToneControls();
        language.Items.AddRange(WritingLanguages.Translation.Select(entry => entry.Label).ToArray());
        language.SelectionChangeCommitted += async (_, _) =>
        {
            if (selectedAction != SelectionAction.Translate || context is null || applying)
                return;
            context.Trace("SelectionLanguageSelected");
            await GeneratePreview();
        };
        connect = Button("Connect ChatGPT", () =>
        {
            CloseDropdown();
            this.openConnections();
        });
        accept = Button("Accept", async () => await AcceptPreview());
        preview.MouseDown += (_, args) => previewPress = args.Button == MouseButtons.Left ? args.Location : null;
        preview.MouseUp += async (_, args) =>
        {
            var press = previewPress;
            previewPress = null;
            if (context?.Source.Snapshot.UsesComposerPaste != true && args.Button == MouseButtons.Left &&
                press is { } start && accept.Enabled &&
                preview.ClientRectangle.Contains(args.Location) && preview.SelectionLength == 0 &&
                new Rectangle(start.X - Px(4), start.Y - Px(4), Px(8), Px(8)).Contains(args.Location))
                await AcceptPreview();
        };
        copy = Button("Copy", CopyPreview, Glyph.Copy);
        cancel = Button("Cancel", () =>
        {
            StopRequest();
            SetResult(null, "Request cancelled.");
        });
        footer.Controls.AddRange([connect, accept, copy, cancel]);
        timer.Tick += (_, _) => UpdateVisibility();
        KeyDown += (_, args) =>
        {
            if (args.KeyCode != Keys.Escape || applying)
                return;
            args.Handled = args.SuppressKeyPress = true;
            CloseDropdown();
        };

        SetTabs(initialTabs);
    }

    internal void SetTabs(IReadOnlyList<SelectionTab> configured)
    {
        Dismiss();
        anchor = null;
        foreach (var (tab, button) in tabButtons)
        {
            if (tab.Action != SelectionAction.Custom)
                continue;
            tabNames.SetToolTip(button, null);
            buttons.Remove(button);
            button.Dispose();
        }
        tabButtons.Clear();
        extras.Controls.Clear();
        tabs = configured;
        selectedTab = tabs[0];
        for (int i = 0; i < tabs.Count; i++)
        {
            var tab = tabs[i];
            var button = tab.Action == SelectionAction.Custom ?
                Button(tab.Name, async () => await SelectTab(tab)) : actionButtons[tab.Action];
            if (tab.Action == SelectionAction.Custom)
                tabNames.SetToolTip(button, tab.Name);
            button.Margin = Padding.Empty;
            button.TabIndex = i;
            if (i < SelectionTabs.VisibleCount)
                actions.Controls.Add(button);
            else
            {
                extras.Controls.Add(button);
                extras.Controls.SetChildIndex(button, i - SelectionTabs.VisibleCount);
            }
            tabButtons.Add(tab, button);
        }
        moreButton.TabIndex = SelectionTabs.VisibleCount;
        close.TabIndex = SelectionTabs.VisibleCount + 1;
        SetTheme(dark);
    }

    private async Task SelectTab(SelectionTab tab)
    {
        if (applying)
            return;
        more = false;
        toneTip.Hide();
        bool switched = tab != selectedTab;
        if (!switched && (selectedAction == SelectionAction.Tone || request is not null || replacement is not null || positive))
        {
            LayoutCard();
            return;
        }

        StopRequest();
        selectedTab = tab;
        selectedTone = null;
        if (switched && selectedAction == SelectionAction.Translate)
            language.SelectedIndex = -1;
        context?.Trace($"Selection{selectedAction}Selected");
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

    private bool CardHasFocus => IsHandleCreated && GetForegroundWindow() == Handle;
    private bool RestoringEditor => restoringAt != 0 && Stopwatch.GetElapsedTime(restoringAt) < TimeSpan.FromMilliseconds(900);
    private void PrepareAction()
    {
        if (context is null)
            SetResult(null, "Select editable text to use writing tools.");
        else if (selectedAction == SelectionAction.Tone)
            SetResult(null, "Choose a tone to preview.");
        else if (!context.UsesChatGpt && LocalWriting.Supports(selectedAction))
            SetResult(null, "Preview corrections on this device.");
        else if (!context.UsesChatGpt)
            SetResult(null, "Connect ChatGPT to rewrite or translate this selection.", connectRequired: true);
        else
            SetResult(null, selectedAction == SelectionAction.Translate ? "Choose a target language." :
                "Select a tab to preview a rewrite with ChatGPT.");
    }
    private bool StreamingAction => context?.UsesChatGpt == true &&
        selectedAction is SelectionAction.Improve or SelectionAction.Rephrase or SelectionAction.Translate;

    internal void UpdateAnchor(WritingSelectionAnchor? next, bool toneEnabled = false)
    {
        selectionCheck++;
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
        if (anchor is not { } selection || GetForegroundWindow() != selection.Field.Window.Handle ||
            !OpenActions("SelectionKeyboardOpened"))
            return false;
        // The explicit shortcut lets keyboard and assistive-technology users operate the same dropdown.
        Reveal();
        timer.Start();
        SetForegroundWindow(Handle);
        tabButtons[tabs[0]].Focus();
        return true;
    }

    private bool OpenActions(string trigger)
    {
        if (expanded)
            return context is not null;
        if (anchor is not { } current || GetForegroundWindow() != current.Field.Window.Handle)
            return false;
        trace?.Invoke(trigger, current);
        context = capture(current);
        expanded = true;
        // A tab can start a request on the first click. Describe its actual
        // destination before the user chooses it, including on keyboard focus.
        foreach (var (action, button) in actionButtons)
        {
            if (!LocalWriting.Supports(action))
                continue;
            string hint = context switch
            {
                null => "Select editable text to use writing tools.",
                { UsesChatGpt: true } => "Send this selection to ChatGPT for a preview.",
                _ when action == SelectionAction.Shorten => "Preview shorter wording on this device.",
                _ when action == SelectionAction.Proofread => "Check spelling, grammar and punctuation on this device.",
                _ => "Preview corrections and clarity suggestions on this device.",
            };
            button.AccessibleDescription = hint;
            tabNames.SetToolTip(button, hint);
        }
        if (context is { } active)
        {
            watch = active.Source.Watch(() =>
            {
                if (!applying && !CardHasFocus && ReferenceEquals(context, active))
                    _ = RecheckSelection(active, null, toneEnabled);
            });
        }
        selectedTab = tabs[0];
        selectedTone = null;
        language.SelectedIndex = -1;
        PrepareAction();
        trace?.Invoke("SelectionCardVisible", current);
        return context is not null;
    }

    private async Task GeneratePreview()
    {
        if (context is not { } active || !active.Permitted() || applying ||
            selectedAction == SelectionAction.Translate && language.SelectedIndex < 0 ||
            selectedAction == SelectionAction.Tone && selectedTone is null)
            return;
        if (!active.UsesChatGpt && selectedTone != TonePreset.Diplomatic && !LocalWriting.Supports(selectedAction))
        {
            SetResult(null, "Connect ChatGPT to rewrite or translate this selection.", connectRequired: true);
            return;
        }
        StopRequest();
        using var run = new CancellationTokenSource();
        request = run;
        var action = selectedAction;
        var style = action switch
        {
            SelectionAction.Rephrase => RewriteStyle.Rephrase,
            SelectionAction.Proofread => RewriteStyle.Proofread,
            SelectionAction.Shorten => RewriteStyle.Shorter,
            SelectionAction.Custom => RewriteStyle.Custom,
            _ => RewriteStyle.Improve,
        };
        string? target = action == SelectionAction.Translate ? WritingLanguages.Translation[language.SelectedIndex].Tag : null;
        TonePreset? tone = action == SelectionAction.Tone ? selectedTone : null;
        IProgress<string>? progress = StreamingAction ? new Progress<string>(ShowDraft) : null;
        string? completed = null;
        SetResult(null, active.UsesChatGpt && action != SelectionAction.Tone ? "Waiting for ChatGPT…" : "Preparing suggestion…");
        try
        {
            if (!await ConfirmSelection(active) || !IsCurrent())
            {
                if (IsCurrent())
                {
                    active.Trace($"Selection{action}SelectionChanged");
                    SetResult(null, "The selection changed. Select the text again.");
                }
                return;
            }

            active.Trace($"Selection{action}Requested");
            var result = await active.Generate(action, new(style, selectedTab.Prompt, null, target, "") { Tone = tone },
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
            SetResult(suggestion, message, noChange, result.Model, connectRequired: failure == "chatgpt_sign_in");
            completed = $"Selection{action}" + (noChange ? "NoChange" : suggestion is null ? "PreviewRejected" : "PreviewReady");
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or HttpRequestException or
            InvalidDataException or System.Text.Json.JsonException or COMException or OperationCanceledException)
        {
            if (IsCurrent())
            {
                SetResult(null, "Couldn’t prepare a preview. Select the option again to retry.");
                active.Trace($"Selection{action}PreviewFailed{error.GetType().Name}");
            }
        }
        finally
        {
            if (ReferenceEquals(request, run))
            {
                request = null;
                LayoutCard();
                if (completed is not null)
                {
                    preview.Update();
                    active.Trace(completed);
                }
            }
        }

        bool IsCurrent() => ReferenceEquals(request, run) && ReferenceEquals(context, active) && active.Permitted();

        void ShowDraft(string text)
        {
            if (!Visible || more || !IsCurrent() || replacement is not null)
                return;
            bool first = !receivingText;
            receivingText = true;
            preview.Text = text.ReplaceLineEndings(Environment.NewLine);
            if (first)
            {
                preview.ShortcutsEnabled = false;
                status.Text = "Preview in progress…";
                LayoutCard();
                preview.Update();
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
        if (context is not { } active || replacement is not { } text || !active.Source.CanReplace(text) ||
            request is not null || applying || !active.Permitted())
            return;
        applying = true;
        LayoutCard();
        EditOutcome outcome = EditOutcome.Stale;
        try
        {
            if (await ConfirmSelection(active) && ReferenceEquals(active, context) && active.Permitted())
            {
                edit = active.Source.Replacement(text);
                var pending = edit;
                outcome = await pending.ApplyFromReviewAsync();
            }
            active.Trace($"Selection{selectedAction}{outcome}");
        }
        finally
        {
            applying = false;
            edit = null;
        }
        if (!ReferenceEquals(active, context))
            return;
        if (outcome == EditOutcome.Applied)
            Dismiss();
        else if (outcome == EditOutcome.Unavailable && active.Source.Snapshot.UsesComposerPaste)
            SetResult(text, "No paste was sent. Check the selection or use Copy.", model: previewModel.Text);
        else
            SetResult(null, outcome == EditOutcome.Unconfirmed
                ? "TypeOn couldn’t confirm the change. Check the draft."
                : "The selection changed. Select the text again.");
    }

    private void CopyPreview()
    {
        if (context is not { } active || !active.Permitted() || request is not null || applying || replacement is not { } text)
            return;
        try
        {
            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText(text);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
            Windows.ApplicationModel.DataTransfer.Clipboard.Flush();
            SetResult(text, "Copied.", model: previewModel.Text);
        }
        catch (COMException) { SetResult(text, "The clipboard is unavailable.", model: previewModel.Text); }
    }

    private void SetResult(string? text, string message, bool success = false, string? model = null, bool connectRequired = false)
    {
        replacement = text;
        receivingText = false;
        preview.ShortcutsEnabled = true;
        preview.Text = (text ?? "").ReplaceLineEndings(Environment.NewLine);
        status.Text = message;
        positive = success;
        previewModel.Text = model ?? "";
        previewModel.AccessibleName = model is null ? "" : $"Model used {model}";
        needsConnection = connectRequired;
        LayoutCard();
    }

    private CardButton Button(string label, Action invoke, Glyph glyph = Glyph.None)
    {
        var button = new CardButton(label, glyph);
        button.Click += (_, _) => invoke();
        buttons.Add(button);
        return button;
    }

    private void StopRequest()
    {
        var pending = request;
        request = null;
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
        selectionCheck++;
        if (Visible && anchor is { } previous)
            trace?.Invoke(expanded ? "SelectionCardHidden" : "SelectionArrowHidden", previous);
        dismissed = true;
        expanded = more = false;
        StopToneFeedback();
        pointerInsideCard = false;
        previewPress = null;
        restoringAt = 0;
        context = null;
        replacement = null;
        receivingText = false;
        preview.Clear();
        StopRequest();
        edit?.Revoke();
        watch?.Dispose();
        watch = null;
        Hide();
        timer.Stop();
    }

    private void UpdateVisibility()
    {
        if (anchor is not { } live || !(GetForegroundWindow() == live.Field.Window.Handle || CardHasFocus && expanded) ||
            context?.Permitted() == false)
        {
            Dismiss();
            return;
        }
        if (Visible)
        {
            if (GetAsyncKeyState(0x1b) != 0)
                CloseDropdown();
            if (trace is { } report && expanded && Visible)
            {
                bool inside = card.Contains(PointToClient(Cursor.Position));
                if (inside != pointerInsideCard)
                {
                    pointerInsideCard = inside;
                    report(inside ? "SelectionPointerEnteredCard" : "SelectionPointerLeftCard", live);
                }
            }
            return;
        }
        if (dismissed || Control.MouseButtons != MouseButtons.None ||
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
            StopRequest();
            StopToneFeedback();
            edit?.Revoke();
            watch?.Dispose();
            timer.Dispose();
            tabNames.Dispose();
        }
        base.Dispose(disposing);
        if (disposing)
        {
            foreach (var image in toneArtwork.Values)
                image.Dispose();
            toneArtwork.Clear();
            cardFont.Dispose();
            modelFont.Dispose();
        }
    }

    [DllImport("user32.dll", ExactSpelling = true)] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern nint GetAncestor(nint window, uint relation);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool SetWindowPos(nint window, nint insertAfter,
        int x, int y, int width, int height, uint flags);
}
