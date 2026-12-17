using TypeOn.Inference;
using Microsoft.UI.Xaml;
using TypeOn.Preferences;
using WritingAssistant.Engine;
using WritingAssistant.Focus;

namespace WritingAssistant;

public sealed partial class MainWindow
{
    private RewriteWindow? rewriteWindow;
    private int rewriteCapture;
    private FocusedTarget? rewriteTarget;
    private DraftWindow? draftWindow;
    private FocusedTarget? draftTarget;

    private bool CanImprove(FocusedTarget target) => CanInspectTarget(target) &&
        AllowsFeature(ManagedFeature.Ai | ManagedFeature.Rewrite);

    private bool CanRewrite(FocusedTarget target) => CanInspectTarget(target) &&
        (profiles?.Active is not null || ChatGptForCorrection is not null) &&
        AllowsFeature(ManagedFeature.Ai | ManagedFeature.Rewrite);

    private Action? ImproveAction(FocusedParagraph snapshot, FocusedTarget target)
    {
        string? account = ChatGptForCorrection;
        bool canImprovePassage = snapshot.Text.Length > 0 && snapshot.Text.Length <= (account is null ? LocalWriting.PassageLimit : ImproveWriting.PassageLimit) ||
            ChecksNotepadDocument(snapshot, target) && snapshot.NotepadCaret is null;
        if (!CanImprove(target) || !canImprovePassage) return null;

        var dispatcher = DispatcherQueue;
        int generation = accountGeneration;
        return () => dispatcher.TryEnqueue(() =>
        {
            if (account == ChatGptForCorrection && generation == accountGeneration)
                _ = OpenRewriteAsync(snapshot, target, improve: true);
        });
    }

    private void CloseRewriteIfRestricted()
    {
        if (rewriteTarget is { } target && !(rewriteWindow?.IsLocalPreview == true ? CanImprove(target) : CanRewrite(target)))
            rewriteWindow?.Close();
        if (draftTarget is { } blank && !CanRewrite(blank))
            draftWindow?.Close();
    }

    private void OpenRewriteAtFocus()
    {
        if (selectionTools?.OpenFromKeyboard() == true)
            return;
        if (currentTarget is { } target && (currentParagraph ?? previousSnippetParagraph) is { } snapshot &&
            target.Field == snapshot.Field)
        {
            if (snapshot.Text.Length == 0)
                _ = OpenDraftAsync(snapshot, target);
            else
                _ = OpenRewriteAsync(snapshot, target, improve: !CanRewrite(target));
        }
    }

    private async void OpenLauncherDraftTool(object sender, RoutedEventArgs args)
    {
        if (activeLauncherPopup is not { } popup || launcherDraftSource is not { } source ||
            !(source.Draft.Text.Length > 0 ? CanImprove(source.Target) : CanRewrite(source.Target)))
        {
            GuidedWritingStatus.Text = "Focus a draft and open TypeOn with a connected writing account to use this tool.";
            return;
        }
        if (!NativeEditHost.TryRestore(source.Draft, WritingSurfaceHandle) ||
            !await Task.Run(() => NativeEditHost.WaitForEditorFocus(source.Draft)) || activeLauncherPopup != popup)
        {
            GuidedWritingStatus.Text = "Return to the draft and reopen TypeOn to use the current text.";
            return;
        }
        if (source.Draft.Text.Length == 0)
            await OpenDraftAsync(source.Draft, source.Target, popup);
        else
            await OpenRewriteAsync(source.Draft, source.Target, improve: !CanRewrite(source.Target));
        if (activeLauncherPopup != popup) return;
        if (rewriteWindow?.LauncherHost is not > 0 && draftWindow?.LauncherHost is not > 0)
            GuidedWritingStatus.Text = "TypeOn couldn’t capture this draft. Return to the editor and try again.";
        ActivateWritingSurface();
    }

