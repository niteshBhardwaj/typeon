using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WritingAssistant.Engine;

namespace WritingAssistant.Tests;

[TestClass]
public sealed class ParagraphCheckQueueTests
{
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(5);

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task WorkerReturnsRepeatedUtf16MatchesFromTheRealDll()
    {
        var posted = new TaskCompletionSource<ParagraphCheck>(TaskCreationOptions.RunContinuationsAsynchronously);
        AnalysisRequest request = Request(42) with { Text = "😀 We was ready. I was ready.\r\nWe was ready." };
        int checkerThread = 0;
        using var checks = new ParagraphCheckQueue(check => posted.TrySetResult(check), snapshot =>
        {
            checkerThread = Environment.CurrentManagedThreadId;
            using var checker = new CheckerClient();
            return checker.Analyze(snapshot);
        }, TimeSpan.Zero);

        var publisher = new Thread(() => checks.Schedule(request));
        publisher.SetApartmentState(ApartmentState.STA);
        publisher.Start();
        Assert.IsTrue(publisher.Join(WaitLimit));

        ParagraphCheck check = await posted.Task.WaitAsync(WaitLimit);
        Assert.AreNotEqual(publisher.ManagedThreadId, checkerThread);
        Assert.IsNotNull(check.Result);
        AnalysisResult result = check.Result;
        Assert.AreEqual(42ul, result.Revision);
        Assert.AreEqual(request.EditorId, result.EditorId);
        Assert.AreEqual(request.ParagraphId, result.ParagraphId);
        Assert.HasCount(2, result.Suggestions);
        CollectionAssert.AreEqual(new[] { (6, 9), (34, 37) }, result.Suggestions.Select(item => (item.Start, item.End)).ToArray());
        Assert.AreNotEqual(result.Suggestions[0].OccurrenceId, result.Suggestions[1].OccurrenceId);
        foreach (Suggestion match in result.Suggestions)
        {
            Assert.AreEqual("was", match.Original);
            Assert.AreEqual("was", request.Text[match.Start..match.End]);
            CollectionAssert.AreEqual(new[] { "were" }, match.Replacements);
        }
        Assert.IsTrue(checks.TryPublish(check, accepted => Assert.AreSame(result, accepted.Result)));
        Assert.IsFalse(checks.TryPublish(check, _ => Assert.Fail("The same completion was presented twice.")));
        TestContext.WriteLine("The real DLL ran on a different thread from the STA caller. Revision 42 returned was → were at [6, 9) and [34, 37).");
    }

    [TestMethod]
    public async Task EditDropsInFlightResultAndKeepsOnlyNewestPendingSnapshot()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var analyzed = new ConcurrentQueue<ulong>();
        var posted = Channel.CreateUnbounded<ParagraphCheck>();
        using var checks = new ParagraphCheckQueue(check => posted.Writer.TryWrite(check), snapshot =>
        {
            analyzed.Enqueue(snapshot.Revision);
            if (snapshot.Revision == 11)
            {
                entered.SetResult();
                if (!release.Wait(WaitLimit))
                    throw new InvalidOperationException("The in-flight analysis was not released.");
            }

            return ReplyFor(snapshot);
        }, TimeSpan.Zero);

        AnalysisRequest original = Request(11);
        checks.Schedule(original);
        try
        {
            await entered.Task.WaitAsync(WaitLimit);
            checks.Invalidate();
            checks.Schedule(original with { Revision = 12, Text = "We were ready." });
            checks.Schedule(original with { Revision = 13 });
        }
        finally { release.Set(); }

