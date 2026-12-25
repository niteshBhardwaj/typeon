using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using TypeOn.Inference;
using Windows.Graphics;
using WritingAssistant.Engine;
using WritingAssistant.Focus;
using FocusState = WritingAssistant.Focus.FocusState;

namespace WritingAssistant;

internal sealed class RewriteWindow : LauncherToolWindow
{
    internal bool Applied { get; private set; }

    private readonly RewriteSelection source;
    private readonly Func<WritingRequest, CancellationToken, Task<WritingPreview>> generate;
    private readonly Func<bool> permitted;
    private readonly Func<bool> editPermitted;
    private readonly Action<string> trace;
    private readonly Func<VoiceSelection, CancellationToken, Task<bool>> verifyVoice;
    private readonly CancellationTokenSource lifetime = new();
    private readonly StackPanel panel = WorkspaceLayout.ToolPage();
    private readonly ComboBox operation = new() { Header = "Writing action", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly SelectionPicker sourceLanguage = new() { Header = "Source language", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly SelectionPicker targetLanguage = new() { Header = "Translate into", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox glossary = new() { Header = "Keep terms unchanged, one per line",
        MaxLength = MultilingualWriting.GlossaryLimit, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 90 };
    private readonly ComboBox style = new() { Header = "Rewrite style", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox custom = new() { Header = "Custom instruction", MaxLength = ParagraphRewrite.CustomLimit,
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
    private readonly ComboBox choices = new() { Header = "Alternatives", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox preview = new() { Header = "Preview", IsReadOnly = true, AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap, MinHeight = 60, MaxHeight = 150 };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock sendNotice = new() { TextWrapping = TextWrapping.Wrap };
    private readonly HyperlinkButton manageChatGpt = new() { Content = "Manage ChatGPT usage", NavigateUri = new("https://chatgpt.com/settings/usage") };
    private readonly TextBlock paragraphStatus = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock explanation = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button submit = new() { Content = "Generate preview" };
    private readonly Button retry = new() { Content = "Retry" };
    private readonly Button cancel = new() { Content = "Cancel request" };
    private readonly Button accept = new() { Content = "Accept rewrite" };
    private readonly Button copy = new() { Content = "Copy rewrite" };
    private readonly Button close = new() { Content = "Close" };
    private readonly IDisposable? watch;
    private readonly bool serviceAvailable;
    private readonly bool chatGptAvailable;
    private readonly bool chatGptForWriting;
    private readonly bool improve;
    private CancellationTokenSource? pending;
    private ReviewEdit? committing;
    private WritingRequest? last;
    private PreviewChoice[] available = [];
    private VoiceSelection? previewVoice;
    private bool closed;
    private bool stale;
    private bool applying;
    private readonly string aiLabel;

    public RewriteWindow(RewriteSelection source, FocusedTarget target, string? preferredSource,
        Func<WritingRequest, CancellationToken, Task<WritingPreview>> generate,
        Func<bool> permitted, Func<bool> editPermitted, Action<string> trace, Func<VoiceSelection, CancellationToken, Task<bool>> verifyVoice,
        bool serviceAvailable, bool chatGptAvailable, bool improve = false,
        bool chatGptForWriting = false, string aiLabel = "ChatGPT")
    {
        this.aiLabel = aiLabel;
        (this.source, this.generate, this.permitted, this.trace) = (source, generate, permitted, trace);
        this.verifyVoice = verifyVoice;
        this.editPermitted = editPermitted;
        (this.serviceAvailable, this.chatGptAvailable) = (serviceAvailable, chatGptAvailable);
        this.chatGptForWriting = chatGptForWriting;
        this.improve = improve;
        bool writingAvailable = serviceAvailable || chatGptForWriting;
        string title = improve ? "Improve writing" : !writingAvailable ? $"Proofread with {aiLabel}" :
            source.IsSelection ? "Rewrite selection" : "Rewrite paragraph";
        Title = improve ? "TypeOn Improve Writing" : "TypeOn Rewrite";
        panel.Children.Add(WorkspaceLayout.Heading(title));
        if (improve)
        {
            submit.Content = chatGptAvailable ? $"Improve with {aiLabel}" : "Preview local fixes";
            preview.Header = "Suggested rewrite";
            close.Content = "Dismiss";
        }
        var original = new TextBox
        {
            Header = "Original", IsReadOnly = true, AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, MinHeight = 60, MaxHeight = 105, Text = source.Passage,
        };
        watch = source.Watch(() => DispatcherQueue.TryEnqueue(() =>
        {
            if (!applying)
                MarkStale();
        }));
        var copyOnly = WorkspaceLayout.Note(source.RequiresCopyForFormatting
            ? "To preserve formatting, copy the suggestion or select editable text with a single style."
            : "Plain-text copy is available for this field.");
        copyOnly.Visibility = watch is null ? Visibility.Visible : Visibility.Collapsed;

        var languages = WritingLanguages.Translation;
        string proofreading = chatGptAvailable ? $"Proofread with {aiLabel}" : "Proofread only";
        operation.ItemsSource = writingAvailable ? new[] { "Rewrite", "Translate", proofreading } : new[] { proofreading };
        operation.Visibility = writingAvailable && !improve ? Visibility.Visible : Visibility.Collapsed;
        operation.SelectedIndex = 0;
        SetSourceChoices(preferredSource);
        targetLanguage.ItemsSource = languages.Select(language => language.Label).ToArray();
        style.ItemsSource = Enum.GetValues<RewriteStyle>().Where(item => item != RewriteStyle.Proofread &&
            (serviceAvailable || item is not (RewriteStyle.PersonalMessage or RewriteStyle.PersonalDocument))).Select(item => item switch
        {
            RewriteStyle.PersonalMessage => "My voice for messages",
            RewriteStyle.PersonalDocument => "My voice for documents",
            _ => item.ToString(),
        }).ToArray();
        style.SelectedIndex = 0;
        submit.Style = WorkspaceLayout.Style("PagePrimaryButtonStyle");
        accept.Style = WorkspaceLayout.Style("PagePrimaryButtonStyle");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        explanation.Visibility = Visibility.Collapsed;
        panel.Children.Add(WorkspaceLayout.Card(null, original, sendNotice, copyOnly, operation, sourceLanguage, targetLanguage,
            style, custom, glossary, WorkspaceLayout.Actions(submit, retry, cancel), status, manageChatGpt));
        panel.Children.Add(WorkspaceLayout.Card(null, choices, paragraphStatus, preview, explanation,
            WorkspaceLayout.Actions(accept, copy, close)));
        Content = WorkspaceLayout.Scroll(panel);
        panel.Loaded += (_, _) => Place(target);
        style.SelectionChanged += (_, _) => InstructionChanged();
        operation.SelectionChanged += (_, _) =>
        {
            // The current index still refers to the previous operation.
            string? previous = sourceLanguage.SelectedIndex is > 0 and var index && index <= sourceChoices.Count
                ? sourceChoices[index - 1].Tag : null;
            SetSourceChoices(previous);
            InstructionChanged();
        };
        sourceLanguage.SelectionChanged += (_, _) => InstructionChanged();
        targetLanguage.SelectionChanged += (_, _) => InstructionChanged();
        glossary.TextChanged += (_, _) => InstructionChanged();
        custom.TextChanged += (_, _) => InstructionChanged();
        choices.SelectionChanged += (_, _) => Refresh();
        submit.Click += async (_, _) => await Run(CurrentRequest());
        retry.Click += async (_, _) => { if (last is { } request) await Run(request); };
        cancel.Click += (_, _) => CancelRequest();
        accept.Click += async (_, _) => await Accept();
        copy.Click += async (_, _) => await Copy();
        close.Click += (_, _) => Dismiss();
        panel.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, args) =>
        {
            if (args.Handled || args.Key != Windows.System.VirtualKey.Escape || applying)
                return;
            args.Handled = true;
            if (pending is not null)
                CancelRequest();
            else
                Dismiss();
        }), true);
        Closed += (_, _) =>
        {
            closed = true;
            lifetime.Cancel();
            lifetime.Dispose();
            DiscardPending();
            committing?.Revoke();
            watch?.Dispose();
        };
        Refresh();
    }

    private void Place(FocusedTarget target)
    {
        var display = Microsoft.UI.Windowing.DisplayArea.GetFromPoint(
            new PointInt32(target.Bounds.Left + target.Bounds.Width / 2, target.Bounds.Top + target.Bounds.Height / 2),
            Microsoft.UI.Windowing.DisplayAreaFallback.Nearest);
        var area = display.WorkArea;
        double scale = panel.XamlRoot?.RasterizationScale ?? 1;
        int width = Math.Min((int)(535 * scale), area.Width);
        int height = Math.Min((int)(690 * scale), area.Height);
        int left = target.Bounds.Right + width + 8 <= area.X + area.Width ? target.Bounds.Right + 8 : target.Bounds.Left - width - 8;
        AppWindow.MoveAndResize(new RectInt32(Math.Clamp(left, area.X, area.X + area.Width - width),
            Math.Clamp(target.Bounds.Top, area.Y, area.Y + area.Height - height), width, height));
    }

    public void Observe(FocusObservation observation)
    {
        if (closed || applying || stale || observation.State is FocusState.SelfOwned or FocusState.Changed)
            return;
        if (observation.Paragraph is { } paragraph)
        {
            if (paragraph.Field != source.Snapshot.Field || paragraph.Text != source.FocusText ||
                NativeEditHost.IsActive(source.Snapshot) && !source.SelectionStillMatches())
                MarkStale();
        }
        else if (observation.Window != source.Snapshot.Field.Window ||
            observation.State is FocusState.Disabled or FocusState.Protected or FocusState.Excluded or FocusState.ExcludedDomain or FocusState.Delegated ||
            improve && source.IsSelection && !NativeEditHost.IsActive(source.Snapshot))
            MarkStale();
    }

    private bool Translating => !improve && operation.SelectedIndex == 1;
    private bool Proofreading => !improve && (!serviceAvailable && !chatGptForWriting || operation.SelectedIndex == 2);
    private IReadOnlyList<(string Tag, string Label)> sourceChoices = [];

    private void SetSourceChoices(string? preferred)
    {
        var choices = sourceChoices = Translating ? WritingLanguages.Translation : WritingLanguages.RewriteSources;
        sourceLanguage.ItemsSource = new[] { "Detect automatically" }.Concat(choices.Select(language => language.Label)).ToArray();
        sourceLanguage.SelectedIndex = 1 + Array.FindIndex(choices.Select(language => language.Tag).ToArray(), tag => tag == preferred);
    }

    private bool PersonalVoice => !Translating && !Proofreading &&
        (RewriteStyle)style.SelectedIndex is RewriteStyle.PersonalMessage or RewriteStyle.PersonalDocument;

    private WritingRequest CurrentRequest() => new(improve ? RewriteStyle.Improve : Proofreading ? RewriteStyle.Proofread : (RewriteStyle)style.SelectedIndex,
        !Translating && !Proofreading && style.SelectedIndex == (int)RewriteStyle.Custom ? custom.Text : null,
        sourceLanguage.SelectedIndex > 0 && sourceLanguage.SelectedIndex <= sourceChoices.Count
            ? sourceChoices[sourceLanguage.SelectedIndex - 1].Tag : null,
        Translating && targetLanguage.SelectedIndex >= 0 ? WritingLanguages.Translation[targetLanguage.SelectedIndex].Tag : null,
        PersonalVoice ? "" : glossary.Text);

    private async Task Run(WritingRequest requested)
    {
        if (closed || stale || pending is not null || applying || !permitted())
            return;
        last = requested;
        using var attempt = new CancellationTokenSource();
        pending = attempt;
        SetPreview(null);
        status.Text = IsLocalPreview ? "Checking on this device…" :
            UsingChatGpt ? $"Waiting for {aiLabel}…" : "Waiting for the writing service…";
        Trace("Requested");
        try
        {
            var result = await generate(requested, attempt.Token);
            if (!ReferenceEquals(pending, attempt) || stale || !permitted())
                return;
            SetPreview(result);
            int ready = result.Paragraphs.Count(part => part.Alternatives.Length > 0);
            status.Text = result.Failure is { } failed ? Explain(failed) :
                IsLocalPreview && result.Paragraphs is [{ Failure: "no_improvement" }] ? "No local fixes found for this text." :
                result.Paragraphs.Length == 1 && result.Paragraphs[0].Failure is { } paragraphFailure ? Explain(paragraphFailure) :
                improve ? (ready == 0 ? Explain("no_improvement") : "") :
                result.Paragraphs.Length > 1 ? $"{ready} of {result.Paragraphs.Length} paragraphs ready. Select a paragraph to review it." :
                Translating ? $"Translation into {WritingLanguages.Label(requested.TargetLocale!)} is ready." : "";
            Trace(ready > 0 ? "PreviewReady" : improve && result.Failure is null && result.Paragraphs.Length > 0
                ? "NoChange" : "PreviewRejected");
        }
        catch (OperationCanceledException) when (attempt.IsCancellationRequested) { }
        catch (Exception error) when (error is ArgumentException or InvalidDataException or UnauthorizedAccessException or
            System.Runtime.InteropServices.COMException or IOException or System.Net.Http.HttpRequestException or
            System.Text.Json.JsonException or OperationCanceledException)
        {
            if (ReferenceEquals(pending, attempt))
                status.Text = "TypeOn couldn’t prepare this rewrite. Check your account or instruction.";
        }
        finally
        {
            if (ReferenceEquals(pending, attempt))
            {
                pending = null;
                Refresh();
            }
        }
    }

    internal static string Explain(string failure) => failure switch
    {
        "unsupported_language" => "Choose a supported source and target language.",
        "unsupported_rewrite_language" => "This language is available for translation only.",
        "source_uncertain" => "TypeOn couldn’t identify one supported source language. Select the source language explicitly.",
        "source_region_required" => "Select the source region explicitly to translate between regional variants.",
        "same_language" => "Select a different target language or region.",
        "selection_too_long" => "Select up to 24,000 UTF-16 units.",
        "paragraph_too_long" => "This paragraph exceeds 4,000 UTF-16 units. Select a shorter passage.",
        "too_many_paragraphs" => "Select up to 16 nonempty paragraphs.",
        "empty_selection" => "Select some text first.",
        "embedded_object" => "Select text outside embedded objects.",
        "invalid_glossary" or "glossary_too_long" => "Use up to 20 short glossary terms. Shorten the glossary or custom instruction if needed.",
        "details_changed" => "No option preserved the requested language and protected details.",
        "not_shorter" => "The suggestion wasn’t shorter. Select a longer passage or try again.",
        "no_corrections" => "The service suggested no corrections.",
        "no_improvement" => "The original already reads well.",
        "local_passage_too_long" => "Select up to 24,000 characters for a local preview.",
        "local_checker_unavailable" => "The local checker is unavailable. Restart TypeOn and try again.",
        "improve_passage_too_long" => "Improve writing supports paragraphs up to 3,000 characters.",
        "sensitive_passage" => "Select text outside the protected values.",
        "voice_not_allowed" => "Personal Voice is unavailable for this account.",
        "voice_missing" => "Set up your profile under Personal voice in TypeOn.",
        "voice_changed" => "Your voice profile changed. Generate a new preview.",
        "voice_language" => "Personal Voice supports English rewrites.",
        "voice_passage" => "Personal Voice uses one paragraph at a time.",
        "timeout" => "The writing service timed out.",
        "rate_limit" or "daily_limit" or "usage_limit" or "context_limit" => "The writing service allowance was reached.",
        "api_key" => "Check the API key and permissions in Connections.",
        "api_model" => "Check the endpoint URL and model ID in Connections.",
        "api_limit" => "API usage limit reached. Check your provider or try later.",
        "api_unavailable" => "Could not reach the API. Check the URL and try again.",
        "chatgpt_limit" => "ChatGPT usage limit reached. Review your plan in Manage ChatGPT usage.",
        "chatgpt_sign_in" => "Reconnect your ChatGPT account to continue.",
        "chatgpt_no_model" => "No correction model is available for this ChatGPT account.",
        "chatgpt_model_unavailable" => "The selected model is unavailable. Choose another in Preferences.",
        "chatgpt_luna_unavailable" => "This ChatGPT account doesn’t currently offer a Luna model for this action.",
        "not_sent" => "This paragraph was held after an earlier request was denied or reached a limit.",
        _ => "The writing service couldn’t prepare this preview. You can retry.",
    };

    private void SetPreview(WritingPreview? result)
    {
        available = [];
        explanation.Text = "";
        previewVoice = result?.Voice;
        if (result?.Paragraphs is { Length: 1 } single)
        {
            var part = single[0];
            if (part.Explanation is { } reason)
                explanation.Text = (part.Alternatives.Length == 0 ? "Why it works\n" : "Why it reads better\n") + reason;
            available = part.Alternatives.Select((text, i) => new PreviewChoice(
                $"Alternative {i + 1} of {part.Alternatives.Length}", text,
                part.SourceLocale is { } locale ? "Source · " + WritingLanguages.Label(locale) : "", true)).ToArray();
        }
        else if (improve && result?.Paragraphs is { Length: > 1 } reviewed)
        {
            if (result.WholeSelection is { } full)
                available = [new("Whole selection", full, "", true)];
            explanation.Text = (available.Length > 0 ? "Why it reads better\n" : "Why it works\n") +
                string.Join("\n\n", reviewed.Select(part => $"Paragraph {part.Number}\n{part.Explanation}"));
        }
        else if (result?.Paragraphs is { Length: > 1 } parts)
        {
            var entries = parts.Select(part => new PreviewChoice(
                $"Paragraph {part.Number} of {parts.Length}", part.Alternatives.FirstOrDefault(),
                part.Failure is { } failure ? Explain(failure) : "Source · " + WritingLanguages.Label(part.SourceLocale!), false)).ToList();
            if (result.WholeSelection is { } full)
                entries.Add(new("Whole selection", full, "All paragraphs are ready.", true));
            available = [.. entries];
        }
        choices.ItemsSource = available.Select(choice => choice.Label).ToArray();
        choices.SelectedIndex = available.Length == 0 ? -1 : 0;
        explanation.Visibility = explanation.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Refresh();
    }

    private void InstructionChanged()
    {
        if (last is { } generated && generated != CurrentRequest())
        {
            last = null;
            SetPreview(null);
            status.Text = stale ? status.Text : "Generate a preview with these settings.";
        }
        else
            Refresh();
    }

    private sealed record PreviewChoice(string Label, string? Text, string Detail, bool CanApply);

    private PreviewChoice? Chosen => choices.SelectedIndex is >= 0 and var index && index < available.Length
        ? available[index] : null;

    internal bool IsLocalPreview => improve && !chatGptAvailable;
    private bool UsingChatGpt => improve && chatGptAvailable || Proofreading && chatGptAvailable || chatGptForWriting && !PersonalVoice;

    private void Refresh()
    {
        bool usingChatGpt = UsingChatGpt;
        sendNotice.Text = IsLocalPreview ? "Check spelling, grammar, punctuation, clarity and word choice on this device. Review the changes before applying them." :
            usingChatGpt && aiLabel != "ChatGPT" ? $"This sends the shown text and instructions to {aiLabel}." :
            improve ? $"Improve with ChatGPT sends only the {(source.IsSelection ? "selected text" : "paragraph")} shown above using your connected plan." :
            usingChatGpt ? "Generate sends the shown text to ChatGPT and uses your ChatGPT plan." :
            "Generate sends the shown text and its instructions to your account’s writing service.";
        manageChatGpt.Visibility = usingChatGpt && aiLabel == "ChatGPT" ? Visibility.Visible : Visibility.Collapsed;
        bool isCustom = !Translating && !Proofreading && style.SelectedIndex == (int)RewriteStyle.Custom;
        custom.Visibility = isCustom ? Visibility.Visible : Visibility.Collapsed;
        style.Visibility = improve || Translating || Proofreading ? Visibility.Collapsed : Visibility.Visible;
        targetLanguage.Visibility = Translating ? Visibility.Visible : Visibility.Collapsed;
        glossary.Visibility = improve || PersonalVoice ? Visibility.Collapsed : Visibility.Visible;
        sourceLanguage.Visibility = improve || PersonalVoice ? Visibility.Collapsed : Visibility.Visible;
        bool editable = !stale && !applying && pending is null;
        operation.IsEnabled = sourceLanguage.IsEnabled = targetLanguage.IsEnabled = glossary.IsEnabled =
            style.IsEnabled = custom.IsEnabled = editable;
        submit.IsEnabled = editable && (!Translating || targetLanguage.SelectedIndex >= 0) &&
            (!isCustom || !string.IsNullOrWhiteSpace(custom.Text));
        retry.IsEnabled = !stale && !applying && pending is null && last is not null;
        cancel.IsEnabled = pending is not null;
        string? text = Chosen?.Text;
        choices.Visibility = available.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        paragraphStatus.Text = Chosen?.Detail ?? "";
        paragraphStatus.Visibility = paragraphStatus.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        preview.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        preview.Text = text ?? "";
        accept.Content = source.Snapshot.UsesComposerPaste ? "Copy and replace" : improve ? "Accept" :
            Translating ? "Accept translation" : Proofreading ? "Accept correction" : "Accept rewrite";
        copy.Content = Translating ? "Copy translation" : Proofreading ? "Copy correction" : "Copy rewrite";
        accept.IsEnabled = watch is not null && Chosen is { CanApply: true, Text: not null } && editable &&
            text is not null && source.CanReplace(text) &&
            (!source.IsMultiline || IsLocalPreview || Proofreading && chatGptAvailable);
        copy.IsEnabled = text is not null && !applying && pending is null;
        close.IsEnabled = !applying;
    }

    private void DiscardPending()
    {
        var attempt = pending;
        pending = null;
        attempt?.Cancel();
    }

    private void CancelRequest()
    {
        DiscardPending();
        status.Text = "Rewrite cancelled.";
        Trace("Cancelled");
        Refresh();
    }

    private void MarkStale()
    {
        if (closed || stale)
            return;
        stale = true;
        committing?.Revoke();
        DiscardPending();
        status.Text = "The draft changed. Return to the editor and open a fresh rewrite.";
        Trace("Stale");
        Refresh();
    }

    private async Task Accept()
    {
        if (!accept.IsEnabled || !permitted() || Chosen?.Text is not { } replacement)
            return;
        applying = true;
        Refresh();
        if (!await VoicePreviewIsCurrent() || closed || stale || !permitted())
        {
            applying = false;
            if (!closed) Refresh();
            return;
        }
        var action = source.Replacement(replacement);
        committing = action;
        bool restored = NativeEditHost.TryRestore(source.Snapshot, SurfaceHandle);
        EditOutcome outcome = restored ? await action.ApplyFromReviewAsync(editPermitted) : EditOutcome.Stale;
        Trace(outcome.ToString());
        if (closed)
            return;
        applying = false;
        if (outcome == EditOutcome.Applied)
        {
            Applied = true;
            Close();
        }
        else
        {
            MarkStale();
            if (outcome == EditOutcome.Unconfirmed)
                status.Text = "TypeOn couldn’t confirm the change. Check the draft before trying again.";
            else if (outcome == EditOutcome.Unavailable && source.Snapshot.UsesComposerPaste)
                status.Text = $"No paste was sent. {action.ComposerFailureHint ?? "Check the draft."} You can also use Copy rewrite.";
        }
    }

    private async Task Copy()
    {
        if (!copy.IsEnabled || Chosen?.Text is not { } text || !permitted())
            return;
        applying = true;
        Refresh();
        try
        {
            if (!await VoicePreviewIsCurrent() || closed || !permitted()) return;
            if (!WritingClipboard.TryCopy(text))
            {
                status.Text = "The clipboard is unavailable. Try again.";
                return;
            }
            status.Text = Translating ? "Translation copied." : Proofreading ? "Correction copied." : "Rewrite copied.";
            Trace("Copied");
        }
        catch (System.Runtime.InteropServices.COMException) { status.Text = "The clipboard is unavailable."; }
        finally
        {
            applying = false;
            if (!closed) Refresh();
        }
    }

    private async Task<bool> VoicePreviewIsCurrent()
    {
        if (previewVoice is not { } voice) return true;
        try
        {
            if (await verifyVoice(voice, lifetime.Token)) return true;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or System.Net.Http.HttpRequestException or
            System.Text.Json.JsonException or UnauthorizedAccessException or ArgumentException or OperationCanceledException or
            System.Runtime.InteropServices.COMException) { }
        if (!closed)
        {
            SetPreview(null);
            status.Text = "Your voice profile changed or is unavailable. Generate a new preview.";
        }
        return false;
    }

    private void Dismiss()
    {
        if (!stale)
            NativeEditHost.TryRestore(source.Snapshot, SurfaceHandle);
        if (improve) Trace("Dismissed");
        Close();
    }

    private void Trace(string action) => trace((improve ? "ImproveWriting" : "Rewrite") + action);
}
