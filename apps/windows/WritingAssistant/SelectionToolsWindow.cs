using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using TypeOn.Inference;
using WritingAssistant.Engine;
using WritingAssistant.Focus;

namespace WritingAssistant;

internal enum SelectionAction { Improve, Rephrase, Translate, Proofread, Shorten, Tone }

internal sealed record SelectionPreviewContext(RewriteSelection Source, bool UsesChatGpt, Func<bool> Permitted,
    Func<SelectionAction, WritingRequest, Action<string>?, CancellationToken, Task<WritingPreview>> Generate, Action<string> Trace);

internal sealed partial class SelectionToolsWindow : Form
{
    private readonly Func<WritingSelectionAnchor, SelectionPreviewContext?> capture;
    private readonly Action<string, WritingSelectionAnchor>? trace;
    private readonly bool taskbarForQa;
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 40 };
    private readonly Panel surface = new();
    private readonly Panel actions = new();
    private readonly Panel extras = new();
    private readonly Panel footer = new();
    private readonly List<CardButton> buttons = [];
    private readonly Dictionary<SelectionAction, CardButton> actionButtons = new();
    private readonly CardButton launcher;
    private readonly CardButton moreButton;
    private readonly CardButton close;
    private readonly CardButton generate;
    private readonly CardButton accept;
    private readonly CardButton copy;
    private readonly CardButton cancel;
    private readonly SuccessLabel status = new() { AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Font cardFont = new("Segoe UI", 10);
    private readonly TextBox preview = new() { Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None,
        AccessibleName = "Suggested text" };
    private readonly ComboBox language = new() { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Translate into" };
    private WritingSelectionAnchor? anchor;
    private SelectionPreviewContext? context;
    private CancellationTokenSource? request;
    private ReviewEdit? edit;
    private IDisposable? watch;
    private SelectionAction selectedAction;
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
    private string? replacement;

    internal SelectionToolsWindow(Func<WritingSelectionAnchor, SelectionPreviewContext?> capture, bool taskbarForQa,
        Action<string, WritingSelectionAnchor>? trace = null)
    {
        this.capture = capture;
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
            context?.Trace(more ? "SelectionMoreOpened" : "SelectionMoreClosed");
            LayoutCard();
        });
        close = Button("", CloseDropdown, Glyph.Close);
        close.AccessibleName = "Close writing tools";
        Controls.Add(surface);
        Controls.Add(launcher);
        surface.Controls.AddRange([actions, extras, language, status, preview, footer, headerRule, footerRule]);
        actions.Controls.AddRange([
            ActionButton("Improve", SelectionAction.Improve),
            ActionButton("Rephrase", SelectionAction.Rephrase),
            ActionButton("Translate", SelectionAction.Translate),
            moreButton, close, closeRule,
        ]);
        extras.Controls.AddRange([
            ActionButton("Proofread", SelectionAction.Proofread, Glyph.Check),
            ActionButton("Shorten", SelectionAction.Shorten, Glyph.Shorten),
            ActionButton("Adjust tone", SelectionAction.Tone, Glyph.Tone),
        ]);
        language.Items.AddRange(WritingLanguages.Translation.Select(entry => entry.Label).ToArray());
        language.SelectedIndexChanged += (_, _) =>
        {
            if (selectedAction != SelectionAction.Translate || context is null || applying)
                return;
            StopRequest();
            context.Trace("SelectionLanguageSelected");
            SetResult(null, "Choose Translate to preview this language.");
        };
        generate = Button("Generate", async () =>
        {
            context?.Trace($"Selection{selectedAction}GenerateClicked");
            await GeneratePreview();
        });
        accept = Button("Accept", async () => await AcceptPreview());
        copy = Button("Copy", CopyPreview, Glyph.Copy);
        cancel = Button("Cancel", () =>
        {
            StopRequest();
            SetResult(null, "Request cancelled.");
        });
        footer.Controls.AddRange([generate, accept, copy, cancel]);
        timer.Tick += (_, _) => UpdateVisibility();
        KeyDown += (_, args) =>
        {
            if (args.KeyCode != Keys.Escape || applying)
                return;
            args.Handled = args.SuppressKeyPress = true;
            CloseDropdown();
        };

        CardButton ActionButton(string label, SelectionAction action, Glyph glyph = Glyph.None)
        {
            var button = Button(label, async () =>
            {
                if (applying)
                    return;
                StopRequest();
                more = false;
                selectedAction = action;
                context?.Trace($"Selection{action}Selected");
                SetResult(null, action == SelectionAction.Translate ? "Choose a target language." : ConsentMessage);
                if (action != SelectionAction.Translate)
                    await GeneratePreview();
            }, glyph);
            actionButtons.Add(action, button);
            return button;
        }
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
    private string ConsentMessage => context?.UsesChatGpt == true
        ? "Generate uses ChatGPT for the selection." : "Generate previews a change to the selection.";
    private bool StreamingAction => context?.UsesChatGpt == true &&
        selectedAction is SelectionAction.Improve or SelectionAction.Rephrase or SelectionAction.Translate;

    internal void UpdateAnchor(WritingSelectionAnchor? next)
    {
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

        Dismiss();
        anchor = next;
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
        actionButtons[SelectionAction.Improve].Focus();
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
        if (context is { } active)
        {
            watch = active.Source.Watch(() =>
            {
                if (!applying && ReferenceEquals(context, active))
                    Dismiss();
            });
        }
        selectedAction = SelectionAction.Improve;
        SetResult(null, context is null ? "Select editable text to use writing tools." : ConsentMessage);
        trace?.Invoke("SelectionCardVisible", current);
        return context is not null;
    }

    private async Task GeneratePreview()
    {
        if (context is not { } active || !active.Permitted() || applying ||
            selectedAction == SelectionAction.Translate && language.SelectedIndex < 0)
            return;
        StopRequest();
        using var run = new CancellationTokenSource();
        request = run;
        var action = selectedAction;
        var style = action switch
        {
            SelectionAction.Rephrase => RewriteStyle.Rephrase,
            SelectionAction.Proofread => RewriteStyle.Proofread,
            SelectionAction.Shorten => RewriteStyle.Shorter,
            SelectionAction.Tone => RewriteStyle.Friendly,
            _ => RewriteStyle.Improve,
        };
        string? target = action == SelectionAction.Translate ? WritingLanguages.Translation[language.SelectedIndex].Tag : null;
        IProgress<string>? progress = StreamingAction ? new Progress<string>(ShowDraft) : null;
        string? completed = null;
        SetResult(null, active.UsesChatGpt ? "Waiting for ChatGPT…" : "Preparing suggestion…");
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
            var result = await active.Generate(action, new(style, null, null, target, ""),
                progress is null ? null : progress.Report, run.Token);
            if (!IsCurrent())
                return;
            string? suggestion = result.WholeSelection ??
                (result.Paragraphs is { Length: 1 } single ? single[0].Alternatives.FirstOrDefault() : null);
            string? failure = result.Failure ?? result.Paragraphs.FirstOrDefault(part => part.Failure is not null &&
                part.Failure is not ("no_improvement" or "no_corrections"))?.Failure;
            bool noChange = suggestion is null && failure is null && result.Paragraphs.Length > 0 &&
                result.Paragraphs.All(part => part.Failure is "no_improvement" or "no_corrections");
            string message = noChange ? "This selection already reads well." :
                suggestion is not null ? "Suggested text" : RewriteWindow.Explain(failure ?? "invalid_response");
            SetResult(suggestion, message, noChange);
            completed = $"Selection{action}" + (noChange ? "NoChange" : suggestion is null ? "PreviewRejected" : "PreviewReady");
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or HttpRequestException or
            InvalidDataException or System.Text.Json.JsonException or COMException or OperationCanceledException)
        {
            if (IsCurrent())
            {
                SetResult(null, "Couldn’t prepare a preview. Try again.");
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
        if (context is not { Source.CanApply: true } active || replacement is not { } text ||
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
                outcome = await Task.Run(pending.Apply);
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
            SetResult(text, "Copied.");
        }
        catch (COMException) { SetResult(text, "The clipboard is unavailable."); }
    }

    private void SetResult(string? text, string message, bool success = false)
    {
        replacement = text;
        receivingText = false;
        preview.ShortcutsEnabled = true;
        preview.Text = (text ?? "").ReplaceLineEndings(Environment.NewLine);
        status.Text = message;
        positive = success;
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
        if (Visible && anchor is { } previous)
            trace?.Invoke(expanded ? "SelectionCardHidden" : "SelectionArrowHidden", previous);
        dismissed = true;
        expanded = more = false;
        pointerInsideCard = false;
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
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            StopRequest();
            edit?.Revoke();
            watch?.Dispose();
            timer.Dispose();
        }
        base.Dispose(disposing);
        if (disposing)
            cardFont.Dispose();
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
