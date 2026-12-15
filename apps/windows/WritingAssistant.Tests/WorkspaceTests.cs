using System.IO.Compression;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WritingAssistant.Engine;

namespace WritingAssistant.Tests;

[TestClass]
public sealed class WorkspaceTests
{
    [TestMethod]
    public void FailedWriteKeepsLastSavedSnapshotUntilRetry()
    {
        using var directory = new TestDirectory();
        using var workspace = new Workspace(directory.Path);
        workspace.SetEnabled(true);
        var saved = workspace.Snapshot;
        int changes = 0;
        workspace.Changed += () => changes++;

        using (File.Open(directory.PathFor("workspace.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var error = Assert.Throws<Exception>(() => workspace.SetEnabled(false));
            Assert.IsTrue(error is UnauthorizedAccessException or IOException);
            Assert.AreSame(saved, workspace.Snapshot);
            Assert.AreEqual(0, changes);
        }

        workspace.SetEnabled(false);
        Assert.IsTrue(saved.Enabled);
        Assert.IsFalse(workspace.Snapshot.Enabled);
        Assert.AreEqual(1, changes);
    }

    [TestMethod]
    public async Task AttachmentParserRejectsCorruptAndOversizedFiles()
    {
        using var directory = new TestDirectory();
        var corrupt = directory.PathFor("broken.docx");
        File.WriteAllText(corrupt, "An unrelated file");
        await Reject(corrupt, "damaged");

        var invalidUtf8 = directory.PathFor("broken.txt");
        File.WriteAllBytes(invalidUtf8, [0xc0, 0xff]);
        await Reject(invalidUtf8, "damaged");

        var oversized = directory.PathFor("large.txt");
        File.WriteAllBytes(oversized, new byte[WorkspaceAttachments.FileLimit + 1]);
        await Reject(oversized, "too large");

        var longText = directory.PathFor("long.txt");
        File.WriteAllText(longText, new string('x', WorkspaceAttachments.TextLimit + 1));
        await Reject(longText, "too large");

        await Reject(directory.PathFor("paste.png"), "Choose");

        async Task Reject(string path, string reason)
        {
            var error = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => WorkspaceAttachments.Read(path));
            StringAssert.Contains(error.Message, reason);
        }
    }

    [TestMethod]
    public async Task WordAttachmentReadsOnlyTheVisibleBodyAndRejectsExpandedXmlBeyondTheLimit()
    {
        using var directory = new TestDirectory();
        string healthy = directory.PathFor("brief.docx");
        WriteDocx(healthy, """
            <w:p><w:r><w:t>Visible </w:t><w:tab/><w:t>body.</w:t></w:r></w:p>
            <w:p><w:del><w:r><w:delText>Deleted example</w:delText></w:r></w:del></w:p>
            <w:p><w:r><w:t>Closing line.</w:t></w:r></w:p>
            """);
        var document = await WorkspaceAttachments.Read(healthy);
        Assert.AreEqual("Visible  body.\n\nClosing line.\n", document.Text);
        StringAssert.Contains(document.Coverage, "Word body text only");
        Assert.IsFalse(document.Text.Contains("Private header", StringComparison.Ordinal));
        string large = directory.PathFor("packed.docx");
        WriteDocx(large, "<w:p><w:r><w:t>" + new string('x', 2 * 1024 * 1024) + "</w:t></w:r></w:p>");
        Assert.IsLessThan(WorkspaceAttachments.FileLimit, new FileInfo(large).Length);
        var failure = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => WorkspaceAttachments.Read(large));
        StringAssert.Contains(failure.Message, "too large");
    }

