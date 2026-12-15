using System.Text.RegularExpressions;
using TypeOn.Preferences;

namespace WritingAssistant.Engine;

public enum WorkspaceAgent { WritingBrief, DocumentOutline }
public enum WorkspaceJobState { Queued, Running, Paused, AwaitingApproval, Completed, Cancelled }

public sealed record WorkspaceFinding(string Source, int Words, int Paragraphs, string Excerpt);

public sealed record WorkspaceJob(Guid Id, WorkspaceAgent Agent, string Text, Guid[] AttachmentIds, WorkspaceJobState State,
    WorkspaceFinding[] Findings, int Recoveries, DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt, bool SourceRemoved = false)
{
    public int Steps => AttachmentIds.Length + (Text.Length == 0 ? 0 : 1);
    public override string ToString() => $"{(Agent == WorkspaceAgent.WritingBrief ? "Writing brief" : "Document outline")}  ·  {CreatedAt:g}";
}

public sealed record WorkspaceState(bool Enabled, WorkspaceAttachment[] Attachments, WorkspaceJob[] Jobs);

public sealed class Workspace : IDisposable
{
    public const int JobLimit = 20;
    public const int TaskTextLimit = 4096;
    private readonly object gate = new();
    private readonly FileStream ownership;
    private readonly string file;
    private readonly CancellationTokenSource stopping = new();
    private readonly SemaphoreSlim wake = new(0, 1);
    private readonly Func<WorkspaceJob, CancellationToken, Task>? checkpoint;
    private readonly Task worker;
    private WorkspaceState state;
    private bool disposed;
    private const string StorageError = "TypeOn couldn’t save job progress. Reopen the workspace to try again.";

    public Workspace(string directory) : this(directory, null) { }

