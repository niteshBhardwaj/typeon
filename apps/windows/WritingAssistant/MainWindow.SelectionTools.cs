using Microsoft.UI.Xaml;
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
                selectionTools = new(CaptureSelectionPreview, reviewTaskbarForQa, trace is { } diagnostics ? diagnostics.Selection : null);
                selectionTools.SetTheme(WorkspaceRoot.ActualTheme == ElementTheme.Dark);
                WorkspaceRoot.ActualThemeChanged += (_, _) =>
                    selectionTools?.SetTheme(WorkspaceRoot.ActualTheme == ElementTheme.Dark);
            }
            selectionTools.UpdateAnchor(selection);
        });
    }

    private SelectionPreviewContext? CaptureSelectionPreview(WritingSelectionAnchor selection)
    {
        if (currentTarget is not { } target || currentParagraph is not { } snapshot ||
            snapshot.Field != selection.Field || target.Field != selection.Field ||
            snapshot.Revision != selection.Revision || !CanInspectTarget(target) ||
            !NativeEditHost.IsActive(snapshot) || !AllowsFeature(ManagedFeature.Ai | ManagedFeature.Rewrite))
            return null;

        RewriteSelection? captured = null;
        focusMonitor.UseCurrentRevision(snapshot.Revision, () => captured = RewriteSelection.CaptureWritingSelection(snapshot));
        if (captured is not { } source)
            return null;

        var prefs = writingSnapshot.Preferences;
        var account = profiles?.Active;
        var clientId = ChatGptForCorrection;
        if (clientId is not null)
            PrepareChatGptWriting(clientId);
        int generation = accountGeneration;
        string locale = prefs.LanguageMode is "auto" or "en" ? prefs.Locale : prefs.LanguageMode;
        bool Permitted() => generation == accountGeneration && CanInspectTarget(target) &&
            AllowsFeature(ManagedFeature.Ai | ManagedFeature.Rewrite) &&
            (clientId is null || clientId == ChatGptForCorrection);

        async Task<WritingPreview> Generate(SelectionAction action, WritingRequest options, Action<string>? reportDraft,
            CancellationToken token)
        {
            if (!Permitted()) return WritingPreview.Failed("policy_changed");
            if (!CanShareWritingSelection(source)) return WritingPreview.Failed("sensitive_passage");
            ulong revision = (ulong)snapshot.Revision;
            if (clientId is not null)
            {
                if (action is SelectionAction.Improve or SelectionAction.Rephrase or SelectionAction.Translate)
                {
                    var policy = ChatGptCorrectionPolicy(clientId);
                    return await Task.Run(() => chatGpt.PreviewSelection(clientId, source.Passage, revision, locale,
                        prefs.Options.PersonalWords, options, policy, token, reportDraft), token);
                }
                var send = ChatGptSender(clientId);
                return await Task.Run(() => MultilingualWriting.Preview(source.Passage, revision, locale,
                    prefs.Options.PersonalWords, options, send, token), token);
            }
            if (account is null) return WritingPreview.Failed("chatgpt_sign_in");
            string key = ReadKey(account);
            return await Task.Run(() => new MultilingualWriting(inference).Preview(account, key, source.Passage,
                revision, locale, prefs.Options.PersonalWords, options, token), token);
        }

        trace?.Review("SelectionDropdownOpened", snapshot);
        return new(source, clientId is not null, Permitted, Generate, kind => trace?.Review(kind, snapshot));
    }
}
