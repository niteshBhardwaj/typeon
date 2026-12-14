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
        try
        {
            PreferenceFiles.Save(firstUseStatePath, new FirstUseState(true));
            trace?.Policy("FirstUseFinished", "saved");
        }
        catch (Exception error) when (IsPreferenceError(error))
        {
            trace?.Policy("FirstUseStateUnavailable", error.GetType().Name);
        }
        welcomePending = false;
        ShowDesktopPage(LauncherDestination.Proofread);
        WorkspaceLayout.FocusAfterLayout(Sample, () => ProofreadPage.Visibility == Visibility.Visible);
    }

    private void OpenFirstUseNotepad(object sender, RoutedEventArgs args)
    {
        if (!CanInspectApps || !ManagedAppAllowed("notepad") || AllowedExclusions().Any(name =>
            AppExclusions.ExecutableName(name).Equals("notepad", StringComparison.OrdinalIgnoreCase)))
        {
            ShowNotepadStatus("Review checking and app exclusions under Privacy and apps to use TypeOn in Notepad.");
            return;
        }

        try
        {
            string folder = Path.Combine(Path.GetTempPath(), "TypeOn", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            string file = Path.Combine(folder, "TypeOn practice sample.txt");
            File.WriteAllText(file, PracticeDraft + "\r\nKeep this sentence unchanged.");
            var launch = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "notepad.exe")) { UseShellExecute = true };
            launch.ArgumentList.Add(file);
            using var editor = Process.Start(launch);
            if (editor is null)
            {
                ShowNotepadStatus("TypeOn couldn’t open Notepad. Open it and type the sample to try review.");
                return;
            }
            ShowNotepadStatus("Practice file opened. Switch back to TypeOn when you’re ready.");
            trace?.Policy("FirstUseNotepad", "opened");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        {
            ShowNotepadStatus("TypeOn couldn’t open Notepad. Open it and type the sample to try review.");
            trace?.Policy("FirstUseNotepadUnavailable", error.GetType().Name);
        }
    }

    private void ShowNotepadStatus(string text)
    {
        FirstUseNotepadStatus.Text = text;
        FirstUseNotepadStatus.Visibility = Visibility.Visible;
    }

    private sealed record FirstUseState(bool Finished);
}
