using Microsoft.UI.Xaml;
using TypeOn.Inference;
using TypeOn.Preferences;
using WritingAssistant.Engine;

namespace WritingAssistant;

public sealed partial class MainWindow
{
    private string workspaceBase = "";
    private Workspace? workspace;
    private WorkspaceWindow? workspaceWindow;

    private void InitializeWorkspace(string preferencesPath)
    {
        workspaceBase = Path.Combine(preferencesPath, "workspaces");
        OpenWorkspaceStore(showError: false);
    }

    private bool OpenWorkspaceStore(bool showError)
    {
        if (!AllowsFeature(ManagedFeature.WorkspaceAgents))
        {
            if (showError)
                WorkspaceStatus.Text = "Your work policy disables workspace agents.";
            return false;
        }
        if (workspace is not null)
            return true;
        try
        {
            var queue = DispatcherQueue;
            var opened = new Workspace(WorkspaceDirectory());
            workspace = opened;
            opened.ReadyForApproval += job => queue.TryEnqueue(() =>
            {
                if (ReferenceEquals(workspace, opened) && opened.Snapshot.Jobs.Any(item => item.Id == job.Id &&
                    item.State == WorkspaceJobState.AwaitingApproval))
                    tray?.Notify("Workspace task ready", "Open TypeOn Workspace to review and approve the result.");
            });
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            if (showError)
                WorkspaceStatus.Text = "TypeOn couldn’t open the workspace. Check whether it’s open in another instance.";
            return false;
        }
    }

    private void OpenWorkspaceButton(object sender, RoutedEventArgs args) => OpenWorkspace();

    internal void OpenWorkspace()
    {
        if (!OpenWorkspaceStore(showError: true))
        {
            Activate();
            return;
        }
        WorkspaceStatus.Text = "";
        if (workspaceWindow is not { } window)
        {
            window = new WorkspaceWindow(workspace!, () => OpenChat(), WorkspaceSavedVoice(), OpenConnectedTools, OpenMailReview);
            workspaceWindow = window;
            window.Closed += (_, _) => { if (ReferenceEquals(workspaceWindow, window)) workspaceWindow = null; };
        }
        window.Activate();
        SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(window));
    }

    private string WorkspaceDirectory() => Path.Combine(workspaceBase,
        profiles?.Active is { } account ? PreferenceProfiles.ProfileId(account) : "local");

    private Window? OpenMailReview()
    {
        if (!AllowsFeature(ManagedFeature.WorkspaceAgents)) return null;
        int generation = accountGeneration;
        try
        {
            return new LocalMailReviewWindow(WorkspaceDirectory(),
                () => generation == accountGeneration && AllowsFeature(ManagedFeature.WorkspaceAgents) &&
                    workspace?.Snapshot.Enabled == true,
                IsPreferenceError);
        }
        catch (Exception error) when (IsPreferenceError(error)) { return null; }
    }

    private Window? OpenConnectedTools()
    {
        if (profiles?.Active is not { } account || !AllowsFeature(ManagedFeature.WorkspaceAgents))
            return null;
        int generation = accountGeneration;
        try
        {
            return new WorkspaceConnectorsWindow(account, ReadKey(account),
                () => generation == accountGeneration && AllowsFeature(ManagedFeature.WorkspaceAgents) &&
                    workspace?.Snapshot.Enabled == true,
                text => ContentRedaction.Apply(text, Volatile.Read(ref workAccess).Redact).Ranges.Length != 0,
                IsPreferenceError);
        }
        catch (Exception error) when (IsPreferenceError(error)) { return null; }
    }

    private WorkspaceVoice? WorkspaceSavedVoice()
    {
        if (profiles?.Active is not { } account || !AllowsFeature(ManagedFeature.Ai | ManagedFeature.Rewrite))
            return null;
        int generation = accountGeneration;
        string locale = writingSnapshot.Preferences.Locale;
        var rewrite = new ParagraphRewrite(inference);
        return new WorkspaceVoice(async (text, revision, message, token) =>
        {
            if (!CanUseVoice())
                return new([], "voice_not_allowed");
            try
            {
                string key = ReadKey(account);
                var access = await voiceClient.Read(account, key, token);
                if (!CanUseVoice() || access?.Enabled != true)
                    return new([], "voice_not_allowed");
                if (access.Profile is not { } profile)
                    return new([], "voice_missing");
                if (ContentRedaction.Apply(text, Volatile.Read(ref workAccess).Redact).Intersects(0, text.Length))
                    return new([], "sensitive_passage");
                var selection = new VoiceSelection(profile.Revision, message ? VoiceAudience.Message : VoiceAudience.Document);
                return await rewrite.Preview(account, key, text, revision, locale,
                    message ? RewriteStyle.PersonalMessage : RewriteStyle.PersonalDocument, null, token, selection);
            }
            catch (Exception error) when (!token.IsCancellationRequested && IsPreferenceError(error))
            {
                return new([], "voice_unavailable");
            }
        }, async (selection, token) =>
        {
            try
            {
                return CanUseVoice() &&
                    await voiceClient.Read(account, ReadKey(account), token) is { Enabled: true, Profile: { } profile } &&
                    CanUseVoice() && profile.Revision == selection.Revision;
            }
            catch (Exception error) when (!token.IsCancellationRequested && IsPreferenceError(error))
            {
                return false;
            }
        });

        bool CanUseVoice() => generation == accountGeneration &&
            AllowsFeature(ManagedFeature.WorkspaceAgents | ManagedFeature.Ai | ManagedFeature.Rewrite);
    }

    private void StopWorkspace()
    {
        workspaceWindow?.Close();
        workspace?.Dispose();
        workspace = null;
    }

    private void SwitchWorkspaceProfile()
    {
        StopWorkspace();
        OpenWorkspaceStore(showError: false);
    }
}