    public Workspace(string directory, Func<WorkspaceJob, CancellationToken, Task>? checkpoint)
    {
        this.checkpoint = checkpoint;
        Directory.CreateDirectory(directory);
        file = Path.Combine(directory, "workspace.json");
        // Hold the file lock for the worker lifetime. A second process cannot recover the same running job.
        ownership = new FileStream(Path.Combine(directory, "worker.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            state = PreferenceFiles.Read<WorkspaceState>(file) ?? new(false, [], []);
            Validate(state);
            if (state.Jobs.Any(job => job.State == WorkspaceJobState.Running))
            {
                var recovered = state.Jobs.Select(job => job.State == WorkspaceJobState.Running
                    ? job with { State = WorkspaceJobState.Queued, Recoveries = checked(job.Recoveries + 1) } : job).ToArray();
                Save(state with { Jobs = recovered });
            }
            worker = Task.Run(Work);
            Signal();
        }
        catch
        {
            ownership.Dispose();
            stopping.Dispose();
            wake.Dispose();
            throw;
        }
    }

    public event Action? Changed;
    public event Action<WorkspaceJob>? ReadyForApproval;
    public event Action<string>? Failed;
    private volatile string? failure;
    public string? Failure => failure;

    // Writers replace the whole snapshot after saving. Readers, including
    // the UI thread, can keep using the last durable state during disk I/O.
    public WorkspaceState Snapshot => Volatile.Read(ref state);

    public void SetEnabled(bool enabled) => Change(current =>
    {
        if (current.Enabled == enabled)
            return current;
        var jobs = enabled ? current.Jobs : current.Jobs.Select(job => job.State is WorkspaceJobState.Running or WorkspaceJobState.Queued
            ? job with { State = WorkspaceJobState.Paused } : job).ToArray();
        return current with { Enabled = enabled, Jobs = jobs };
    });

    public void Add(WorkspaceAttachment attachment) => Change(current =>
    {
        RequireEnabled(current);
        if (current.Attachments.Length >= WorkspaceAttachments.CountLimit)
            throw new InvalidOperationException("Remove an attachment before adding another. The limit is four.");
        if (!ValidAttachment(attachment) || current.Attachments.Any(item => item.Id == attachment.Id))
            throw new InvalidDataException("The attachment is invalid or already present.");
        return current with { Attachments = [.. current.Attachments, attachment] };
    });

    public bool Remove(Guid id) => Change(current =>
    {
        if (!current.Attachments.Any(item => item.Id == id))
            return current;
        var jobs = current.Jobs.Select(job => !job.AttachmentIds.Contains(id) ? job : job with
        {
            State = job.State == WorkspaceJobState.Completed ? job.State : WorkspaceJobState.Cancelled,
            Findings = [],
            Text = "",
            SourceRemoved = true,
        }).ToArray();
        return current with { Attachments = current.Attachments.Where(item => item.Id != id).ToArray(), Jobs = jobs };
    });

    public Guid Create(WorkspaceAgent agent, string text, IEnumerable<Guid> attachments)
    {
        string instructions = text.Trim();
        Guid[] selected = attachments.Distinct().ToArray();
        if (!Enum.IsDefined(agent) || instructions.Length > TaskTextLimit || (instructions.Length == 0 && selected.Length == 0))
            throw new InvalidDataException("Enter task text or select an attachment.");
        var job = new WorkspaceJob(Guid.NewGuid(), agent, instructions, selected, WorkspaceJobState.Queued,
            [], 0, DateTimeOffset.Now, null);
        Change(current =>
        {
            RequireEnabled(current);
            if (selected.Any(id => !current.Attachments.Any(item => item.Id == id)))
                throw new InvalidDataException("An attachment was removed. Choose the files again.");
            if (current.Jobs.Length == JobLimit)
                throw new InvalidOperationException("Clear finished tasks before creating another. The limit is 20.");
            return current with { Jobs = [.. current.Jobs, job] };
        });
        return job.Id;
    }

    public bool Pause(Guid id) => Transition(id, job => job.State is WorkspaceJobState.Queued or WorkspaceJobState.Running
        ? job with { State = WorkspaceJobState.Paused } : job);

    public bool Resume(Guid id) => Transition(id, job => job.State == WorkspaceJobState.Paused
        ? job with { State = WorkspaceJobState.Queued } : job, requireEnabled: true);

    public bool Cancel(Guid id) => Transition(id, job => job.State is WorkspaceJobState.Completed or WorkspaceJobState.Cancelled
        ? job : job with { State = WorkspaceJobState.Cancelled, Findings = [], Text = "" });

    public bool Approve(Guid id) => Transition(id, job => job.State == WorkspaceJobState.AwaitingApproval
        ? job with { State = WorkspaceJobState.Completed, CompletedAt = DateTimeOffset.Now } : job, requireEnabled: true);

    public bool ClearFinished() => Change(current => current.Jobs.Any(IsFinished)
        ? current with { Jobs = current.Jobs.Where(job => !IsFinished(job)).ToArray() } : current);

    private static bool IsFinished(WorkspaceJob job) => job.State is WorkspaceJobState.Completed or WorkspaceJobState.Cancelled;

    private bool Transition(Guid id, Func<WorkspaceJob, WorkspaceJob> update, bool requireEnabled = false) =>
        Change(current =>
        {
            if (requireEnabled)
                RequireEnabled(current);
            if (current.Jobs.FirstOrDefault(job => job.Id == id) is not { } job)
                return current;
            var next = update(job);
            return ReferenceEquals(next, job) ? current : Replace(current, next);
        });

    private bool Change(Func<WorkspaceState, WorkspaceState> update)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var next = update(state);
            if (ReferenceEquals(next, state))
                return false;
            Save(next);
            Signal();
        }
        Changed?.Invoke();
        return true;
    }

    private void Save(WorkspaceState next)
    {
        PreferenceFiles.Save(file, next);
        Volatile.Write(ref state, next);
    }

    private void Signal()
    {
        if (wake.CurrentCount == 0)
            wake.Release();
    }

    private async Task Work()
    {
        CancellationToken token = stopping.Token;
        try
        {
            while (true)
            {
                await wake.WaitAsync(token).ConfigureAwait(false);
                while (Next(token) is { } work)
                {
                    WorkspaceFinding finding = Analyze(work.Text, work.Name, work.Job.Agent);
                    WorkspaceJob? recorded = null;
                    lock (gate)
                    {
                        token.ThrowIfCancellationRequested();
                        // Cancel, pause or removal can win during analysis. Commit only against the captured state.
                        if (state.Enabled && state.Jobs.Any(job => ReferenceEquals(job, work.Job)))
                        {
                            var findings = work.Job.Findings.Append(finding).ToArray();
                            recorded = work.Job with
                            {
                                Findings = findings,
                                State = findings.Length == work.Job.Steps ? WorkspaceJobState.AwaitingApproval : WorkspaceJobState.Running,
                            };
                            Save(Replace(state, recorded));
                        }
                    }
                    if (recorded is null)
                        continue;
                    Changed?.Invoke();
                    if (recorded.State == WorkspaceJobState.AwaitingApproval)
                        ReadyForApproval?.Invoke(recorded);
                    if (checkpoint is not null)
                        await checkpoint(recorded, token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            lock (gate)
                failure = StorageError;
            Failed?.Invoke(StorageError);
        }
    }

    private (WorkspaceJob Job, string Name, string Text)? Next(CancellationToken token)
    {
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            if (!state.Enabled)
                return null;
            var job = state.Jobs.FirstOrDefault(item => item.State == WorkspaceJobState.Running) ??
                state.Jobs.FirstOrDefault(item => item.State == WorkspaceJobState.Queued);
            if (job is null)
                return null;
            if (job.State == WorkspaceJobState.Queued)
            {
                job = job with { State = WorkspaceJobState.Running };
                Save(Replace(state, job));
            }
            int index = job.Findings.Length;
            if (job.Text.Length > 0 && index-- == 0)
                return (job, "Task text", job.Text);
            var source = state.Attachments.Single(item => item.Id == job.AttachmentIds[index]);
            return (job, source.Name, source.Text);
        }
    }

    private static WorkspaceFinding Analyze(string text, string name, WorkspaceAgent agent)
    {
        int words = Regex.Count(text, @"[\p{L}\p{M}\p{N}]+(?:['’][\p{L}\p{M}\p{N}]+)*");
        string[] paragraphs = text.Split(['\r', '\n', '\u2028', '\u2029'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string excerpt = agent == WorkspaceAgent.DocumentOutline
            ? string.Join("\n", paragraphs.Take(5).Select(line => $"• {Clip(line, 120)}"))
            : Clip(string.Join(" ", paragraphs), 240);
        return new(name, words, paragraphs.Length, excerpt);
    }

    private static string Clip(string text, int count) => text.Length <= count ? text :
        text[..(char.IsHighSurrogate(text[count - 1]) ? count - 1 : count)] + "…";

    private static WorkspaceState Replace(WorkspaceState current, WorkspaceJob job) =>
        current with { Jobs = current.Jobs.Select(item => item.Id == job.Id ? job : item).ToArray() };

    private void RequireEnabled(WorkspaceState current)
    {
        // The worker exits on a checkpoint failure. Do not queue work that
        // cannot run. Keep cancellation and source removal available.
        if (failure is { } error)
            throw new InvalidOperationException(error);
        if (!current.Enabled)
            throw new InvalidOperationException("Enable the workspace first.");
    }

    private static bool ValidAttachment(WorkspaceAttachment attachment) => attachment.Id != Guid.Empty &&
        !string.IsNullOrWhiteSpace(attachment.Name) && attachment.Name.Length <= 260 &&
        attachment.Text is { Length: > 0 and <= WorkspaceAttachments.TextLimit } &&
        attachment.Bytes is > 0 and <= WorkspaceAttachments.FileLimit;

    private static void Validate(WorkspaceState saved)
    {
        if (saved.Attachments is null || saved.Jobs is null || saved.Attachments.Length > WorkspaceAttachments.CountLimit ||
            saved.Jobs.Length > JobLimit || saved.Attachments.Any(item => item is null || !ValidAttachment(item)) ||
            saved.Attachments.Select(item => item.Id).Distinct().Count() != saved.Attachments.Length ||
            saved.Jobs.Any(job => job is null || job.Id == Guid.Empty || !Enum.IsDefined(job.State) || !Enum.IsDefined(job.Agent) ||
                job.Text is null || job.Text.Length > TaskTextLimit || job.AttachmentIds is null || job.Findings is null ||
                job.Findings.Length > job.Steps || job.Recoveries < 0 ||
                !IsFinished(job) && job.AttachmentIds.Any(id => !saved.Attachments.Any(item => item.Id == id)) ||
                (job.State is WorkspaceJobState.Queued or WorkspaceJobState.Running or WorkspaceJobState.Paused) &&
                    job.Findings.Length >= job.Steps ||
                job.State == WorkspaceJobState.AwaitingApproval && job.Findings.Length != job.Steps) ||
            saved.Jobs.Select(job => job.Id).Distinct().Count() != saved.Jobs.Length)
            throw new InvalidDataException("The workspace record is damaged.");
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
                return;
            disposed = true;
            stopping.Cancel();
        }
        try { worker.GetAwaiter().GetResult(); }
        finally
        {
            ownership.Dispose();
            stopping.Dispose();
            wake.Dispose();
        }
    }
}
