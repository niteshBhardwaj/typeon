using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using TypeOn.Preferences;
using WritingAssistant.Engine;

namespace WritingAssistant;

public sealed partial class MainWindow
{
    private DraftLibrary draftLibrary = null!;
    private SavedDraft? savedDraft;
    private string? importedDraftName;
    private string editorBaseline = "";
    private string originalDraftText = "";
    private (string Text, string EditorText)? restoredDraft;
    private bool draftCommandRunning;
    private string? measuredText;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? draftMetricsTimer;

    private static readonly (string Title, string Text)[] DraftTemplates =
    [
        ("Email", "Subject:\n\nHi,\n\n\n\nThanks,"),
        ("Meeting notes", "Meeting\n\nDate and attendees\n\nAgenda\n\nDecisions\n\nAction items"),
        ("Article outline", "Working title\n\nOpening\n\nMain points\n\nConclusion")
    ];

    private void InitializeDraftLibrary(string preferencesPath)
    {
        draftLibrary = new(Path.Combine(preferencesPath, "drafts"));
        RefreshDraftLibraryControls(Sample.Text);
    }

    private void QuitTypeOnClick(object sender, RoutedEventArgs args) => RequestQuit();

    private Task PendingPreferenceSaves => Task.WhenAll(firstUseSave, appearanceWriter.Pending,
        reviewWriter.Pending, jumpWriter.Pending, dotWriter.Pending, floatingLauncher?.PendingSave ?? Task.CompletedTask);

    private async void RequestQuit()
    {
        // The desk remains interactive while storage is busy. A second setting
        // may start saving while a different file is being flushed.
        while (PendingPreferenceSaves is { IsCompletedSuccessfully: false } saves)
            await saves;
        if (quitting)
            return;
        if (draftCommandRunning)
        {
            OpenLauncherHome(LauncherDestination.Proofread);
            return;
        }
        if (HasUnsavedDraft)
        {
            if (!OpenLauncherHome(LauncherDestination.Proofread) ||
                launcherReview?.DeferUntilLauncherEntranceEnds(RequestQuit) == true)
                return;
            bool canQuit = false;
            await RunDraftCommand(async () => canQuit = await ResolveUnsavedDraft());
            if (!canQuit)
                return;
        }
        quitting = true;
        Close();
    }

    private bool HasUnsavedDraft => HasChanges(Sample.Text);

    private bool HasChanges(string text) => savedDraft is null && sharedDraft is null
        ? importedDraftName is not null || text.Length > 0
        : text != editorBaseline || restoredDraft is { } restore && restore.Text != originalDraftText;

    private void RefreshDraftLibraryControls(string text)
    {
        if (draftLibrary is null)
            return;
        string title = DraftTitle;
        DraftName.Text = HasChanges(text) ? $"{title} (unsaved)" : title;
        DraftVersions.IsEnabled = savedDraft?.Versions.Length > 1;
        SaveDraftButton.Content = sharedDraft is null ? "Save draft" : "Save shared changes";
        SaveDraftButton.IsEnabled = !draftCommandRunning && CanEditDraft;
        DraftOptions.IsEnabled = !draftCommandRunning;
        RefreshSharingControls();
        if (measuredText == text)
            return;
        draftMetricsTimer?.Stop();
        measuredText = text;
        DraftInsights.Visibility = measuredText.Length is > 0 and <= DraftLibrary.MaxLength ? Visibility.Visible : Visibility.Collapsed;
        if (measuredText.Length > DraftLibrary.MaxLength)
        {
            DocumentMetrics.Text = "This draft is too long to save or share. To keep it, split it into smaller drafts.";
            return;
        }
        if (text.Length <= 1024)
        {
            ShowDraftMetrics(DraftMetrics.Measure(text));
            return;
        }

        // Coalesce bursts of edits without queuing a new task per keystroke.
        if (draftMetricsTimer is null)
        {
            draftMetricsTimer = DispatcherQueue.CreateTimer();
            draftMetricsTimer.IsRepeating = false;
            draftMetricsTimer.Interval = TimeSpan.FromMilliseconds(120);
            draftMetricsTimer.Tick += async (_, _) =>
            {
                if (quitting || measuredText is not { Length: > 1024 and <= DraftLibrary.MaxLength } current)
                    return;
                var metrics = await Task.Run(() => DraftMetrics.Measure(current));
                if (!quitting && !preferenceLifetime.IsCancellationRequested && ReferenceEquals(measuredText, current))
                    ShowDraftMetrics(metrics);
            };
        }
        draftMetricsTimer.Start();
    }

    private void ShowDraftMetrics(DraftMetrics metrics)
    {
        int minutes = Math.Max(1, (metrics.Words + 199) / 200);
        ReadingEstimate.Text = metrics.Words == 0 ? "Start writing to estimate reading time." :
            $"About {minutes:N0} {(minutes == 1 ? "minute" : "minutes")} to read at 200 words per minute.";
        DocumentMetrics.Text = $"{metrics.Words:N0} {(metrics.Words == 1 ? "word" : "words")}  ·  " +
            $"{metrics.Characters:N0} {(metrics.Characters == 1 ? "character" : "characters")}  ·  " +
            $"{metrics.Paragraphs:N0} {(metrics.Paragraphs == 1 ? "paragraph" : "paragraphs")}";
    }

