using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using TypeOn.Preferences;
using Windows.UI.Text;
using WritingAssistant.Engine;

namespace WritingAssistant;

public sealed partial class MainWindow
{
    private readonly InferenceClient inference;
    private CancellationTokenSource? inferenceRun;
    private DraftCorrection[] corrections = [];

    private bool CanReviewInference => sharedDraft is null &&
        CanCheck && AllowsFeature(ManagedFeature.Ai | ManagedFeature.Rewrite);

    private DraftCorrection? SelectedCorrection => InferenceChoices.SelectedIndex is >= 0 and var index &&
        index < corrections.Length ? corrections[index] : null;

    private void InvalidateInference()
    {
        var active = inferenceRun;
        inferenceRun = null;
        active?.Cancel();
        ShowCorrections([]);
        InferenceStatus.Text = "";
        UpdateInferenceControls();
    }

    private void UpdateInferenceControls()
    {
        bool hasDraft = !string.IsNullOrWhiteSpace(Sample.Text);
        bool sampleReady = hasDraft && CanReviewInference && !draftCommandRunning && inferenceRun is null &&
            Sample.Text.Length <= 4096;
        PreviewInference.Visibility = profiles?.Active is null || !hasDraft ? Visibility.Collapsed : Visibility.Visible;
        PreviewInference.IsEnabled = sampleReady && profiles?.Active is not null;
        bool connected = ChatGptForCorrection is not null;
        bool canConnectForProofreading = ChatGptAllowed && AllowsFeature(ManagedFeature.Rewrite);
        PreviewChatGpt.Content = $"Proofread with {AiLabel}";
        PreviewChatGpt.Visibility = hasDraft && connected ? Visibility.Visible : Visibility.Collapsed;
        PreviewChatGpt.IsEnabled = sampleReady && connected;
        CancelInferenceButton.Visibility = inferenceRun is null ? Visibility.Collapsed : Visibility.Visible;
        ConnectFromDraft.Visibility = hasDraft && sharedDraft is null && !connected && canConnectForProofreading
            ? Visibility.Visible : Visibility.Collapsed;
        OnlineHint.Visibility = hasDraft ? Visibility.Visible : Visibility.Collapsed;
        OnlineHint.Text = sharedDraft is not null ? "Shared drafts use local proofreading." :
            connected ? $"{AiLabel} receives this draft when you request a preview." :
            canConnectForProofreading ? "Connect an AI provider for optional online proofreading." : "Online proofreading is restricted by your organization.";
        OnlineResult.Visibility = string.IsNullOrEmpty(InferenceStatus.Text) ? Visibility.Collapsed : Visibility.Visible;
        UpdateChatGptControls();
    }

    private void CancelInferencePreview(object sender, RoutedEventArgs args)
    {
        InvalidateInference();
        InferenceStatus.Text = "Preview cancelled. Local checking is available.";
        OnlineResult.Visibility = Visibility.Visible;
    }

    private void CopyInferencePreview(object sender, RoutedEventArgs args)
    {
        if (!CanReviewInference || draftCommandRunning || SelectedCorrection is not { } correction || !correction.Matches(revision, Sample.Text))
            return;
        InferenceStatus.Text = correction.Replacement.Length == 0 ? "Remove the highlighted text manually." :
            WritingClipboard.TryCopy(correction.Replacement) ? "Correction preview copied." :
            "TypeOn couldn’t copy the preview. Try again.";
    }

    private async void ApplyInferencePreview(object sender, RoutedEventArgs args)
    {
        if (!CanReviewInference || draftCommandRunning || SelectedCorrection is not { } correction || !correction.CanApply(revision, Sample.Text))
            return;

        // One editor replacement gives Accept the same Undo behavior as a local suggestion.
        ShowCorrections([]);
        Sample.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
        Sample.Select(0, Sample.Text.Length);
        recheckAfterEdit = true;
        Sample.SelectedText = correction.Replacement;
        await ObserveDraftChange();
    }

    private void DismissInferencePreview(object sender, RoutedEventArgs args)
    {
        ShowCorrections([]);
        InferenceStatus.Text = "Preview dismissed.";
        Sample.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
    }

    private void ShowCorrections(DraftCorrection[] proposals)
    {
        corrections = proposals;
        InferenceComparison.IsExpanded = false;
        InferenceChoices.ItemsSource = proposals.Select((_, index) => $"Version {index + 1}").ToArray();
        InferenceChoices.SelectedIndex = proposals.Length == 0 ? -1 : 0;
        InferenceChoices.Visibility = proposals.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        OnlineProposal.Visibility = proposals.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        RenderCorrection();
    }