    [TestMethod]
    public async Task JobRecoversOnlyRemainingCheckpointsAndCanBeApprovedOnceAcrossReopens()
    {
        using var directory = new TestDirectory();
        var recorded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = Attachment("first.txt", "One two three.");
        var second = Attachment("second.txt", "Four five.");
        Guid id;
        using (var initial = new Workspace(directory.Path, async (job, token) =>
        {
            if (job.Findings.Length == 1)
            {
                recorded.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
        }))
        {
            Assert.IsFalse(initial.Snapshot.Enabled);
            Assert.ThrowsExactly<InvalidOperationException>(() => initial.Add(first));
            initial.SetEnabled(true);
            initial.Add(first);
            initial.Add(second);
            id = initial.Create(WorkspaceAgent.WritingBrief, "", [first.Id, second.Id]);
            await recorded.Task.WaitAsync(TimeSpan.FromSeconds(8));
            var interrupted = initial.Snapshot.Jobs.Single();
            Assert.AreEqual(WorkspaceJobState.Running, interrupted.State);
            Assert.HasCount(1, interrupted.Findings);
            Assert.AreEqual("first.txt", interrupted.Findings[0].Source);
            Assert.ThrowsExactly<IOException>(() => new Workspace(directory.Path));
        }
        DateTimeOffset? completed;
        using (var recovered = new Workspace(directory.Path))
        {
            var waiting = await WaitFor(recovered, WorkspaceJobState.AwaitingApproval);
            Assert.AreEqual(id, waiting.Id);
            Assert.AreEqual(1, waiting.Recoveries);
            CollectionAssert.AreEqual(new[] { "first.txt", "second.txt" }, waiting.Findings.Select(finding => finding.Source).ToArray());
            CollectionAssert.AreEqual(new[] { 3, 2 }, waiting.Findings.Select(finding => finding.Words).ToArray());
            var approves = await Task.WhenAll(Task.Run(() => recovered.Approve(id)), Task.Run(() => recovered.Approve(id)));
            CollectionAssert.AreEquivalent(new[] { true, false }, approves);
            completed = recovered.Snapshot.Jobs.Single().CompletedAt;
            Assert.IsNotNull(completed);
        }
        using var reopened = new Workspace(directory.Path);
        var job = reopened.Snapshot.Jobs.Single();
        Assert.AreEqual(id, job.Id);
        Assert.AreEqual(WorkspaceJobState.Completed, job.State);
        Assert.AreEqual(1, job.Recoveries);
        Assert.AreEqual(completed, job.CompletedAt);
        Assert.IsFalse(reopened.Approve(id));
        Assert.IsFalse(reopened.Resume(id));
    }

    [TestMethod]
    public async Task FailedWorkerRejectsNewWorkUntilReopenAndPreservesThePausedCheckpoint()
    {
        using var directory = new TestDirectory();
        var failed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        Guid id;
        using (var workspace = new Workspace(directory.Path, (_, _) => throw new IOException("Checkpoint unavailable")))
        {
            workspace.Failed += error => failed.TrySetResult(error);
            workspace.SetEnabled(true);
            var file = Attachment("source.md", "Second source.");
            workspace.Add(file);
            id = workspace.Create(WorkspaceAgent.DocumentOutline, "First source.", [file.Id]);
            var failure = await failed.Task.WaitAsync(TimeSpan.FromSeconds(8));
            Assert.AreEqual(failure, workspace.Failure);
            Assert.IsTrue(workspace.Pause(id));
            var paused = workspace.Snapshot;
            Assert.AreEqual(failure, Assert.ThrowsExactly<InvalidOperationException>(() => workspace.Resume(id)).Message);
            Assert.ThrowsExactly<InvalidOperationException>(() => workspace.Create(WorkspaceAgent.DocumentOutline, "New task", []));
            Assert.ThrowsExactly<InvalidOperationException>(() => workspace.Add(Attachment("new.md", "New attachment.")));
            Assert.AreSame(paused, workspace.Snapshot);
        }
        using var reopened = new Workspace(directory.Path);
        Assert.IsNull(reopened.Failure);
        Assert.AreEqual(WorkspaceJobState.Paused, reopened.Snapshot.Jobs.Single().State);
        Assert.IsTrue(reopened.Resume(id));
        var finished = await WaitFor(reopened, WorkspaceJobState.AwaitingApproval);
        CollectionAssert.AreEqual(new[] { "Task text", "source.md" }, finished.Findings.Select(item => item.Source).ToArray());
    }

    [TestMethod]
    public async Task PauseResumeAndAttachmentRemovalPreventWritesToInvalidatedJobs()
    {
        using var directory = new TestDirectory();
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var proceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var workspace = new Workspace(directory.Path, async (job, token) =>
        {
            if (job.Findings.Length == 1)
            {
                first.TrySetResult();
                await proceed.Task.WaitAsync(token);
            }
        });
        workspace.SetEnabled(true);
        var attachment = Attachment("source.md", "Attachment text to purge.");
        workspace.Add(attachment);
        var id = workspace.Create(WorkspaceAgent.DocumentOutline, "Review these lines.", [attachment.Id]);
        await first.Task.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.IsTrue(workspace.Pause(id));
        Assert.AreEqual(WorkspaceJobState.Paused, workspace.Snapshot.Jobs.Single().State);
        Assert.IsTrue(workspace.Resume(id));
        proceed.TrySetResult();
        await WaitFor(workspace, WorkspaceJobState.AwaitingApproval);
        Assert.IsTrue(workspace.Remove(attachment.Id));
        Assert.IsEmpty(workspace.Snapshot.Attachments);
        var removed = workspace.Snapshot.Jobs.Single();
        Assert.IsTrue(removed.SourceRemoved);
        Assert.AreEqual(WorkspaceJobState.Cancelled, removed.State);
        Assert.IsEmpty(removed.Findings);
        Assert.AreEqual("", removed.Text);
        Assert.IsFalse(workspace.Approve(id));
        Assert.IsFalse(File.ReadAllText(directory.PathFor("workspace.json")).Contains(attachment.Text, StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task CompletedSourcesAreClearedAndCancellationDoesNotApproveAResult()
    {
        using var directory = new TestDirectory();
        using var workspace = new Workspace(directory.Path);
        workspace.SetEnabled(true);
        foreach (string name in new[] { "one.txt", "two.txt", "three.txt", "four.txt" })
            workspace.Add(Attachment(name, "Test file."));
        Assert.ThrowsExactly<InvalidOperationException>(() => workspace.Add(Attachment("five.txt", "Exceeds the count limit.")));
        var original = workspace.Snapshot.Attachments[0];
        Guid complete = workspace.Create(WorkspaceAgent.WritingBrief, "Include this.", [original.Id]);
        await WaitFor(workspace, WorkspaceJobState.AwaitingApproval);
        Assert.IsTrue(workspace.Approve(complete));
        Assert.IsTrue(workspace.Remove(original.Id));
        var cleared = workspace.Snapshot.Jobs.Single();
        Assert.AreEqual(WorkspaceJobState.Completed, cleared.State);
        Assert.IsTrue(cleared.SourceRemoved);
        Assert.IsEmpty(cleared.Findings);

        Guid cancelled = workspace.Create(WorkspaceAgent.DocumentOutline, "Cancel this result.", []);
        Assert.IsTrue(workspace.Cancel(cancelled));
        Assert.IsFalse(workspace.Approve(cancelled));
        Assert.IsTrue(workspace.ClearFinished());
        Assert.IsEmpty(workspace.Snapshot.Jobs);
    }

    private static async Task<WorkspaceJob> WaitFor(Workspace workspace, WorkspaceJobState state)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (workspace.Snapshot.Jobs.Single() is var job && job.State != state)
            await Task.Delay(15, timeout.Token);
        return workspace.Snapshot.Jobs.Single();
    }

    private static WorkspaceAttachment Attachment(string name, string text) =>
        new(Guid.NewGuid(), name, text, Encoding.UTF8.GetByteCount(text), "Full UTF-8 text");

    private static void WriteDocx(string path, string body)
    {
        using var file = File.Create(path);
        using var archive = new ZipArchive(file, ZipArchiveMode.Create);
        Write("[Content_Types].xml", """
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml" />
            </Types>
            """);
        Write("word/document.xml",
            $"<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>{body}</w:body></w:document>");
        Write("word/header1.xml", "Private header.");

        void Write(string name, string value)
        {
            using var writer = new StreamWriter(archive.CreateEntry(name).Open());
            writer.Write(value);
        }
    }

    private sealed class TestDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("typeon-workspace-").FullName;
        public string PathFor(string name) => System.IO.Path.Combine(Path, name);
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