    private async void NewDraft(object sender, RoutedEventArgs args) => await RunDraftCommand(async () =>
    {
        if (await ResolveUnsavedDraft())
            ShowDraft("");
    });

    private async void StartDraftFromTemplate(object sender, RoutedEventArgs args) => await RunDraftCommand(async () =>
    {
        int selected = await ChooseDraftItem("Start from template", "Template", "Create", DraftTemplates.Select(item => item.Title).ToArray());
        if (selected >= 0 && await ResolveUnsavedDraft())
            ShowDraft(DraftTemplates[selected].Text, title: DraftTemplates[selected].Title);
    });

    private async void SaveDraft(object sender, RoutedEventArgs args) => await RunDraftCommand(async () => await SaveCurrentDraft());

    private async void SaveCopyOfDraft(object sender, RoutedEventArgs args) =>
        await RunDraftCommand(async () => await SaveCurrentDraft(saveCopy: true));

    private async void OpenSavedDraft(object sender, RoutedEventArgs args) => await RunDraftCommand(async () =>
    {
        var library = await Task.Run(() =>
        {
            var drafts = draftLibrary.List(out int unavailable);
            return (Drafts: drafts, Unavailable: unavailable);
        });
        if (library.Drafts.Count == 0)
        {
            DocumentStatus.Text = library.Unavailable > 0 ? "The saved drafts could not be opened." : "You don’t have any saved drafts yet.";
            return;
        }
        var selected = await ChooseDraftItem("Open saved draft", "Draft", "Open",
            library.Drafts.Select(draft => $"{draft.Title}  ·  {draft.Current.SavedAt.ToLocalTime():g}").ToArray(),
            library.Unavailable == 0 ? null : $"{library.Unavailable} saved drafts could not be opened.");
        if (selected < 0 || !await ResolveUnsavedDraft())
            return;
        var draft = await Task.Run(() => draftLibrary.Read(library.Drafts[selected].Id));
        if (draft is null)
            throw new InvalidDataException("That draft is no longer available.");
        ShowDraft(draft.Current.Text, draft);
        DocumentStatus.Text = $"Version {draft.Current.Number} · Saved on this PC";
    });

    private async void OpenDraftVersions(object sender, RoutedEventArgs args) => await RunDraftCommand(async () =>
    {
        if (savedDraft is not { } draft || !await ResolveUnsavedDraft())
            return;
        var latest = await Task.Run(() => draftLibrary.Read(draft.Id));
        if (latest is null || latest.Current.Number != savedDraft?.Current.Number)
            throw new InvalidDataException("This draft was changed elsewhere. Reopen it to see the latest history.");
        var earlier = latest.Versions.SkipLast(1).Reverse().ToArray();
        if (earlier.Length == 0)
            return;
        int selected = await ChooseDraftItem("Version history", "Earlier version", "Restore to editor",
            earlier.Select(version => $"Version {version.Number}  ·  {version.SavedAt.ToLocalTime():g}").ToArray(),
            "Save the draft to keep the restored text as a new version.");
        if (selected < 0)
            return;
        ShowDraft(latest.Current.Text, latest);
        SetDraftText(earlier[selected].Text);
        restoredDraft = (earlier[selected].Text, Sample.Text);
        DocumentStatus.Text = $"Restored version {earlier[selected].Number} to the editor.";
    });

    private async void ImportDraft(object sender, RoutedEventArgs args) => await RunDraftCommand(async () =>
    {
        var picker = new FileOpenPicker(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(WritingSurfaceHandle));
        picker.FileTypeFilter.Add(".txt");
        var file = await picker.PickSingleFileAsync();
        if (file is null)
            return;
        string imported = await Task.Run(() => DraftLibrary.Import(file.Path));
        if (await ResolveUnsavedDraft())
        {
            ShowDraft(imported, title: Path.GetFileNameWithoutExtension(file.Path));
            DocumentStatus.Text = "Text imported. Save draft to add it to this PC’s library.";
        }
    });

    private async void ExportDraft(object sender, RoutedEventArgs args) => await RunDraftCommand(async () =>
    {
        if (sharedDraft is not null)
            return;
        string contents = CurrentDraftText();
        DraftLibrary.ValidateText(contents);
        var picker = new FileSavePicker(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(WritingSurfaceHandle));
        picker.FileTypeChoices.Add("Text file", [".txt"]);
        string title = savedDraft?.Title ?? importedDraftName ?? "TypeOn draft";
        string fileName = string.Join("_", title.Split(Path.GetInvalidFileNameChars())).Trim().TrimEnd('.');
        picker.SuggestedFileName = fileName.Length > 0 ? fileName : "TypeOn draft";
        var file = await picker.PickSaveFileAsync();
        if (file is null)
            return;
        await Task.Run(() => DraftLibrary.Export(file.Path, contents));
        DocumentStatus.Text = "Draft exported as a text file.";
    });