    private void ChangeInferenceChoice(object sender, SelectionChangedEventArgs args)
    {
        RenderCorrection();
        // A Copy result describes only the version that was selected at the time.
        if (SelectedCorrection is not null && inferenceRun is null)
            InferenceStatus.Text = $"Correction preview {InferenceChoices.SelectedIndex + 1} of {corrections.Length}";
    }

    private void RenderCorrection()
    {
        if (InferenceText is null || InferenceOriginal is null)
            return;
        var selected = SelectedCorrection;
        RenderChanges(InferenceText, selected?.After ?? [], TextDecorations.Underline);
        RenderChanges(InferenceOriginal, selected is { Redacted: false } ? selected.Before : [], TextDecorations.Strikethrough);
        ApplyInferenceButton.Visibility = InferenceComparison.Visibility = selected is { Redacted: false }
            ? Visibility.Visible : Visibility.Collapsed;
        InferenceRedacted.Visibility = selected is { Redacted: true } ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void RenderChanges(TextBlock block, IReadOnlyList<DraftChange> changes, TextDecorations decoration)
    {
        block.Inlines.Clear();
        foreach (var change in changes)
            block.Inlines.Add(new Run { Text = change.Text, TextDecorations = change.Changed ? decoration : TextDecorations.None });
    }

    private async void RunInference(object sender, RoutedEventArgs args)
    {
        // WinUI can dispatch Invoke before the last TextChanged. Pair the
        // requested text with its own revision before starting the provider.
        if (Sample.Text != observedDraft)
        {
            string requested = Sample.Text;
            await ObserveDraftChange();
            if (Sample.Text != requested || Sample.Text != observedDraft) return;
        }
        bool usingChatGpt = ReferenceEquals(sender, PreviewChatGpt);
        string? chatGptId = usingChatGpt ? ChatGptForCorrection : null;
        var account = profiles?.Active;
        if (usingChatGpt ? !PreviewChatGpt.IsEnabled || chatGptId is null : !PreviewInference.IsEnabled || account is null)
            return;
        var request = CaptureSample();
        using var run = new CancellationTokenSource();
        inferenceRun = run;
        ShowCorrections([]);
        InferenceStatus.Text = usingChatGpt ? "Waiting for ChatGPT…" : "Waiting for the writing service…";
        UpdateInferenceControls();
        try
        {
            var preview = chatGptId is not null
                ? await InferenceClient.PreviewSample(request, ChatGptSender(chatGptId), run.Token, proofread: true)
                : await inference.PreviewSample(account!, ReadKey(account!), request, run.Token, proofread: true);
            if (!Current())
                return;
            if (preview.Remote.Preview is { } remote)
            {
                var proposals = await Task.Run(() => DraftCorrection.Create(request.Revision, request.Text, remote.Alternatives,
                    preview.Remote.PassageRedacted), run.Token);
                if (!Current())
                    return;
                ShowCorrections(proposals);
                InferenceStatus.Text = proposals.Length == 0 ? "The service suggested no corrections." : "Correction preview";
            }
            else if (preview.Local is { } local)
            {
                ShowSampleAnalysis(local);
                string serviceStatus = preview.Remote.Failure switch
                {
                    "timeout" => "The writing service timed out.",
                    "daily_limit" or "rate_limit" or "usage_limit" => "The writing service allowance was reached.",
                    string api when api.StartsWith("api_", StringComparison.Ordinal) => RewriteWindow.Explain(api),
                    "chatgpt_limit" => "ChatGPT usage limit reached. Review your plan in Manage ChatGPT usage.",
                    "chatgpt_sign_in" => "Reconnect your ChatGPT account to continue.",
                    "chatgpt_no_model" => "No correction model is available for this ChatGPT account.",
                    "sensitive_passage" => "The draft contains a protected value.",
                    "context_revoked" or "context_expired" or "cancelled" => "The writing service cancelled this preview.",
                    "invalid_response" => "The writing service returned an invalid preview.",
                    _ => "The writing service is unavailable.",
                };
                string retry = preview.Remote.RetryAfter is { } wait
                    ? $" Try again after {DateTimeOffset.Now.Add(wait):g}." : "";
                InferenceStatus.Text = serviceStatus + " The draft was checked locally." + retry;
            }
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested) { }
        catch (Exception error) when (IsPreferenceError(error) || error is InvalidOperationException or
            DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or NotSupportedException)
        {
            if (ReferenceEquals(inferenceRun, run))
                InferenceStatus.Text = "TypeOn couldn’t prepare this preview. You can check the draft locally.";
        }
        finally
        {
            if (ReferenceEquals(inferenceRun, run))
            {
                inferenceRun = null;
                UpdateInferenceControls();
            }
        }

        bool Current() => ReferenceEquals(inferenceRun, run) && CanReviewInference &&
            revision == request.Revision && Sample.Text == request.Text;
    }
}
