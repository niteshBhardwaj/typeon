using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace WritingAssistant.Tests;

[TestClass]
public sealed class ReviewAnnouncementTests
{
    public sealed class SimulatedJaws
    {
        public bool SayString(string message, bool interrupt) =>
            Thread.CurrentThread.GetApartmentState() == ApartmentState.STA &&
            message == "Suggestions applied." && !interrupt;
    }

    [TestMethod]
    public async Task SuccessfulNvdaDoesNotTryJaws()
    {
        int lookups = 0;
        var result = await new ReviewAnnouncement().Deliver(false, () => true,
            message => message == "Suggestion applied.", () => { lookups++; return typeof(SimulatedJaws); });
        Assert.AreEqual(ReviewReader.Nvda, result);
        Assert.AreEqual(0, lookups);
    }

    [TestMethod]
    public async Task OnlyAcceptedFallbackIsReportedAsJaws()
    {
        var reader = new ReviewAnnouncement();
        Assert.AreEqual(ReviewReader.Jaws, await reader.Deliver(true, () => true, _ => false, () => typeof(SimulatedJaws)));
        Assert.AreEqual(ReviewReader.Jaws, await reader.Deliver(true, () => true, null, () => typeof(SimulatedJaws)));
        Assert.AreEqual(ReviewReader.None, await reader.Deliver(false, () => true, null, () => typeof(SimulatedJaws)));
        Assert.AreEqual(ReviewReader.None, await reader.Deliver(true, () => true, null, () => typeof(object)));
        Assert.AreEqual(ReviewReader.None, await reader.Deliver(true, () => true, null, () => null));
    }

    [TestMethod]
    public async Task LosingFocusDuringReaderLookupCancelsSpeech()
    {
        bool active = true;
        var result = await new ReviewAnnouncement().Deliver(true, () => active, null, () =>
        {
            active = false;
            return typeof(SimulatedJaws);
        });
        Assert.IsFalse(active);
        Assert.AreEqual(ReviewReader.None, result);
    }

    [TestMethod]
    public async Task AlreadyFocusedLauncherStillGetsConfirmation()
    {
        List<int> delays = [];
        Assert.IsTrue(await ReviewAnnouncement.WaitForFocus(() => false, () => true,
            ms => { delays.Add(ms); return Task.CompletedTask; }));
        CollectionAssert.AreEqual(new[] { 400 }, delays);
    }

    [TestMethod]
    public async Task LauncherCanTakeOverFromEditorButUnrelatedWindowCancels()
    {
        int elapsed = 0;
        Task Delay(int ms) { elapsed += ms; return Task.CompletedTask; }
        Assert.IsTrue(await ReviewAnnouncement.WaitForFocus(() => elapsed < 100, () => elapsed >= 100, Delay));
        Assert.AreEqual(500, elapsed);
        elapsed = 0;
        Assert.IsFalse(await ReviewAnnouncement.WaitForFocus(() => elapsed == 0, () => false, Delay));
        Assert.AreEqual(50, elapsed);
        elapsed = 0;
        Assert.IsFalse(await ReviewAnnouncement.WaitForFocus(() => elapsed == 0, null, Delay));
        Assert.AreEqual(400, elapsed);
    }

    [TestMethod]
    public async Task UnavailableLauncherDoesNotBlockEditorIndefinitely()
    {
        int elapsed = 0;
        Assert.IsTrue(await ReviewAnnouncement.WaitForFocus(() => true, () => false,
            ms => { elapsed += ms; return Task.CompletedTask; }));
        Assert.AreEqual(1000, elapsed);
    }

    [TestMethod]
    public async Task ReaderFailureDoesNotPreventAnotherStaAnnouncement()
    {
        var reader = new ReviewAnnouncement();
        var timeout = TimeSpan.FromSeconds(3);
        Assert.IsFalse(await reader.TrySpeak(_ => throw new UnauthorizedAccessException(), timeout));
        Assert.IsTrue(await reader.TrySpeak(current => current() &&
            Thread.CurrentThread.GetApartmentState() == ApartmentState.STA && Thread.CurrentThread.IsBackground, timeout));
    }

    [TestMethod]
    public async Task TimedOutReaderCannotQueueMoreWorkersOrSpeakAfterLateActivation()
    {
        var reader = new ReviewAnnouncement();
        using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var late = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var limit = TimeSpan.FromSeconds(5);
        var pending = reader.TrySpeak(current =>
        {
            started.SetResult();
            release.Wait(limit);
            late.TrySetResult(current());
            return true;
        }, TimeSpan.FromMilliseconds(500));
        try
        {
            await started.Task.WaitAsync(limit);
            Assert.IsFalse(await pending.WaitAsync(limit));
            Assert.IsFalse(await reader.TrySpeak(_ => true, limit));
        }
        finally { release.Set(); }
        Assert.IsFalse(await late.Task.WaitAsync(limit));
        for (int i = 0; i < 100; i++)
        {
            if (await reader.TrySpeak(_ => true, limit)) return;
            await Task.Delay(10);
        }
        Assert.Fail("The reader slot did not recover.");
    }
}