        ParagraphCheck check = await Next(posted);
        Assert.AreEqual(13ul, check.Request.Revision);
        Assert.AreEqual(original.Text, check.Request.Text);
        Assert.IsTrue(checks.TryPublish(check, accepted => Assert.AreEqual(13ul, accepted.Result?.Revision)));
        CollectionAssert.AreEqual(new[] { 11ul, 13ul }, analyzed.ToArray());
        Assert.IsFalse(posted.Reader.TryRead(out _));
        TestContext.WriteLine("Revision 11 completed after two edits and was discarded. Revision 12 was skipped and only revision 13 was delivered, even though its text matched revision 11.");
    }

    [TestMethod]
    public async Task FocusSwitchRejectsACompletionAlreadyPostedToTheUi()
    {
        var posted = Channel.CreateUnbounded<ParagraphCheck>();
        using var checks = new ParagraphCheckQueue(check => posted.Writer.TryWrite(check), ReplyFor, TimeSpan.Zero);
        AnalysisRequest first = Request(21);
        checks.Schedule(first);
        ParagraphCheck old = await Next(posted);
        Assert.IsTrue(checks.IsPending(first.Revision, first.PreferencesVersion));
        Assert.IsFalse(checks.IsPending(first.Revision, first.PreferencesVersion + 1));

        checks.Invalidate();
        Assert.IsFalse(checks.IsPending(first.Revision, first.PreferencesVersion));
        Assert.IsFalse(checks.TryPublish(old, _ => Assert.Fail("The inactive field received a result.")));
        AnalysisRequest second = first with { ParagraphId = "draft-b", Revision = 22 };
        checks.Schedule(second);
        ParagraphCheck active = await Next(posted);
        Assert.AreSame(second, active.Request);
        Assert.IsTrue(checks.TryPublish(active, accepted => Assert.AreEqual("draft-b", accepted.Result?.ParagraphId)));
        Assert.IsFalse(checks.IsPending(second.Revision, second.PreferencesVersion));
        TestContext.WriteLine("A result posted for draft A was rejected after focus invalidation. Only draft B could publish.");
    }

    [TestMethod]
    public async Task InvalidCheckerReplyFinishesTheCurrentAnalysis()
    {
        var posted = Channel.CreateUnbounded<ParagraphCheck>();
        using var checks = new ParagraphCheckQueue(check => posted.Writer.TryWrite(check),
            request => ReplyFor(request) with { Revision = request.Revision + 1 }, TimeSpan.Zero);
        AnalysisRequest request = Request(24);

        checks.Schedule(request);
        ParagraphCheck failed = await Next(posted);

        Assert.IsTrue(checks.IsPending(request.Revision, request.PreferencesVersion));
        Assert.IsTrue(checks.TryPublish(failed, accepted => Assert.IsNull(accepted.Result)));
        Assert.IsFalse(checks.IsPending(request.Revision, request.PreferencesVersion));
    }

    [TestMethod]
    public async Task FailedGuideLookupDoesNotStopFutureChecks()
    {
        var posted = Channel.CreateUnbounded<ParagraphCheck>();
        using var checks = new ParagraphCheckQueue(check => posted.Writer.TryWrite(check), ReplyFor, TimeSpan.Zero);
        checks.Schedule(Request(1), _ => Task.FromException<AnalysisResult>(new HttpRequestException()));
        Assert.IsTrue(checks.TryPublish(await Next(posted), check => Assert.IsNull(check.Result)));
        checks.Schedule(Request(2));
        Assert.IsTrue(checks.TryPublish(await Next(posted), check => Assert.IsNotNull(check.Result)));
    }

    [TestMethod]
    public async Task NewSnapshotCancelsInFlightGuideWithoutWaitingForItsTimeout()
    {
        var posted = Channel.CreateUnbounded<ParagraphCheck>();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var checks = new ParagraphCheckQueue(check => posted.Writer.TryWrite(check), ReplyFor, TimeSpan.Zero);
        checks.ScheduleWithGuide(Request(1), async (snapshot, token) =>
        {
            entered.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            return ReplyFor(snapshot);
        });
        await entered.Task.WaitAsync(WaitLimit);
        checks.Schedule(Request(2));
        var next = await Next(posted);
        Assert.AreEqual(2ul, next.Request.Revision);
        Assert.IsTrue(checks.TryPublish(next, accepted => Assert.IsNotNull(accepted.Result)));
    }

    private static AnalysisRequest Request(ulong revision) =>
        new(CheckerClient.SupportedSchemaVersion, "editor", "draft-a", revision, "en-US", "We was ready.", 1);

    private static AnalysisResult ReplyFor(AnalysisRequest request) => new(request.SchemaVersion, request.EditorId,
        request.ParagraphId, request.Revision, request.PreferencesVersion, []);

    private static async Task<ParagraphCheck> Next(Channel<ParagraphCheck> posted)
    {
        using var timeout = new CancellationTokenSource(WaitLimit);
        return await posted.Reader.ReadAsync(timeout.Token);
    }
}
