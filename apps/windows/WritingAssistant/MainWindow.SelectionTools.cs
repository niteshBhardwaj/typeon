using TypeOn.Inference;
using TypeOn.Preferences;
using WritingAssistant.Engine;
using WritingAssistant.Focus;

namespace WritingAssistant;

public sealed partial class MainWindow
{
    private SelectionToolsWindow? selectionTools;

    private void ShowSelectionTools(WritingSelectionAnchor? anchor)
    {
        if (anchor is not { } selection || currentTarget is not { } target ||
            target.Field != selection.Field || !CanInspectTarget(target) ||
            !AllowsFeature(ManagedFeature.Ai | ManagedFeature.Rewrite))
        {
            selectionTools?.UpdateAnchor(null);
            return;
        }

        focusMonitor.UseCurrentRevision(selection.Revision, () =>
        {
            if (selectionTools is null)
            {
                selectionTools = new(CaptureSelectionPreview, AnalyzeSelectionTone,
                    () => OpenLauncherHome(LauncherDestination.Connections), selectionTabs, reviewTaskbarForQa,
                    trace is { } diagnostics ? diagnostics.Selection : null);
                selectionTools.SetTheme(DarkAppearance);
            }
            selectionTools.UpdateAnchor(selection, writingSnapshot.Preferences.Options.Tone);
        });
    }

    private async Task<SelectionTone?> AnalyzeSelectionTone(WritingSelectionAnchor selection, RewriteSelection? source, CancellationToken token)
    {
        if (currentParagraph is not { } snapshot || currentTarget is not { } target || selection.Field != snapshot.Field ||
            selection.Field != target.Field || selection.Revision != snapshot.Revision || !CanInspectTarget(target) ||
            !AllowsFeature(ManagedFeature.Ai | ManagedFeature.Rewrite) ||
            source is not null && (source.Snapshot.Field != selection.Field || source.Snapshot.Revision != selection.Revision))
            return null;

        var settings = writingSnapshot;
        var access = Volatile.Read(ref workAccess);
        if (!settings.Preferences.Options.Tone)
            return null;

        var result = await Task.Run(() =>
        {
            if (token.IsCancellationRequested || !ReferenceEquals(access, Volatile.Read(ref workAccess)) ||
                !ReferenceEquals(settings, Volatile.Read(ref writingSnapshot)))
                return null;
            string? selected = source?.Passage ?? RewriteSelection.ReadSelectedText(snapshot, SelectionTone.ReadLimit);
            if (selected is null || selected.Length > SelectionTone.ReadLimit ||
                token.IsCancellationRequested || ContentRedaction.Apply(selected, access.Redact).Ranges.Length > 0)
                return null;
            return CheckSelectionTone(selected, snapshot, settings.Preferences);
        }, token);

        bool current = false;
        focusMonitor.UseCurrentRevision(selection.Revision, () => current = true);
        return (current || source is not null) && !token.IsCancellationRequested && ReferenceEquals(settings, writingSnapshot) &&
            ReferenceEquals(access, Volatile.Read(ref workAccess)) && CanInspectTarget(target) ? result : null;
    }

    private SelectionTone? CheckSelectionTone(string passage, FocusedParagraph snapshot, WritingPreferences prefs)
    {
        try { return SelectionTone.Analyze(passage, (ulong)snapshot.Revision, prefs); }
        catch (Exception error) when (error is InvalidOperationException or InvalidDataException or System.Text.Json.JsonException or
            DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or NotSupportedException)
        {
            trace?.Review("SelectionToneUnavailable", snapshot);
            return null;
        }
    }

