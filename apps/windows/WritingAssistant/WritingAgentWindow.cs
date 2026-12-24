using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using WritingAssistant.Engine;
using Windows.Graphics;

namespace WritingAssistant;

internal sealed record WorkspaceVoice(
    Func<string, ulong, bool, CancellationToken, Task<ParagraphRewriteResult>> Preview,
    Func<TypeOn.Inference.VoiceSelection, CancellationToken, Task<bool>> IsCurrent);

internal sealed class WritingAgentWindow : LauncherToolWindow
{
    private readonly WritingAgent agent;
    private readonly Func<bool> canUse;
    private readonly WorkspaceVoice? voice;
    private readonly StackPanel page = WorkspaceLayout.ToolPage();
    private readonly RichEditBox editor = new() { MinHeight = 145, MaxHeight = 205 };
    private readonly ComboBox options = new();
    private readonly ComboBox alternatives = new() { Header = "Proposed wording", Visibility = Visibility.Collapsed };
    private readonly TextBlock scope = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock hint = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock feedback = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button previous = new() { Content = "Previous" };
    private readonly Button next = new() { Content = "Next" };
    private readonly Button preview = new() { Content = "Preview" };
    private readonly Button accept = new() { Content = "Accept", IsEnabled = false };
    private readonly Button dismiss = new() { Content = "Dismiss", IsEnabled = false };
    private readonly Button undo = new() { Content = "Undo", IsEnabled = false };
    private readonly TextBox original = ReadOnlyText("Original passage");
    private readonly TextBox proposed = ReadOnlyText("Suggested passage");
    private AgentReview? review;
    private TypeOn.Inference.VoiceSelection? reviewedVoice;
    private CancellationTokenSource? pending;
    private long revision;
    private AgentPassage[]? passages;
    private AgentPassage? activePassage;
    private bool closed;

    internal static string Label(WritingAgent agent) => agent switch
    {
        WritingAgent.Humanizer => "Humanizer",
        WritingAgent.Paraphraser => "Paraphraser",
        WritingAgent.ReaderReactions => "Reader Reactions",
        WritingAgent.Resume => "Résumé assistance",
        _ => throw new ArgumentOutOfRangeException(nameof(agent)),
    };

