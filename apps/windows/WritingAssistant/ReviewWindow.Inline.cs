using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.System;
using WritingAssistant.Engine;
using WritingAssistant.Focus;
using static WritingAssistant.FloatingSurface;
using Forms = System.Windows.Forms;
using CreateParams = System.Windows.Forms.CreateParams;
using Message = System.Windows.Forms.Message;
using Screen = System.Windows.Forms.Screen;

namespace WritingAssistant;

internal sealed partial class ReviewWindow
{
    private readonly StackPanel inlineBody = new() { Padding = new Thickness(12), Spacing = 6 };
    private Border inlineSurface = null!;
    private readonly TextBlock inlineCategory = Identify(new TextBlock { Style = WorkspaceLayout.Style("EyebrowStyle") }, "InlineCategory");
    private readonly TextBlock inlineOriginal = Label("InlineOriginal");
    private readonly TextBlock inlineWording = new() { FontSize = 17, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        TextWrapping = TextWrapping.Wrap };
    private readonly Button inlineReplacement = ActionButton("InlineReplacement", "");
    private readonly Button inlineMove = ActionButton("InlineMove", "Move aside");
    private bool inlineAside;
    private Rectangle inlineField;
    private readonly Button inlineDictionary = ActionButton("InlineDictionary", "Add to personal dictionary");
    private long inlineMoveTime;
    private readonly Button inlineExplain = ActionButton("InlineExplain", "Explain this fix");
    private readonly TextBlock inlineExplanation = Label("InlineExplanation");
    private readonly TextBlock inlineStatus = Label("InlineStatus");
    private readonly ActionRow inlineAlternatives = new();
    private readonly Button inlineAccept = ActionButton("InlineAccept", "Accept", true);
    private readonly Button inlineDismiss = ActionButton("InlineDismiss", "Dismiss");
    private ActionRow inlineFooter = null!;
    private Button? inlineCopy;
    private readonly System.Windows.Forms.Timer pointerReviewTimer = new() { Interval = 40 };
    private readonly List<(Button Button, int Index)> inlineOptions = [];
    private Suggestion? inlineIssue;
    private Rectangle inlineAnchor;
    private Rectangle inlineWorkArea;
    private int inlineSelection;
    private int inlineDpi;
    private bool multilineInline;
    private bool inline;
    private bool pointerInline;
    private bool pointerDown;
    private long pointerOutsideSince;
    private nint inlineOwnerBeforeShow;
    private Action<nint, bool>? pointerWindow;
    private Func<bool>? pointerSwitchPending;
    private Action? cancelPointerSwitch;


