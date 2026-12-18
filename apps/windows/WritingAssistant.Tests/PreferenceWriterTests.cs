using Microsoft.VisualStudio.TestTools.UnitTesting;
using WritingAssistant.Engine;

namespace WritingAssistant.Tests;

[TestClass]
public sealed class PreferenceWriterTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

    [TestMethod]
    public async Task SlowSaveKeepsOnlyNewestPendingChoiceAndDrainsBeforeExit()
    {
        using var gate = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writes = new List<string>();
        var writer = new PreferenceWriter<string>("System", value =>
        {
            started.TrySetResult();
            if (!gate.Wait(Limit)) throw new TimeoutException();
            writes.Add(value);
        }, (_, _) => Assert.Fail());

        writer.Queue("Light");
        await started.Task.WaitAsync(Limit);
        var drain = writer.Pending;
        writer.Queue("System");
        writer.Queue("Dark");
        Assert.AreSame(drain, writer.Pending);
        Assert.IsFalse(drain.IsCompleted);
        gate.Set();
        await drain.WaitAsync(Limit);
        CollectionAssert.AreEqual(new[] { "Light", "Dark" }, writes);
    }

    [TestMethod]
    public async Task FailedLatestChoiceRestoresSuccessfulInFlightValueAndAllowsRetry()
    {
        using var gate = new ManualResetEventSlim();
        var restored = new List<string>();
        var writer = new PreferenceWriter<string>("System", value =>
        {
            if (!gate.Wait(Limit)) throw new TimeoutException();
            if (value == "Dark") throw new IOException();
        }, (previous, _) => restored.Add(previous));
        writer.Queue("Light");
        writer.Queue("Dark");
        gate.Set();
        await writer.Pending.WaitAsync(Limit);
        writer.Queue("System");
        await writer.Pending.WaitAsync(Limit);
        writer.Queue("Dark");
        await writer.Pending.WaitAsync(Limit);
        CollectionAssert.AreEqual(new[] { "Light", "System" }, restored);
    }

    [TestMethod]
    public async Task SupersededFailureCannotRollBackNewerChoice()
    {
        using var gate = new ManualResetEventSlim();
        string persisted = "System";
        var writer = new PreferenceWriter<string>(persisted, value =>
        {
            if (!gate.Wait(Limit)) throw new TimeoutException();
            if (value == "Light") throw new UnauthorizedAccessException();
            persisted = value;
        }, (_, _) => Assert.Fail());
        writer.Queue("Light");
        writer.Queue("Dark");
        gate.Set();
        await writer.Pending.WaitAsync(Limit);
        Assert.AreEqual("Dark", persisted);
    }
}