    public WritingAgentWindow(WritingAgent agent, Func<bool> canUse, WorkspaceVoice? voice)
    {
        this.agent = agent;
        this.canUse = canUse;
        this.voice = voice;
        Title = $"TypeOn {Label(agent)}";
        string caption = agent == WritingAgent.Resume ? "Supplied résumé facts" : "Draft";
        editor.Header = caption;
        editor.PlaceholderText = agent == WritingAgent.Resume ? "Enter the facts for a section" : "Type or paste your draft";
        AutomationProperties.SetName(editor, caption);
        AutomationProperties.SetLiveSetting(feedback, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(scope, AutomationLiveSetting.Polite);
        options.Header = agent switch
        {
            WritingAgent.Resume => "Section type",
            WritingAgent.ReaderReactions => "Audience",
            _ => "Style",
        };
        string[] choices = agent switch
        {
            WritingAgent.Humanizer => ["Conversational", "Plain"],
            WritingAgent.Paraphraser => ["Concise", "Formal"],
            WritingAgent.ReaderReactions => ["Teammate", "Manager", "Customer"],
            _ => ["Experience", "Education", "Certification"],
        };
        options.ItemsSource = voice is not null && (agent is WritingAgent.Humanizer or WritingAgent.Paraphraser)
            ? choices.Concat(["Saved message voice", "Saved document voice"]).ToArray()
            : choices;
        options.SelectedIndex = 0;
        Content = WorkspaceLayout.Scroll(page);
        page.Children.Add(WorkspaceLayout.Heading(Label(agent)));
        preview.Style = WorkspaceLayout.Style("PagePrimaryButtonStyle");
        page.Children.Add(WorkspaceLayout.Card(null, options, hint, editor, WorkspaceLayout.Actions(previous, scope, next),
            WorkspaceLayout.Actions(preview, accept, dismiss, undo), feedback, original, alternatives, proposed));

        page.Loaded += (_, _) =>
        {
            UpdateHint();
            UpdateScope();
            // A hosted agent shares the desk's size and focus lifecycle.
            if (LauncherHost != 0) return;
            var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
            double scale = page.XamlRoot.RasterizationScale;
            int width = Math.Min((int)(690 * scale), work.Width);
            int height = Math.Min((int)(760 * scale), work.Height);
            AppWindow.MoveAndResize(new RectInt32(work.X + (work.Width - width) / 2, work.Y + (work.Height - height) / 2,
                width, height));
            WorkspaceLayout.FocusAfterLayout(editor, () => !closed && LauncherHost == 0);
        };
        editor.TextChanged += (_, _) =>
        {
            passages = null;
            Invalidate();
            if (page.XamlRoot is not null) UpdateScope();
        };
        editor.SelectionChanged += (_, _) =>
        {
            if (!closed && page.IsLoaded) UpdateScope();
        };
        options.SelectionChanged += (_, _) =>
        {
            Invalidate();
            UpdateHint();
        };
        previous.Click += (_, _) => Move(-1);
        next.Click += (_, _) => Move(1);
        preview.Click += async (_, _) => await Preview();
        accept.Click += async (_, _) => await Accept();
        dismiss.Click += (_, _) =>
        {
            Invalidate();
            feedback.Text = "Review dismissed.";
        };
        undo.Click += (_, _) =>
        {
            if (!canUse() || !editor.Document.CanUndo())
                return;
            editor.Document.Undo();
            editor.Focus(FocusState.Programmatic);
            feedback.Text = "Last edit undone.";
        };
        alternatives.SelectionChanged += (_, _) =>
        {
            if (review is { } current && alternatives.SelectedItem is string replacement)
            {
                review = current with { Replacement = replacement };
                proposed.Text = replacement;
            }
        };
        Closed += (_, _) =>
        {
            closed = true;
            pending?.Cancel();
        };
    }

    internal override void FocusHostedTool() =>
        WorkspaceLayout.FocusAfterLayout(editor, () => !closed && LauncherHost != 0 && canUse());

    private static TextBox ReadOnlyText(string header) => new()
    {
        Header = header, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true,
        Visibility = Visibility.Collapsed, MaxHeight = 110,
    };

    private bool UsesSavedVoice => voice is not null && (agent is WritingAgent.Humanizer or WritingAgent.Paraphraser) &&
        options.SelectedIndex >= 2;

    private void UpdateHint()
    {
        hint.Text = agent switch
        {
            WritingAgent.Resume => (ResumeSection)options.SelectedIndex switch
            {
                ResumeSection.Experience => "Put Role, Employer, Dates and Achievement on separate labeled lines. Separate entries with a blank line.",
                ResumeSection.Education => "Put Degree, Institution and Dates on separate labeled lines. Separate entries with a blank line.",
                _ => "Put Credential, Issuer and Date on separate labeled lines. Separate entries with a blank line.",
            } + " Example: Dates: 2020–2024.",
            WritingAgent.ReaderReactions => "Simulate how the selected audience might read the current paragraph.",
            _ => UsesSavedVoice ? "Preview sends only the current paragraph to your connected rewrite service."
                : "Preview wording changes for the current paragraph on this device.",
        };
    }

    private string Draft()
    {
        editor.Document.GetText(TextGetOptions.None, out string text);
        // RichEdit maintains one final paragraph mark outside the user's editable text.
        return text.EndsWith('\r') ? text[..^1] : text;
    }

    private AgentPassage? UpdateScope()
    {
        var ranges = passages ??= WorkspaceWritingAgents.Passages(Draft(), agent);
        var selection = editor.Document.Selection;
        int start = selection.StartPosition, end = selection.EndPosition;
        // RichEdit and AgentPassage both use UTF-16 offsets. A blank line or
        // multi-passage selection must not silently preview a previous passage.
        int index = Array.FindIndex(ranges, item => start >= item.Start && end <= item.End);
        AgentPassage? current = index < 0 ? null : ranges[index];
        if (activePassage != current)
        {
            activePassage = current;
            Invalidate();
        }
        previous.IsEnabled = ranges.Length > 0 && ranges[0].End < start;
        next.IsEnabled = ranges.Length > 0 && ranges[^1].Start > end;
        preview.IsEnabled = pending is null && current is not null;
        undo.IsEnabled = editor.Document.CanUndo();
        string unit = agent == WritingAgent.Resume ? "Entry" : "Paragraph";
        scope.Text = ranges.Length == 0 ? $"No {unit.ToLowerInvariant()}" :
            index < 0 ? $"Select one {unit.ToLowerInvariant()} to preview." : $"{unit} {index + 1} of {ranges.Length}";
        return current;
    }

    private void Move(int step)
    {
        var ranges = passages ??= WorkspaceWritingAgents.Passages(Draft(), agent);
        var selection = editor.Document.Selection;
        int start = selection.StartPosition, end = selection.EndPosition;
        int index = step < 0 ? Array.FindLastIndex(ranges, item => item.End < start)
            : Array.FindIndex(ranges, item => item.Start > end);
        if (index < 0) return;
        selection.SetRange(ranges[index].Start, ranges[index].End);
        UpdateScope();
    }

    private void Invalidate()
    {
        revision++;
        // Release the controls immediately. A provider may ignore cancellation
        // and finish after the next paragraph has started another request.
        var cancelled = pending;
        pending = null;
        ClearReview();
        feedback.Text = "";
        if (cancelled is not null)
        {
            alternatives.IsEnabled = true;
            preview.IsEnabled = activePassage is not null;
            cancelled.Cancel();
        }
    }

    private void ClearReview()
    {
        review = null;
        reviewedVoice = null;
        accept.IsEnabled = false;
        dismiss.IsEnabled = false;
        original.Visibility = Visibility.Collapsed;
        proposed.Visibility = Visibility.Collapsed;
        alternatives.Visibility = Visibility.Collapsed;
        alternatives.ItemsSource = null;
    }

    private async Task Preview()
    {
        if (!canUse() || pending is not null || UpdateScope() is not { } range)
            return;
        ClearReview();
        string draft = Draft();
        if (!UsesSavedVoice || range.Length > WorkspaceWritingAgents.PassageLimit)
        {
            ShowReview(WorkspaceWritingAgents.Review(agent, draft, range, revision, options.SelectedIndex));
            return;
        }

        long requested = revision;
        string source = draft.Substring(range.Start, range.Length);
        using var run = new CancellationTokenSource();
        pending = run;
        preview.IsEnabled = false;
        feedback.Text = "Preparing saved voice preview…";
        try
        {
            var result = await voice!.Preview(source, (ulong)requested, options.SelectedIndex == 2, run.Token);
            if (closed || run.IsCancellationRequested || !canUse() || requested != revision)
                return;
            if (result.Voice is not { } selected || result.Alternatives.Length == 0)
            {
                feedback.Text = result.Failure switch
                {
                    "voice_missing" => "Set up a saved voice in TypeOn first.",
                    "sensitive_passage" => "This passage is protected by your work policy.",
                    "details_changed" => "The rewrite changed details in the original passage.",
                    _ => "Saved voice preview is unavailable. Choose a local style to continue.",
                };
                return;
            }
            reviewedVoice = selected;
            ShowReview(new(requested, range, source, result.Alternatives[0], "Review the proposed wording before accepting."));
            if (result.Alternatives.Length > 1)
            {
                alternatives.ItemsSource = result.Alternatives;
                alternatives.SelectedIndex = 0;
                alternatives.Visibility = Visibility.Visible;
            }
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(pending, run))
            {
                pending = null;
                if (!closed) UpdateScope();
            }
        }
    }