    private async Task<bool> SaveCurrentDraft(bool saveCopy = false)
    {
        if (sharedDraft is not null)
            return !saveCopy && await SaveSharedDraft();
        var basis = saveCopy ? null : savedDraft;
        string? title = basis?.Title;
        if (title is null)
        {
            string suggestion = saveCopy && savedDraft is not null ? savedDraft.Title + " copy" : importedDraftName ?? "";
            var input = new TextBox { Header = "Draft title", MaxLength = DraftLibrary.MaxTitleLength };
            input.Text = suggestion[..Math.Min(suggestion.Length, DraftLibrary.MaxTitleLength)];
            var dialog = DraftDialog(saveCopy ? "Save a copy" : "Save draft", "Save", input);
            dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(input.Text);
            input.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(input.Text);
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                return false;
            title = input.Text;
        }
        string text = CurrentDraftText();
        var saved = await Task.Run(() => draftLibrary.Save(title, text, basis));
        bool changedIdentity = savedDraft?.Id != saved.Id;
        savedDraft = saved;
        importedDraftName = null;
        editorBaseline = Sample.Text;
        originalDraftText = saved.Current.Text;
        restoredDraft = null;
        if (changedIdentity)
            InvalidateDraftChecks();
        DocumentStatus.Text = $"Version {saved.Current.Number} · Saved on this PC";
        return true;
    }

    private string CurrentDraftText()
    {
        if (restoredDraft is { } restored && Sample.Text == restored.EditorText)
            return restored.Text;
        if (restoredDraft is null && Sample.Text == editorBaseline)
            return originalDraftText;
        string source = restoredDraft?.Text ?? originalDraftText;
        int index = source.IndexOfAny(['\r', '\n']);
        string ending = index < 0 ? "\r\n" : source[index] == '\n' ? "\n" :
            source.AsSpan(index).StartsWith("\r\n") ? "\r\n" : "\r";
        return Sample.Text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", ending);
    }

    private async Task<bool> ResolveUnsavedDraft()
    {
        if (!HasUnsavedDraft)
            return true;
        var dialog = DraftDialog("Save changes to this draft?", "Save",
            new TextBlock { Text = DraftTitle, TextWrapping = TextWrapping.Wrap });
        dialog.SecondaryButtonText = "Discard changes";
        var result = await dialog.ShowAsync();
        return result == ContentDialogResult.Secondary ||
            result == ContentDialogResult.Primary && await SaveCurrentDraft();
    }

    private async Task<int> ChooseDraftItem(string title, string label, string action, string[] items, string? message = null)
    {
        var picker = new ComboBox
        {
            Header = label, ItemsSource = items, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var content = new StackPanel { Spacing = 10 };
        if (message is not null)
            content.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        content.Children.Add(picker);
        return await DraftDialog(title, action, content).ShowAsync() == ContentDialogResult.Primary ? picker.SelectedIndex : -1;
    }

    private ContentDialog DraftDialog(string title, string primary, UIElement content) => WorkspaceLayout.ThemeDialog(WorkspaceRoot, new()
    {
        Title = title, Content = content,
        PrimaryButtonText = primary, CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary
    });

    private string DraftTitle => sharedDraft?.Info.Title ?? savedDraft?.Title ?? importedDraftName ?? "Untitled draft";

    private void ShowDraft(string text, SavedDraft? draft = null, string? title = null, SharedDraft? shared = null)
    {
        savedDraft = draft;
        sharedDraft = shared;
        restoredDraft = null;
        importedDraftName = title;
        DocumentStatus.Text = "";
        SetDraftText(text);
        editorBaseline = Sample.Text;
        originalDraftText = text;
        Sample.IsReadOnly = draftCommandRunning || !CanEditDraft;
    }

    private void SetDraftText(string text)
    {
        recheckAfterEdit = false;
        Sample.Text = text;
        Sample.Select(0, 0);
        Sample.ClearUndoRedoHistory();
        observedDraft = Sample.Text;
        InvalidateDraftChecks();
    }

    private void InvalidateDraftChecks()
    {
        revision++;
        ResetSampleAnalysis();
        ScheduleLiveCheck();
        InvalidateInference();
    }

    private async Task RunDraftCommand(Func<Task> command)
    {
        if (draftCommandRunning)
            return;
        draftCommandRunning = true;
        Sample.IsReadOnly = true;
        RefreshDraftControls();
        UpdateInferenceControls();
        try
        {
            await command();
        }
        catch (InvalidDataException error)
        {
            DocumentStatus.Text = error.Message;
        }
        catch (Exception error) when (IsPreferenceError(error) || error is InvalidOperationException)
        {
            DocumentStatus.Text = "TypeOn couldn’t complete that draft action. Check that the file is available and try again.";
        }
        finally
        {
            draftCommandRunning = false;
            Sample.IsReadOnly = !CanEditDraft;
            RefreshDraftControls();
            UpdateInferenceControls();
        }
    }
}
