using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage;
using WritingAssistant.Engine;

namespace WritingAssistant;

internal sealed class WorkspaceWindow : LauncherToolWindow
{
    private readonly Workspace workspace;
    private readonly CancellationTokenSource closing = new();
    private readonly StackPanel page = WorkspaceLayout.ToolPage();
    private readonly StackPanel body = new() { Spacing = 10 };
    private readonly ToggleSwitch enabled = new() { Header = "Enable workspace" };
    private readonly ComboBox agent = new() { Header = "Task type", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox notes = new()
    {
        Header = "Task text", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxLength = Workspace.TaskTextLimit,
        MinHeight = 55, MaxHeight = 95,
    };
    private readonly ListBox attachments = new() { MaxHeight = 86, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock attachmentScope = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBox attachmentPreview = Preview("Attachment preview", 68);
    private readonly Button add = new() { Content = "Add files" };
    private readonly Button paste = new() { Content = "Paste files" };
    private readonly Button remove = new() { Content = "Remove selected" };
    private readonly Button start = new() { Content = "Start task" };
    private readonly Button pause = new() { Content = "Pause task" };
    private readonly Button resume = new() { Content = "Resume task" };
    private readonly Button cancel = new() { Content = "Cancel task" };
    private readonly Button approve = new() { Content = "Approve result" };
    private readonly Button clear = new() { Content = "Clear finished tasks" };
    private readonly ComboBox recent = new() { Header = "Recent tasks", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock taskStatus = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBox result = Preview("Task result", 115);
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private WorkspaceAttachment[] renderedFiles = [];
    private WorkspaceJob[] renderedJobs = [];
    private bool importing;
    private bool saving;
    private int refreshPending;
    private bool updating;
    private bool closed;
    private readonly Dictionary<WritingAgent, WritingAgentWindow> writingAgentsOpen = new();
    private LauncherToolWindow? connectedTools;
    private LauncherToolWindow? mailReview;

    public WorkspaceWindow(Workspace workspace, Action openChat, WorkspaceVoice? voice, Func<LauncherToolWindow?> openConnected,
        Func<LauncherToolWindow?> openMailReview, Action<LauncherToolWindow> present)
    {
        this.workspace = workspace;
        Title = "TypeOn Workspace";
        Content = WorkspaceLayout.Scroll(page);
        page.Children.Add(WorkspaceLayout.Heading("Writing workspace"));
        WorkspaceLayout.CollapseWhenEmpty(status);
        page.Children.Add(WorkspaceLayout.Card(null,
            WorkspaceLayout.Note("Tasks and their history are saved in this device's TypeOn profile and can resume after restart. Add only files you want the workspace to use. Review results before approval and clear finished tasks to remove their history."),
            enabled, status));
        page.Children.Add(body);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(taskStatus, AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(taskStatus, "WorkspaceTaskStatus");
        AutomationProperties.SetName(attachments, "Attachments");
        var chat = new Button { Content = "Open chat" };
        chat.Click += (_, _) => openChat();
        var writingAgents = new ComboBox { Header = "Writing agent", MinWidth = 170 };
        writingAgents.ItemsSource = Enum.GetValues<WritingAgent>().Select(WritingAgentWindow.Label).ToArray();
        writingAgents.SelectedIndex = 0;
        var openAgent = new Button { Content = "Open agent", VerticalAlignment = VerticalAlignment.Bottom };
        openAgent.Click += (_, _) =>
        {
            if (closed || !workspace.Snapshot.Enabled)
                return;
            var kind = (WritingAgent)writingAgents.SelectedIndex;
            if (!writingAgentsOpen.TryGetValue(kind, out var window))
            {
                window = new WritingAgentWindow(kind, () => !closed && workspace.Snapshot.Enabled, voice);
                writingAgentsOpen.Add(kind, window);
                window.Closed += (_, _) => writingAgentsOpen.Remove(kind);
            }
            present(window);
        };
        var connectors = new Button { Content = "Connected agents" };
        connectors.Click += (_, _) =>
        {
            if (closed || !workspace.Snapshot.Enabled) return;
            if (connectedTools is null)
            {
                connectedTools = openConnected();
                if (connectedTools is null)
                {
                    status.Text = "A signed-in account with workspace access is required for connected agents.";
                    return;
                }
                connectedTools.Closed += (_, _) => connectedTools = null;
            }
            status.Text = "";
            present(connectedTools);
        };
        var mail = new Button { Content = "Mail review" };
        mail.Click += (_, _) =>
        {
            if (closed || !workspace.Snapshot.Enabled) return;
            if (mailReview is null)
            {
                mailReview = openMailReview();
                if (mailReview is null)
                {
                    status.Text = "TypeOn couldn’t open mail review for this profile.";
                    return;
                }
                mailReview.Closed += (_, _) => mailReview = null;
            }
            status.Text = "";
            present(mailReview);
        };
        body.Children.Add(WorkspaceLayout.Card("Workspace tools", WorkspaceLayout.Actions(writingAgents, openAgent),
            WorkspaceLayout.Actions(chat, mail, connectors)));
        agent.ItemsSource = new[] { "Writing brief", "Document outline" };
        agent.SelectedIndex = 0;

        var dropZone = new StackPanel { AllowDrop = true, Spacing = 8 };
        dropZone.Children.Add(new TextBlock { Text = "Attachments · Drop up to 4 UTF-8 TXT, MD or DOCX files here.",
            TextWrapping = TextWrapping.Wrap });
        dropZone.Children.Add(WorkspaceLayout.Actions(add, paste, remove));
        dropZone.Children.Add(attachments);
        dropZone.Children.Add(attachmentScope);
        dropZone.Children.Add(attachmentPreview);
        dropZone.DragOver += (_, args) =>
        {
            args.AcceptedOperation = !importing && args.DataView.Contains(StandardDataFormats.StorageItems)
                ? DataPackageOperation.Copy : DataPackageOperation.None;
        };
        dropZone.Drop += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try { await ImportFrom(args.DataView); }
            finally { deferral.Complete(); }
        };
        start.Style = WorkspaceLayout.Style("PagePrimaryButtonStyle");
        body.Children.Add(WorkspaceLayout.Card("Create a task",
            WorkspaceLayout.Note("Tasks run on this device using the text and files you add. They can continue after a restart."),
            agent, notes, dropZone, start));
        body.Children.Add(WorkspaceLayout.Card("Task history", recent, taskStatus, result,
            WorkspaceLayout.Actions(pause, resume, cancel, approve, clear)));

        enabled.Toggled += (_, _) =>
        {
            if (!updating)
            {
                bool requested = enabled.IsOn;
                Execute(() => workspace.SetEnabled(requested));
            }
        };
        add.Click += async (_, _) => await Pick();
        paste.Click += async (_, _) =>
        {
            try { await ImportFrom(Clipboard.GetContent()); }
            catch (System.Runtime.InteropServices.COMException) { status.Text = "TypeOn couldn’t access the clipboard."; }
        };
        remove.Click += (_, _) => ChangeAttachment();
        start.Click += (_, _) =>
        {
            var kind = (WorkspaceAgent)agent.SelectedIndex;
            string text = notes.Text;
            var files = renderedFiles.Select(item => item.Id).ToArray();
            Guid id = default;
            Execute(() => id = workspace.Create(kind, text, files), () =>
            {
                if (notes.Text == text) notes.Text = "";
                Refresh(id);
            });
        };
        pause.Click += (_, _) => JobAction(workspace.Pause);
        resume.Click += (_, _) => JobAction(workspace.Resume);
        cancel.Click += (_, _) => JobAction(workspace.Cancel);
        approve.Click += (_, _) => JobAction(workspace.Approve);
        clear.Click += async (_, _) =>
        {
            var dialog = new ContentDialog
            {
                XamlRoot = page.XamlRoot, Title = "Clear finished tasks?",
                Content = "This removes completed and cancelled tasks from this workspace.",
                PrimaryButtonText = "Clear finished tasks", CloseButtonText = "Keep tasks", DefaultButton = ContentDialogButton.Close,
            };
            if (await WorkspaceLayout.ThemeDialog(page, dialog).ShowAsync() == ContentDialogResult.Primary && !closed)
                Execute(() => workspace.ClearFinished());
        };
        attachments.SelectionChanged += (_, _) => { if (!updating) ShowAttachment(); };
        recent.SelectionChanged += (_, _) => { if (!updating) ShowJob(); };
        notes.TextChanged += (_, _) => RefreshButtons();
        page.Loaded += (_, _) => Place();
        workspace.Changed += RefreshFromWorker;
        workspace.Failed += ShowWorkerFailure;
        Closed += (_, _) =>
        {
            closed = true;
            CloseWritingAgents();
            workspace.Changed -= RefreshFromWorker;
            workspace.Failed -= ShowWorkerFailure;
            closing.Cancel();
        };
        Refresh();
        if (workspace.Failure is { } error)
            status.Text = error;
    }

    private void CloseWritingAgents()
    {
        CloseConnectedTools();
        mailReview?.Close();
        foreach (var window in writingAgentsOpen.Values.ToArray())
            window.Close();
    }

    internal void CloseConnectedTools() => connectedTools?.Close();

    private static TextBox Preview(string header, double height) => new()
    {
        Header = header, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
        MinHeight = height, MaxHeight = height + 25,
    };

    private void Place()
    {
        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        double scale = page.XamlRoot?.RasterizationScale ?? 1;
        int width = Math.Min((int)(640 * scale), work.Width);
        int height = Math.Min((int)(850 * scale), work.Height);
        AppWindow.MoveAndResize(new RectInt32(work.X + (work.Width - width) / 2, work.Y + (work.Height - height) / 2,
            width, height));
    }

    private async Task Pick()
    {
        if (importing)
            return;
        await Import(async () =>
        {
            var picker = new FileOpenPicker(SurfaceId);
            foreach (string type in new[] { ".txt", ".md", ".docx" })
                picker.FileTypeFilter.Add(type);
            var files = await picker.PickMultipleFilesAsync();
            return files?.Select(file => file.Path).ToArray() ?? [];
        });
    }

    private Task ImportFrom(DataPackageView data)
    {
        if (!data.Contains(StandardDataFormats.StorageItems))
        {
            status.Text = data.Contains(StandardDataFormats.Bitmap)
                ? "Image attachments aren’t supported. Choose a text or Word file."
                : "No supported files were found.";
            return Task.CompletedTask;
        }
        return Import(async () => (await data.GetStorageItemsAsync()).OfType<StorageFile>().Select(file => file.Path).ToArray());
    }

    private async Task Import(Func<Task<string[]>> choose)
    {
        if (closed || importing || saving || !workspace.Snapshot.Enabled)
            return;
        importing = true;
        RefreshButtons();
        status.Text = "";
        var warnings = new List<string>();
        int added = 0;
        try
        {
            string[] paths = await choose();
            foreach (string path in paths.Take(WorkspaceAttachments.CountLimit + 1))
            {
                if (closed)
                    return;
                if (workspace.Snapshot.Attachments.Length >= WorkspaceAttachments.CountLimit)
                {
                    warnings.Add("Remove an attachment before adding another. The limit is four.");
                    break;
                }
                try
                {
                    WorkspaceAttachment file = await Task.Run(() => WorkspaceAttachments.Read(path, closing.Token), closing.Token);
                    if (closed)
                        return;
                    await Task.Run(() => workspace.Add(file), closing.Token);
                    if (closed) return;
                    added++;
                    Refresh(fileId: file.Id);
                }
                catch (Exception error) when (IsWorkspaceError(error))
                {
                    warnings.Add($"{Path.GetFileName(path)} — {Message(error)}");
                }
            }
            if (!closed && (added > 0 || warnings.Count > 0))
                status.Text = (added > 0 ? $"Added {added} file{(added == 1 ? "" : "s")}.\n" : "") + string.Join("\n", warnings);
        }
        catch (OperationCanceledException) when (closing.IsCancellationRequested) { }
        catch (Exception error) when (IsWorkspaceError(error)) { if (!closed) status.Text = Message(error); }
        finally
        {
            importing = false;
            if (!closed)
                RefreshButtons();
        }
    }

    private void ChangeAttachment()
    {
        if (attachments.SelectedItem is not WorkspaceAttachment file) return;
        bool removed = false;
        Execute(() => removed = workspace.Remove(file.Id), () =>
        {
            if (removed) status.Text = "Attachment removed. Tasks using it no longer retain its results.";
        });
    }

    private void JobAction(Func<Guid, bool> action)
    {
        if (recent.SelectedItem is WorkspaceJob job)
            Execute(() => action(job.Id));
    }

    private async void Execute(Action action, Action? completed = null)
    {
        if (closed || saving) return;
        saving = true;
        RefreshButtons();
        status.Text = "";
        try
        {
            await Task.Run(action, closing.Token);
            if (!closed) completed?.Invoke();
        }
        catch (OperationCanceledException) when (closing.IsCancellationRequested) { }
        catch (Exception error) when (IsWorkspaceError(error))
        {
            if (!closed) status.Text = Message(error);
        }
        finally
        {
            saving = false;
            if (!closed) Refresh();
        }
    }

    private void RefreshFromWorker()
    {
        // Multiple checkpoints can finish before the dispatcher paints. Read
        // the latest durable snapshot once, including changes during a save.
        if (Interlocked.Exchange(ref refreshPending, 1) != 0) return;
        if (!DispatcherQueue.TryEnqueue(() =>
        {
            Interlocked.Exchange(ref refreshPending, 0);
            if (!closed && !saving) Refresh();
        }))
            Interlocked.Exchange(ref refreshPending, 0);
    }

    private void ShowWorkerFailure(string error) => DispatcherQueue.TryEnqueue(() =>
    {
        if (closed) return;
        status.Text = error;
        RefreshButtons();
    });

    private void Refresh(Guid? jobId = null, Guid? fileId = null)
    {
        var snapshot = workspace.Snapshot;
        updating = true;
        enabled.IsOn = snapshot.Enabled;
        body.Visibility = snapshot.Enabled ? Visibility.Visible : Visibility.Collapsed;
        if (!snapshot.Enabled)
            CloseWritingAgents();
        fileId ??= (attachments.SelectedItem as WorkspaceAttachment)?.Id;
        jobId ??= (recent.SelectedItem as WorkspaceJob)?.Id;
        if (!ReferenceEquals(renderedFiles, snapshot.Attachments))
        {
            renderedFiles = snapshot.Attachments;
            attachments.ItemsSource = renderedFiles;
        }
        attachments.SelectedItem = renderedFiles.FirstOrDefault(item => item.Id == fileId) ?? renderedFiles.LastOrDefault();
        if (!ReferenceEquals(renderedJobs, snapshot.Jobs))
        {
            renderedJobs = snapshot.Jobs;
            recent.ItemsSource = renderedJobs.Reverse().ToArray();
        }
        recent.SelectedItem = renderedJobs.FirstOrDefault(item => item.Id == jobId) ?? renderedJobs.LastOrDefault();
        updating = false;
        ShowAttachment();
        ShowJob();
    }

    private void ShowAttachment()
    {
        var selected = attachments.SelectedItem as WorkspaceAttachment;
        attachmentScope.Text = selected?.Coverage ?? "";
        attachmentPreview.Visibility = selected is null ? Visibility.Collapsed : Visibility.Visible;
        string preview = selected?.Text ?? "";
        int cut = preview.Length > 1200 && char.IsHighSurrogate(preview[1199]) ? 1199 : 1200;
        attachmentPreview.Text = preview.Length > 1200 ? preview[..cut] + "\n… Preview limited to the start of the file." : preview;
        RefreshButtons();
    }

    private void ShowJob()
    {
        var job = recent.SelectedItem as WorkspaceJob;
        taskStatus.Text = job is null ? "No tasks yet." : job.SourceRemoved
            ? "Source removed. This task’s content was cleared."
            : $"{Status(job.State)} · {job.Findings.Length}/{job.Steps} sources read" + (job.Recoveries > 0
                ? $" · Resumed after restart {job.Recoveries} time{(job.Recoveries == 1 ? "" : "s")}" : "");
        result.Text = job is null ? "" : string.Join("\n\n", job.Findings.Select(finding =>
            $"{finding.Source} · {finding.Words} words · {finding.Paragraphs} text blocks\n{finding.Excerpt}"));
        result.Visibility = result.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        RefreshButtons();
    }

    private void RefreshButtons()
    {
        enabled.IsEnabled = !saving && !importing;
        if (saving)
        {
            add.IsEnabled = paste.IsEnabled = start.IsEnabled = remove.IsEnabled = pause.IsEnabled =
                resume.IsEnabled = approve.IsEnabled = cancel.IsEnabled = clear.IsEnabled = false;
            return;
        }
        var state = (recent.SelectedItem as WorkspaceJob)?.State;
        bool available = workspace.Failure is null;
        add.IsEnabled = paste.IsEnabled = available && !importing && renderedFiles.Length < WorkspaceAttachments.CountLimit;
        start.IsEnabled = !importing && available && (renderedFiles.Length > 0 || !string.IsNullOrWhiteSpace(notes.Text));
        remove.IsEnabled = !importing && attachments.SelectedItem is not null;
        pause.IsEnabled = state is WorkspaceJobState.Running or WorkspaceJobState.Queued;
        resume.IsEnabled = available && state == WorkspaceJobState.Paused;
        approve.IsEnabled = state == WorkspaceJobState.AwaitingApproval;
        cancel.IsEnabled = state is not (null or WorkspaceJobState.Completed or WorkspaceJobState.Cancelled);
        clear.IsEnabled = renderedJobs.Any(job => job.State is WorkspaceJobState.Completed or WorkspaceJobState.Cancelled);
    }

    private static string Status(WorkspaceJobState state) => state == WorkspaceJobState.AwaitingApproval ? "Ready for your approval" : state.ToString();
    private static bool IsWorkspaceError(Exception error) => error is ArgumentException or InvalidOperationException or
        IOException or InvalidDataException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException;
    private static string Message(Exception error) => error is InvalidDataException or InvalidOperationException
        ? error.Message : "TypeOn couldn’t read the file or update the workspace.";
}