    private void InitializeInlineControls()
    {
        inlineSurface = new Border { Style = WorkspaceLayout.Style("FloatingCard"),
            Child = WorkspaceLayout.Scroll(inlineBody), Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(inlineSurface, "Inline replacement options");
        surface.Root.Children.Add(inlineSurface);
        inlineOriginal.TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough;
        inlineReplacement.Content = inlineWording;
        inlineReplacement.HorizontalAlignment = HorizontalAlignment.Stretch;
        inlineReplacement.HorizontalContentAlignment = HorizontalAlignment.Left;
        inlineReplacement.Style = WorkspaceLayout.Style("ShellCurrentStyle");
        inlineReplacement.Padding = new Thickness(10, 7, 10, 7);
        inlineMove.Style = WorkspaceLayout.Style("ToolBackButtonStyle");
        inlineMove.Click += (_, _) =>
        {
            if (!inline || inlineIssue is null || accepting || targetChanged) return;
            inlineAside = !inlineAside;
            inlineMove.Content = inlineAside ? "Move back" : "Move aside";
            inlineMoveTime = Stopwatch.GetTimestamp();
            LayoutInline();
            Announce(inlineAside ? "Suggestion moved beside the text." : "Suggestion returned.");
        };
        inlineExplain.Style = WorkspaceLayout.Style("ToolBackButtonStyle");
        AutomationProperties.SetLiveSetting(inlineStatus, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        inlineFooter = WorkspaceLayout.Actions(inlineDismiss, inlineAccept);
        inlineFooter.HorizontalAlignment = HorizontalAlignment.Right;
        foreach (var item in new FrameworkElement[] { inlineCategory, inlineOriginal, inlineReplacement, inlineAlternatives,
            WorkspaceLayout.Actions(inlineExplain, inlineMove), inlineExplanation, inlineDictionary, inlineStatus, inlineFooter })
            inlineBody.Children.Add(item);
        foreach (var button in new[] { inlineReplacement, inlineExplain, inlineMove, inlineDictionary, inlineDismiss, inlineAccept })
            button.AllowFocusOnInteraction = false;
        inlineAccept.Click += (_, _) => ApplyInlineChoice(inlineSelection);
        inlineReplacement.Click += (_, _) => ApplyInlineChoice(inlineSelection);
        inlineDictionary.Click += (_, _) => AddToDictionary();
        inlineDismiss.Click += (_, _) => DismissReview();
        inlineExplain.Click += (_, _) =>
        {
            bool expand = inlineExplanation.Visibility != Visibility.Visible;
            inlineExplanation.Visibility = Display(expand);
            inlineDictionary.Visibility = Display(expand && inlineIssue is { } item && IsDictionarySuggestion(item));
            if (expand) Announce(inlineExplanation.Text);
            inlineExplain.Content = expand ? "Hide explanation" : "Explain this fix";
            LayoutInline();
            trace?.Invoke(expand ? "ReviewExplanationOpened" : "ReviewExplanationClosed");
        };
        pointerReviewTimer.Tick += (_, _) => CheckPointerReview();
    }

    private void PrepareInline(Suggestion issue, Rectangle anchor, bool mouse)
    {
        bool alreadyInline = inline;
        inline = true;
        pointerInline = mouse;
        if (!alreadyInline)
        {
            Text = "TypeOn";
            UpdateStyles();
            if (pointerInline)
                inlineOwnerBeforeShow = GetWindow(Handle, 4);
        }
        ReviewSurface.Visibility = Visibility.Collapsed;
        SetInlineSuggestion(issue, anchor);
    }

    public bool TryRetargetParagraphPointer(FocusedParagraph next, Action prepare)
    {
        if (!open || !Visible || !pointerInline || document is not null || accepting || targetChanged ||
            !MainWindow.SameReviewedField(snapshot, next) || snapshot.Text != next.Text)
            return false;

        UpdatePaintedCard(() =>
        {
            open = false;
            edit?.Revoke();
            watch?.Dispose();
            watch = null;
            prepare();
            pointerDown = false; // The click that chose this suggestion has finished.
        });
        return true;
    }

    public void CloseChangedParagraph(FocusedParagraph expected)
    {
        // A native Accept can publish the corrected text before it reports completion.
        if (!accepting)
            CloseCard(restoreEditor: false, expected);
    }

    public bool TryRetargetNotepadPointer(NotepadDocument source, UnderlineSpan mark, Rectangle anchor)
    {
        if (!open || !pointerInline || targetChanged || !currentRequest() || document?.Source?.Matches(source) != true)
            return false;
        // A hover captured outside the card can finish after the pointer enters it.
        if (accepting || Visible && Bounds.Contains(Forms.Cursor.Position))
            return true;
        if (!NativeEditHost.IsActive(snapshot))
            return false;

        var issue = suggestions.FirstOrDefault(item => item.Start == mark.Start && item.End == mark.End &&
            item.Original == mark.Original && item.Category == mark.Category);
        if (issue is null)
            return false;

        UpdatePaintedCard(() =>
        {
            ShowReplacement(issue, 0);
            SetInlineSuggestion(issue, anchor);
        });
        trace?.Invoke("ReviewPointerRetargeted");
        return true;
    }

    private void UpdatePaintedCard(Action update)
    {
        // WinUI commits all changes from this dispatcher turn in one frame.
        update();
        // Retargeting can change the width, height and number of alternatives.
        // Finish arranging them before exposing the card at its new bounds.
        if (inlineSurface.IsLoaded) inlineSurface.UpdateLayout();
        SetWindowPos(Handle, -1, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0008 | 0x0010 | 0x0200);
    }

    private void SetInlineSuggestion(Suggestion issue, Rectangle anchor)
    {
        ClearInlineCopy();
        inlineIssue = issue;
        inlineAnchor = anchor;
        inlineAside = false;
        inlineMoveTime = 0;
        inlineMove.Content = "Move aside";
        var display = Screen.FromRectangle(anchor);
        inlineWorkArea = display.WorkingArea;
        inlineDpi = DisplayDpi(display, snapshot.Field.Window.Handle);
        ClearInlineAlternatives();
        inlineSurface.Visibility = Visibility.Visible;
        ((ScrollViewer)inlineSurface.Child).ChangeView(null, 0, null, true);
        inlineStatus.Text = ReviewStatus.Text;
        inlineStatus.Visibility = Display(inlineStatus.Text.Length > 0);
        inlineExplanation.Visibility = Visibility.Collapsed;
        inlineExplain.Content = "Explain this fix";
        inlineExplain.Visibility = Display(!string.IsNullOrWhiteSpace(issue.Explanation));
        inlineDictionary.Visibility = Visibility.Collapsed;
        inlineDictionary.IsEnabled = true;
        inlineExplanation.Text = issue.Category == "spelling" && !IsDictionarySuggestion(issue)
            ? "Check the spelling and choose the word that fits this sentence." : issue.Explanation;
        inlineCategory.Text = CategoryLabel.Text;
        inlineOriginal.Text = issue.Original;
        multilineInline = new UnderlineSpan(issue.Start, issue.End, issue.Original, issue.Category).IsWritingSuggestion ||
            issue.Original.Length > 40 || issue.Replacements.Any(replacement => replacement.Length > 40);
        inlineDismiss.Content = pointerInline ? "Dismiss" : "Dismiss   Esc";
        EnableInlineChoices(true);
        for (int index = 1; index < issue.Replacements.Length; index++)
        {
            int replacementIndex = index;
            string replacement = issue.Replacements[index];
            var option = ActionButton($"InlineOption{index + 1}", replacement);
            option.Content = new TextBlock { Text = replacement, TextWrapping = TextWrapping.Wrap };
            option.AllowFocusOnInteraction = false;
            AutomationProperties.SetName(option, InlineChoiceName(replacement));
            option.Click += (sender, _) =>
            {
                // A queued invocation from an old card must never apply the
                // same numbered replacement on a different underline.
                if (inlineOptions.Any(item => ReferenceEquals(item.Button, sender)))
                    ApplyInlineChoice(replacementIndex);
            };
            inlineOptions.Add((option, index));
            inlineAlternatives.Children.Add(option);
        }
        inlineAlternatives.Visibility = Display(inlineOptions.Count > 0);
        SelectInlineChoice(0);
        LayoutInline();
    }

    private int InlineScale(int dip) => (dip * inlineDpi + 48) / 96;

    private void LayoutInline()
    {
        if (!inline || inlineIssue is null && inlineCopy is null) return;
        int width = Math.Min(inlineWorkArea.Width, InlineScale(multilineInline ? 390 : 320));
        int gap = InlineScale(5);
        var avoid = Rectangle.Union(inlineAnchor, inlineField);
        int right = inlineWorkArea.Right - avoid.Right - gap;
        int left = avoid.Left - gap - inlineWorkArea.Left;
        int roomAbove = avoid.Top - gap - inlineWorkArea.Top;
        int roomBelow = inlineWorkArea.Bottom - avoid.Bottom - gap;
        bool sideFits = Math.Max(left, right) >= width;
        bool canMove = sideFits || Math.Max(roomAbove, roomBelow) >= InlineScale(150);
        inlineMove.Visibility = Display(canMove);
        double scale = inlineDpi / 96d;
        inlineBody.Measure(new Windows.Foundation.Size(Math.Max(1, width / scale - 8), double.PositiveInfinity));
        int height = Math.Min(InlineScale(450), (int)Math.Ceiling((inlineBody.DesiredSize.Height + 6) * scale));
        if (inlineAside && canMove)
        {
            if (!sideFits)
            {
                bool down = roomBelow >= roomAbove;
                height = Math.Min(height, down ? roomBelow : roomAbove);
                Bounds = new(Math.Clamp(inlineAnchor.Left, inlineWorkArea.Left, inlineWorkArea.Right - width),
                    down ? avoid.Bottom + gap : avoid.Top - gap - height, width, height);
                return;
            }
            int side = right >= left ? avoid.Right + gap : avoid.Left - gap - width;
            height = Math.Clamp(height, 1, inlineWorkArea.Height);
            int top = Math.Clamp(inlineAnchor.Top, inlineWorkArea.Top, inlineWorkArea.Bottom - height);
            Bounds = new(side, top, width, height);
            return;
        }
        int below = Math.Max(0, inlineWorkArea.Bottom - inlineAnchor.Bottom - gap);
        int above = Math.Max(0, inlineAnchor.Top - gap - inlineWorkArea.Top);
        // Prefer the space above the line so a short form's next field
        // remains available. Keep the card adjacent for pointer handoff.
        bool placeBelow = height > above && below > above;
        height = Math.Min(height, placeBelow ? below : above);
        int x = Math.Clamp(inlineAnchor.Left - InlineScale(20), inlineWorkArea.Left, inlineWorkArea.Right - width);
        int y = placeBelow ? inlineAnchor.Bottom + gap : inlineAnchor.Top - gap - height;
        Bounds = new(x, y, width, Math.Max(1, height));
    }

    private void SelectInlineChoice(int index)
    {
        if (inlineIssue is not { } issue) return;
        inlineSelection = index;
        string replacement = issue.Replacements[index];
        bool copy = InlineCopyOnly(issue, replacement);
        inlineAccept.Content = copy ? "Copy" : snapshot.UsesComposerPaste ? "Copy and replace" : pointerInline ? "Accept" : "Accept   ↵";
        AutomationProperties.SetName(inlineAccept, copy ? "Copy replacement" : snapshot.UsesComposerPaste ? "Copy and replace" : "Accept replacement");
        inlineWording.Text = replacement;
        AutomationProperties.SetName(inlineReplacement, InlineChoiceName(replacement));
        foreach (var (option, position) in inlineOptions)
            option.Style = index == position ? WorkspaceLayout.Style("ShellCurrentStyle") : null;
    }

    private bool InlineCopyOnly(Suggestion issue, string replacement) => watch is null ||
        ReviewEdit.NeedsCopy(snapshot, issue.Start, issue.End, replacement);

    private string InlineChoiceName(string replacement) => inlineIssue is not { } issue || InlineCopyOnly(issue, replacement)
        ? $"Copy {replacement}" :
        snapshot.UsesComposerPaste ? $"Copy and replace with {replacement}" : $"Replace with {replacement}";

    private void ApplyInlineChoice(int index)
    {
        if (!open || accepting || targetChanged || !currentRequest() || inlineIssue is not { } issue)
            return;
        // The user chose the replacement on screen. Discard any hover that is still being resolved.
        cancelPointerSwitch?.Invoke();
        SelectInlineChoice(index);
        ShowReplacement(issue, index);
        AcceptReview();
    }

    private bool ProcessInlineKey(VirtualKey key)
    {
        if (!inline || inlineIssue is not { } issue || key is not (VirtualKey.Up or VirtualKey.Down or VirtualKey.Enter))
            return false;
        if (accepting || targetChanged || !currentRequest())
            return true;

        if (key == VirtualKey.Enter)
        {
            if (inlineDictionary.FocusState != Microsoft.UI.Xaml.FocusState.Unfocused ||
                inlineMove.FocusState != Microsoft.UI.Xaml.FocusState.Unfocused || inlineDismiss.FocusState != Microsoft.UI.Xaml.FocusState.Unfocused || inlineExplain.FocusState != Microsoft.UI.Xaml.FocusState.Unfocused ||
                inlineOptions.Any(item => item.Button.FocusState != Microsoft.UI.Xaml.FocusState.Unfocused))
                return false;
            ApplyInlineChoice(inlineSelection);
        }
        else
        {
            int step = key == VirtualKey.Down ? 1 : -1;
            int count = issue.Replacements.Length;
            SelectInlineChoice((inlineSelection + step + count) % count);
            if (multilineInline)
                LayoutInline();
            FloatingSurface.Focus(inlineAccept);
        }
        return true;
    }

    protected override void WndProc(ref Message message)
    {
        if ((pointerInline || popupNeedsActivation) && message.Msg == 0x0021) // WM_MOUSEACTIVATE
        {
            message.Result = 3; // MA_NOACTIVATE, deliver the click to the button
            return;
        }
        if ((pointerInline || popupNeedsActivation) && message.Msg == 0x0046 && message.LParam != 0) // WM_WINDOWPOSCHANGING
        {
            var position = Marshal.PtrToStructure<WindowPosition>(message.LParam);
            position.Flags |= 0x0010 | 0x0200; // SWP_NOACTIVATE | SWP_NOOWNERZORDER
            Marshal.StructureToPtr(position, message.LParam, fDeleteOld: false);
        }
        base.WndProc(ref message);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            if (pointerInline)
                parameters.ExStyle |= 0x08000080; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
            return parameters;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPosition
    {
        public nint Window, InsertAfter;
        public int X, Y, Width, Height;
        public uint Flags;
    }

    private void StartPointerReview()
    {
        pointerDown = (Forms.Control.MouseButtons & Forms.MouseButtons.Left) != 0;
        pointerOutsideSince = 0;
        pointerReviewTimer.Start();
        trace?.Invoke("ReviewPointerOpened");
    }

    private void TracePointerForeground(string stage)
    {
        if (trace is not { } report)
            return;
        nint active = GetForegroundWindow();
        string location = active == snapshot.Field.Window.Handle ? "Editor" : active == Handle ? "Card" : "Other";
        report($"ReviewPointer{stage}{location}");
    }

    private void CheckPointerReview()
    {
        if (accepting)
            return;
        bool pressed = (Forms.Control.MouseButtons & Forms.MouseButtons.Left) != 0;
        bool switching = pointerSwitchPending?.Invoke() == true;
        if (targetChanged || (!switching &&
            (!currentRequest() || (!NativeEditHost.IsActive(snapshot) && !NativeEditHost.IsReviewForeground(Handle)) ||
            (pressed && !pointerDown && !Bounds.Contains(Forms.Cursor.Position)))))
        {
            CloseCard(restoreEditor: false);
            return;
        }
        if (!switching)
        {
            pointerDown = pressed;
            Point cursor = Forms.Cursor.Position;
            // Give the pointer time to cross the gap between the marked text and the card.
            // Allow travel after a move, without relaxing outside-click or stale-target checks.
            if (inlineMoveTime != 0 && Stopwatch.GetElapsedTime(inlineMoveTime) < TimeSpan.FromSeconds(2))
                pointerOutsideSince = 0;
            else if (Bounds.Contains(cursor) || Rectangle.Inflate(inlineAnchor, InlineScale(8), InlineScale(8)).Contains(cursor))
                pointerOutsideSince = 0;
            else if (pointerOutsideSince == 0)
                pointerOutsideSince = Stopwatch.GetTimestamp();
            else if (Stopwatch.GetElapsedTime(pointerOutsideSince) >= TimeSpan.FromMilliseconds(400))
                CloseCard(restoreEditor: false);
        }
    }

    private void UpdateInlineStatus()
    {
        string status = inline ? ReviewStatus.Text : "";
        if (inlineStatus.Text == status)
            return;
        inlineStatus.Text = status;
        inlineStatus.Visibility = Display(status.Length > 0);
        if (inline && open)
            LayoutInline();
    }

    private void EnableInlineChoices(bool enabled)
    {
        if (inlineCopy is not null) inlineCopy.IsEnabled = enabled;
        inlineDictionary.IsEnabled = inlineAccept.IsEnabled = inlineReplacement.IsEnabled = inlineExplain.IsEnabled = inlineMove.IsEnabled = inlineDismiss.IsEnabled = enabled;
        foreach (var (option, _) in inlineOptions)
            option.IsEnabled = enabled;
    }

    private void ClearInlineCopy()
    {
        if (inlineCopy is null) return;
        inlineFooter.Children.Remove(inlineCopy);
        inlineCopy = null;
        inlineAccept.Visibility = Visibility.Visible;
    }

    private void OfferInlineCopy(string replacement, bool requiresGuide)
    {
        // A separate button prevents a queued Accept click from becoming Copy.
        var button = ActionButton("InlineCopyInstead", "Copy instead", true);
        inlineCopy = button;
        inlineAccept.Visibility = Visibility.Collapsed;
        button.AllowFocusOnInteraction = false;
        AutomationProperties.SetHelpText(button, "Replace clipboard contents with the chosen suggestion. The editor stays unchanged.");
        inlineFooter.Children.Add(button);
        button.Click += async (_, _) =>
        {
            if (!open || accepting || targetChanged || inlineCopy != button || !currentRequest()) return;
            cancelPointerSwitch?.Invoke();
            if (requiresGuide)
            {
                accepting = true;
                button.IsEnabled = false;
                bool allowed = verifyGuide is { } verify && await verify();
                if (!open || inlineCopy != button) return;
                accepting = false;
                if (!allowed || targetChanged || !currentRequest())
                {
                    MarkTargetChanged();
                    return;
                }
                button.IsEnabled = true;
            }
            if (!WritingClipboard.TryCopy(replacement, privateContent: true))
            {
                ReviewStatus.Text = "Could not copy. Try again when the clipboard is available.";
                return;
            }
            trace?.Invoke("ReviewCopied");
            Announce("Suggestion copied.");
            CloseCard(restoreEditor: true);
        };
    }

    private void ClearInline()
    {
        if (!inline)
            return;
        pointerReviewTimer.Stop();
        ClearInlineCopy();
        if (pointerInline)
        {
            pointerWindow?.Invoke(Handle, false);
            SetWindowLongPtr(Handle, -8, inlineOwnerBeforeShow); // GWLP_HWNDPARENT
            TopMost = true;
        }
        pointerWindow = null;
        pointerSwitchPending = null;
        cancelPointerSwitch = null;
        pointerInline = inline = false;
        inlineIssue = null;
        inlineSurface.Visibility = Visibility.Collapsed;
        ClearInlineAlternatives();
        var region = Region;
        Region = null;
        region?.Dispose();
        UpdateInlineStatus();
        Text = document is null ? "TypeOn Review" : "TypeOn Document Review";
        UpdateStyles();
        ReviewSurface.Visibility = Visibility.Visible;
    }

    private void ClearInlineAlternatives()
    {
        inlineAlternatives.Children.Clear();
        inlineOptions.Clear();
    }

    public bool TryReturnFromInline(FocusedParagraph expected)
    {
        if (!inline || !open || accepting || !ReferenceEquals(snapshot, expected) ||
            !(pointerInline && NativeEditHost.IsActive(snapshot)) && !NativeEditHost.TryRestore(snapshot, Handle))
            return false;

        trace?.Invoke("ReviewFocusRestored");
        CloseCard(restoreEditor: false);
        return true;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();


    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint GetWindow(nint window, uint command);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint window, int index, nint value);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool ShowWindow(nint window, int command);
}