    private async Task<SelectionPreviewContext?> CaptureSelectionPreview(WritingSelectionAnchor selection, CancellationToken token)
    {
        if (currentTarget is not { } target || currentParagraph is not { } snapshot ||
            snapshot.Field != selection.Field || target.Field != selection.Field ||
            snapshot.Revision != selection.Revision || !CanInspectTarget(target) ||
            !NativeEditHost.IsActive(snapshot) || !AllowsFeature(ManagedFeature.Ai | ManagedFeature.Rewrite))
            return null;

        var editPermitted = CaptureRewritePermission(target);
        var captured = await focusMonitor.CaptureSelectionAsync(snapshot, editPermitted, token);
        if (captured is not { } source || token.IsCancellationRequested || !editPermitted() ||
            !focusMonitor.IsCurrent(snapshot.Revision) || currentParagraph?.Revision != snapshot.Revision ||
            currentTarget?.Field != target.Field ||
            !CanInspectTarget(target) || !NativeEditHost.IsActive(snapshot))
            return null;

        var prefs = writingSnapshot.Preferences;
        var initialId = ChatGptForCorrection;
        var choices = initialId is null ? Array.Empty<AiChoice>() : AiChoices();
        AiChoice? choice = choices.FirstOrDefault();
        var clientId = initialId;
        int generation = accountGeneration;
        string locale = prefs.LanguageMode is "auto" or "en" ? prefs.Locale : prefs.LanguageMode;
        ulong revision = (ulong)snapshot.Revision;
        Task<SelectionTone?>? toneAnalysis = null;
        bool Permitted() => generation == accountGeneration && CanInspectTarget(target) &&
            AllowsFeature(ManagedFeature.Ai | ManagedFeature.Rewrite) &&
            (initialId is null || initialId == ChatGptForCorrection && choice is not null && CanUseChoice(choice));

        Task<SelectionTone?> DetectTone()
        {
            if (!prefs.Options.Tone || !Permitted() || !CanShareWritingSelection(source))
                return Task.FromResult<SelectionTone?>(null);
            return toneAnalysis ??= Task.Run(() => CheckSelectionTone(source.Passage, snapshot, prefs));
        }

        async Task<WritingPreview> Generate(SelectionAction action, WritingRequest options, Action<string>? reportDraft,
            CancellationToken token)
        {
            if (!Permitted()) return WritingPreview.Failed("policy_changed");
            if (!CanShareWritingSelection(source)) return WritingPreview.Failed("sensitive_passage");
            if (action == SelectionAction.Ask)
            {
                var plan = choice is null ? CreateChatPlan() : new ChatWindow.Plan(choice.Id, ChatGptSender(choice.Id, choice: choice));
                if (clientId is null || plan?.AccountId != clientId) return WritingPreview.Failed("chatgpt_sign_in");
                if (source.Passage.Length > DesktopChat.PassageLimit) return WritingPreview.Failed("selection_too_long");
                if (string.IsNullOrWhiteSpace(options.Instruction)) return WritingPreview.Failed("invalid_request");
                var chat = new DesktopChat();
                chat.Attach(new("Selection", source.Passage, revision));
                var answer = await chat.Send(plan.Send, locale, options.Instruction, token);
                token.ThrowIfCancellationRequested();
                if (!Permitted() || !CanShareWritingSelection(source)) return WritingPreview.Failed("policy_changed");
                return answer.Preview is { } reply
                    ? new WritingPreview([], string.Join("\n\n", reply.Alternatives)) { Model = answer.Model }
                    : WritingPreview.Failed(answer.Failure ?? "invalid_response");
            }
            if (clientId is null && LocalWriting.Supports(action))
                return await Task.Run(() => LocalWriting.Preview(source.Passage, revision, prefs, action), token);
            if (options.Tone == TonePreset.Diplomatic)
            {
                var local = await DetectTone().WaitAsync(token);
                if (!Permitted()) return WritingPreview.Failed("policy_changed");
                if (!CanShareWritingSelection(source)) return WritingPreview.Failed("sensitive_passage");
                if (local?.DiplomaticRewrite is { } rewrite)
                {
                    trace?.Review("SelectionToneLocalPreview", snapshot);
                    return new([new(1, source.Passage, prefs.Locale, [rewrite])], rewrite) { Model = "Local Rust engine" };
                }
            }
            if (options.Tone is not null && prefs.LanguageMode != "auto")
                options = options with { SourceLocale = WritingLanguages.Resolve(WritingLanguages.Base(locale), locale) };
            if (clientId is not null)
            {
                if (SelectionTabs.StreamsPreview(action))
                {
                    var policy = ChatGptCorrectionPolicy(clientId, choice);
                    string? model = choice?.Model ?? (options.TargetLocale is null ? writingModels.Rewrite : writingModels.Translation);
                    return await Task.Run(() => chatGpt.PreviewSelection(clientId, source.Passage, revision, locale,
                        prefs.Options.PersonalWords, options, policy, token, reportDraft, preferredModel: model), token);
                }
                var send = ChatGptSender(clientId, preferLuna: true, choice: choice);
                return await Task.Run(() => MultilingualWriting.Preview(source.Passage, revision, locale,
                    prefs.Options.PersonalWords, options, send, token), token);
            }
            return WritingPreview.Failed("chatgpt_sign_in");
        }

        trace?.Review("SelectionDropdownOpened", snapshot);
        Task<WritingPreview> CheckLocal() =>
            Permitted() && CanShareWritingSelection(source)
                ? Task.Run(() => LocalWriting.Preview(source.Passage, revision, prefs, SelectionAction.Improve))
                : Task.FromResult(WritingPreview.Failed("sensitive_passage"));

        return new(source, clientId is not null, Permitted, Generate, kind => trace?.Review(kind, snapshot),
            editPermitted, () =>
            {
                if (currentTarget?.Field != snapshot.Field) return;
                underline?.Update(null);
                focusMonitor.NotifyEditApplied();
            }, CheckLocal, (candidate, cancel) =>
                prefs.Options.Tone && Permitted() && candidate.Length <= SelectionTone.ReadLimit
                    ? Task.Run(() => CheckSelectionTone(candidate, snapshot, prefs), cancel)
                    : Task.FromResult<SelectionTone?>(null), AiLabel, choices, selected =>
            {
                choice = selected;
                clientId = selected.Id;
            });
    }
}
