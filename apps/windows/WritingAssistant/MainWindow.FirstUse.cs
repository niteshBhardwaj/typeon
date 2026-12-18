using System.ComponentModel;
using System.Diagnostics;
using Microsoft.UI.Xaml;
using TypeOn.Preferences;
using WritingAssistant.Focus;

namespace WritingAssistant;

public sealed partial class MainWindow
{
    private const string PracticeDraft = "Please attach teh invoice. The files is ready.";
    private string firstUseStatePath = "";
    private Task firstUseSave = Task.CompletedTask;

    private bool InitializeFirstUse(string preferencesDirectory)
    {
        firstUseStatePath = Path.Combine(preferencesDirectory, "first-use.json");
        try
        {
            var state = PreferenceFiles.Read<FirstUseState>(firstUseStatePath);
            if (state is null)
            {
                // Reuse the familiar workspace for profiles already running TypeOn.
                bool established = Directory.Exists(preferencesDirectory) &&
                    Directory.EnumerateFileSystemEntries(preferencesDirectory).Any();
                state = new(established);
                PreferenceFiles.Save(firstUseStatePath, state);
            }
            return !state.Finished;
        }
        catch (Exception error) when (IsPreferenceError(error))
        {
            trace?.Policy("FirstUseStateUnavailable", error.GetType().Name);
            return false;
        }
    }

    private async void TryFirstUseSample(object sender, RoutedEventArgs args)
    {
        FinishFirstUse(sender, args);
        if (await LoadPracticeDraft())
            trace?.Policy("FirstUseSample", "loaded");
    }

    internal void OpenWritingDesk() => OpenLauncherHome(welcomePending ? LauncherDestination.GetStarted : LauncherDestination.Proofread);

    private void FinishFirstUse(object sender, RoutedEventArgs args)
    {
        if (welcomePending)
            firstUseSave = SaveFirstUseCompletion();
        welcomePending = false;
        ShowDesktopPage(LauncherDestination.Proofread);
        WorkspaceLayout.FocusAfterLayout(Sample, () => ProofreadPage.Visibility == Visibility.Visible);
    }

    private async Task SaveFirstUseCompletion()
    {
        try
        {
            await Task.Run(() => PreferenceFiles.Save(firstUseStatePath, new FirstUseState(true)));
            trace?.Policy("FirstUseFinished", "saved");
        }
        catch (Exception error) when (IsPreferenceError(error))
        {
            trace?.Policy("FirstUseStateUnavailable", error.GetType().Name);
        }
    }

    private async void OpenFirstUseNotepad(object sender, RoutedEventArgs args)
    {
        if (quitting || !FirstUseNotepadButton.IsEnabled)
            return;
        bool Allowed() => CanInspectApps && ManagedAppAllowed("notepad") && !LocallyExcluded("notepad");
        const string restricted = "Review checking and app exclusions under Privacy and apps to use TypeOn in Notepad.";
        if (!Allowed())
        {
            ShowNotepadStatus(restricted);
            return;
        }

        FirstUseNotepadButton.IsEnabled = false;
        ShowNotepadStatus("Opening the Notepad sample…");
        try
        {
            string file = await Task.Run(() =>
            {
                string folder = Path.Combine(Path.GetTempPath(), "TypeOn", Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, "TypeOn practice sample.txt");
                File.WriteAllText(path, PracticeDraft + "\r\nKeep this sentence unchanged.");
                return path;
            });
            if (quitting || FirstUsePage.Visibility != Visibility.Visible || !Allowed())
            {
                if (!quitting)
                    ShowNotepadStatus(Allowed() ? "Sample canceled." : restricted);
                await Task.Run(() => File.Delete(file));
                return;
            }
            bool opened = await Task.Run(() =>
            {
                var launch = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "notepad.exe")) { UseShellExecute = false };
                launch.ArgumentList.Add(file);
                using var editor = Process.Start(launch);
                return editor is not null;
            });
            if (quitting) return;
            if (!opened)
            {
                ShowNotepadStatus("TypeOn couldn’t open Notepad. Open it and type the sample to try review.");
                return;
            }
            ShowNotepadStatus("Practice file opened. Switch back to TypeOn when you’re ready.");
            trace?.Policy("FirstUseNotepad", "opened");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        {
            if (quitting) return;
            ShowNotepadStatus("TypeOn couldn’t open Notepad. Open it and type the sample to try review.");
            trace?.Policy("FirstUseNotepadUnavailable", error.GetType().Name);
        }
        finally
        {
            if (!quitting) FirstUseNotepadButton.IsEnabled = true;
        }
    }

    private void ShowNotepadStatus(string text)
    {
        FirstUseNotepadStatus.Text = text;
        FirstUseNotepadStatus.Visibility = Visibility.Visible;
    }

    private sealed record FirstUseState(bool Finished);
}
