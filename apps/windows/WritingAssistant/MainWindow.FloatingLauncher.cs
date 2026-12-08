using System.ComponentModel;
using System.Diagnostics;
using Microsoft.UI.Xaml;

namespace WritingAssistant;

public sealed partial class MainWindow
{
    private FloatingLauncher? floatingLauncher;
    private bool FloatingLauncherActive => floatingLauncher is { Enabled: true } && !EdgeToggle.IsOn;

    private void InitializeFloatingLauncher(string preferencesPath)
    {
        try
        {
            floatingLauncher = new(Path.Combine(preferencesPath, "floating-launcher.json"), OpenFloatingReview,
                ShowFloatingWorkspace, () => OpenChat(), () =>
                {
                    if (CanCheck) StartPause();
                    else ResumeChecking();
                }, trace is null ? null : (kind, detail) => trace.Policy(kind, detail), reviewTaskbarForQa);
        }
        catch (Win32Exception error)
        {
            trace?.Policy("FloatingLauncherUnavailable", error.GetType().Name);
            FloatingLauncherToggle.IsEnabled = false;
            return;
        }
        FloatingLauncherToggle.IsOn = floatingLauncher.Enabled;
        FloatingLauncherToggle.Toggled += (_, _) =>
        {
            floatingLauncher.SetEnabled(FloatingLauncherToggle.IsOn);
            RefreshLauncherMode();
        };
        WorkspaceRoot.ActualThemeChanged += (_, _) => RefreshLauncherTheme();
        RefreshLauncherTheme();
    }

    private void RefreshLauncherTheme() => floatingLauncher?.SetTheme(WorkspaceRoot.ActualTheme == ElementTheme.Dark);

    private void RefreshLauncherMode()
    {
        badge?.SetAtEdge(EdgeToggle.IsOn);
        badge?.Update(FloatingLauncherActive ? null : currentTarget);
        floatingLauncher?.SetVisible(FloatingLauncherActive && !workspaceHasFocus);
        UpdateBadgePosition();
        UpdateFloatingLauncher();
    }

    private void UpdateFloatingLauncher()
    {
        if (floatingLauncher is null)
            return;
        bool canReview = currentTarget is { } active && CanInspectTarget(active) &&
            FloatingLauncher.IsForeground(active.Field.Window.Handle) && candidate?.Snapshot.Field == active.Field;
        int? count = null;
        if (currentTarget is { } target && CanInspectTarget(target) && FloatingLauncher.IsForeground(target.Field.Window.Handle))
        {
            floatingLauncher.SetEditorBounds(target.Executable.Equals("notepad", StringComparison.OrdinalIgnoreCase) ? target.Bounds : null);
            count = markedNotepadDocument is { } marks && marks.Document.Field == target.Field ? marks.Count :
                canReview && candidate is { } current && (!ChecksNotepadDocument(current.Snapshot, target) ||
                    notepadParagraphCountRevision == current.Snapshot.Revision) ? current.Suggestions.Length : null;
        }
        floatingLauncher.Update(CanInspectApps, canReview, count);
    }

    private void OpenFloatingReview()
    {
        long input = Stopwatch.GetTimestamp();
        CancelNotepadIssueJump();
        pendingDocumentShortcut = null;
        if (currentTarget is { } target && CanInspectTarget(target) && FloatingLauncher.IsForeground(target.Field.Window.Handle) &&
            !RefreshNotepadReview())
            TryOpenReview("FloatingLauncher", target, input);
    }
}