    private void ShowReview(AgentReview value)
    {
        review = value;
        feedback.Text = value.Feedback;
        original.Text = value.Original;
        original.Visibility = Visibility.Visible;
        proposed.Text = value.Replacement ?? "";
        proposed.Visibility = value.Replacement is null ? Visibility.Collapsed : Visibility.Visible;
        accept.IsEnabled = value.Replacement is not null && value.Replacement != value.Original;
        dismiss.IsEnabled = true;
    }

    private async Task Accept()
    {
        if (!canUse() || review is not { Replacement: { } replacement } value || pending is not null)
            return;
        if (reviewedVoice is { } selected)
        {
            using var run = new CancellationTokenSource();
            pending = run;
            accept.IsEnabled = false;
            alternatives.IsEnabled = false;
            try
            {
                if (!await voice!.IsCurrent(selected, run.Token))
                {
                    if (!closed && !run.IsCancellationRequested && ReferenceEquals(value, review))
                    {
                        ClearReview();
                        feedback.Text = "TypeOn couldn’t verify the saved voice. Create a new preview.";
                    }
                    return;
                }
            }
            catch (OperationCanceledException) when (run.IsCancellationRequested) { return; }
            finally
            {
                if (ReferenceEquals(pending, run) && !closed)
                {
                    pending = null;
                    alternatives.IsEnabled = true;
                    UpdateScope();
                }
            }
        }
        if (closed || !canUse() || !ReferenceEquals(value, review) || UpdateScope() is not { } range ||
            !value.CanApply(Draft(), range, revision))
            return;
        ClearReview();
        var document = editor.Document;
        document.Selection.SetRange(range.Start, range.End);
        document.BeginUndoGroup();
        try { document.GetRange(range.Start, range.End).SetText(TextSetOptions.None, replacement); }
        finally { document.EndUndoGroup(); }
        document.Selection.SetRange(range.Start + replacement.Length, range.Start + replacement.Length);
        editor.Focus(FocusState.Programmatic);
        UpdateScope();
        feedback.Text = "Applied. Press Ctrl+Z or choose Undo to restore the original.";
    }
}