    private async Task OpenDraftAsync(FocusedParagraph snapshot, FocusedTarget target, LauncherPopup? popup = null)
    {
        int request = Interlocked.Increment(ref rewriteCapture);
        if (snapshot.Field != target.Field || !CanRewrite(target) || profiles?.Active is not { } account)
            return;
        var permitted = CaptureInsertionPermission(target);
        var insertion = await SnippetInsertion.CaptureAsync(snapshot, permitted);
        if (insertion is null || quitting || request != rewriteCapture || !permitted() || !CanRewrite(target) ||
            (popup is not null && popup != activeLauncherPopup) || !NativeEditHost.IsActive(snapshot))
            return;

        rewriteWindow?.Close();
        draftWindow?.Close();
        int generation = accountGeneration;
        var prefs = writingSnapshot.Preferences;
        string locale = prefs.LanguageMode is "auto" or "en" ? prefs.Locale : prefs.LanguageMode;
        var window = new DraftWindow(insertion, (instruction, token) => inference.Preview(account, ReadKey(account),
                new InferenceRequest(InferenceRequest.Version, Guid.NewGuid(), Guid.NewGuid(),
                    (ulong)snapshot.Revision, "draft", locale, "", instruction), token),
            () => generation == accountGeneration && CanRewrite(target), kind => trace?.Review(kind, snapshot));
        draftWindow = window;
        draftTarget = target;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(draftWindow, window))
            {
                draftWindow = null;
                draftTarget = null;
            }
        };
        PresentTool(window);
        trace?.Review("DraftOpened", snapshot);
    }

    private async Task OpenRewriteAsync(FocusedParagraph snapshot, FocusedTarget target, bool improve = false)
    {
        if (snapshot.Field != target.Field || !(improve ? CanImprove(target) : CanRewrite(target)))
            return;
        var account = profiles?.Active;
        string? chatGptId = ChatGptForCorrection;
        bool local = improve && chatGptId is null;
        bool useChatGptForWriting = chatGptId is not null && account is null;

        int request = Interlocked.Increment(ref rewriteCapture);
        var editPermitted = CaptureRewritePermission(target);
        var selection = await focusMonitor.CaptureRewriteAsync(snapshot, improve, chatGptId is not null,
            () => request == Volatile.Read(ref rewriteCapture) && editPermitted());
        if (quitting || request != rewriteCapture || !editPermitted() || chatGptId != ChatGptForCorrection ||
            !(improve ? CanImprove(target) : CanRewrite(target)) || !NativeEditHost.IsActive(snapshot))
            return;
        if (selection is not { } source)
        {
            if (improve) trace?.Review("ImproveWritingSourceUnavailable", snapshot);
            return;
        }

        rewriteWindow?.Close();
        draftWindow?.Close();
        int generation = accountGeneration;
        var prefs = writingSnapshot.Preferences;
        string locale = prefs.LanguageMode is "auto" or "en" ? prefs.Locale : prefs.LanguageMode;
        var client = new ParagraphRewrite(inference);
        var multilingual = new MultilingualWriting(inference);
        string? sourceLocale = prefs.LanguageMode == "auto" ? null : WritingLanguages.Resolve(
            WritingLanguages.Base(locale), locale);
        var window = new RewriteWindow(source, target, sourceLocale,
            async (options, token) =>
            {
                if (!CanShareWritingSelection(source))
                    return WritingPreview.Failed("sensitive_passage");
                if (local)
                    return await Task.Run(() => LocalWriting.Preview(source.Passage, (ulong)snapshot.Revision, prefs,
                        SelectionAction.Improve), token);
                if (improve)
                    return await ImproveWriting.Preview(source.Passage, (ulong)snapshot.Revision, locale,
                        prefs.Options.PersonalWords, ChatGptSender(chatGptId!, preferLuna: true), token);
                bool personalVoice = options.TargetLocale is null && options.Style is (RewriteStyle.PersonalMessage or RewriteStyle.PersonalDocument);
                if (chatGptId is not null && (options.Style == RewriteStyle.Proofread || useChatGptForWriting && !personalVoice))
                {
                    var send = ChatGptSender(chatGptId, preferLuna: options.Style is RewriteStyle.Improve or RewriteStyle.Rephrase);
                    return await Task.Run(() => MultilingualWriting.Preview(source.Passage, (ulong)snapshot.Revision, locale,
                        prefs.Options.PersonalWords, options, send, token), token);
                }
                if (account is null) return WritingPreview.Failed("chatgpt_sign_in");
                string key = ReadKey(account);
                if (personalVoice)
                {
                    if (source.Passage.IndexOfAny(['\r', '\n', '\u2028', '\u2029']) >= 0 || source.Passage.Length > 4096)
                        return WritingPreview.Failed("voice_passage");
                    var access = await voiceClient.Read(account, key, token);
                    if (access?.Enabled != true) return WritingPreview.Failed("voice_not_allowed");
                    if (access.Profile is not { } voice) return WritingPreview.Failed("voice_missing");
                    var selected = new VoiceSelection(voice.Revision,
                        options.Style == RewriteStyle.PersonalMessage ? VoiceAudience.Message : VoiceAudience.Document);
                    var result = await client.Preview(account, key, source.Passage, (ulong)snapshot.Revision, locale,
                        options.Style, null, token, selected);
                    return new([new(1, source.Passage, locale, result.Alternatives, result.Failure)], Voice: result.Voice);
                }
                return await Task.Run(() => multilingual.Preview(account, key, source.Passage, (ulong)snapshot.Revision,
                    locale, prefs.Options.PersonalWords, options, token), token);
            },
            () => generation == accountGeneration && (improve ? CanImprove(target) : CanRewrite(target)) &&
                (chatGptId is null || chatGptId == ChatGptForCorrection),
            editPermitted,
            kind => trace?.Review(kind, snapshot),
            async (voice, token) => account is not null && await voiceClient.Read(account, ReadKey(account), token)
                is { Enabled: true, Profile: { } saved } && saved.Revision == voice.Revision, account is not null, chatGptId is not null,
            improve, useChatGptForWriting);
        rewriteWindow = window;
        rewriteTarget = target;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(rewriteWindow, window))
            {
                rewriteWindow = null;
                rewriteTarget = null;
                if (window.Applied && CanInspectTarget(target) && NativeEditHost.IsActive(snapshot))
                    focusMonitor.NotifyEditApplied();
            }
        };
        PresentTool(window);
        string opened = improve ? (source.IsSelection ? "ImproveWritingSelectionOpened" : "ImproveWritingOpened") :
            source.IsSelection ? "RewriteSelectionOpened" : "RewriteParagraphOpened";
        trace?.Review(opened, snapshot);
    }

    private bool CanShareWritingSelection(RewriteSelection source)
    {
        var mask = Volatile.Read(ref workAccess).Redact;
        return !ContentRedaction.Apply(source.Snapshot.Text, mask).Intersects(source.Start, source.End) &&
            ContentRedaction.Apply(source.Passage, mask).Ranges.Length == 0;
    }
}
