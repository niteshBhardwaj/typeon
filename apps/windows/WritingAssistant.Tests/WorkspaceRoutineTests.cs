using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TypeOn.Preferences;

namespace WritingAssistant.Tests;

public sealed partial class WorkspaceConnectorTests
{
    private const WorkspaceRoutineKind Timer = WorkspaceRoutineKind.DailyLibrarySummary;
    private const WorkspaceRoutineKind Approval = WorkspaceRoutineKind.QueueItemApproved;

    [TestMethod]
    [DoNotParallelize]
    public async Task DailyRoutineRecoversPendingAndCoalescesClockJumpsWithoutRepeatingDates()
    {
        await using var fixture = await Fixture.Start(runRoutines: false);
        await fixture.Configure(Writer, Read, Checker);
        fixture.Clock.Set(Utc(11, 28, 3, 29, 59));
        await Status(HttpStatusCode.BadRequest, () => Create(fixture, Writer, Timer, new(9, 0), "Not a time zone"));
        var created = await Create(fixture, Writer, Timer, new(9, 0), "Asia/Kolkata");
        Assert.AreEqual(Utc(11, 28, 3, 30), created.NextDue);
        await Status(HttpStatusCode.Conflict, () => Create(fixture, Writer, Timer, new(9, 0), "Asia/Kolkata"));
        Expect(await Current(fixture, Timer), 0);
        fixture.Clock.Set(Utc(11, 28, 3, 30));
        Sweep(fixture);
        var selected = await Current(fixture, Timer);
        Expect(selected, 0, pending: true);
        Assert.AreEqual($"timer:{created.Id:N}:2026-11-28", selected.PendingKey);
        await fixture.Restart();
        Assert.AreEqual(selected.PendingKey, (await Current(fixture, Timer)).PendingKey);
        fixture.Clock.Set(Utc(11, 28, 3, 29));
        Sweep(fixture);
        Expect(await Current(fixture, Timer), 0, pending: true);
        fixture.Clock.Set(Utc(11, 28, 3, 30));
        Sweep(fixture);
        var first = await Current(fixture, Timer);
        Expect(first, 1);
        Assert.AreEqual(selected.PendingKey, first.RecentRuns.Single().Key);
        Assert.AreEqual(2, first.RecentRuns.Single().DocumentCount);
        Console.WriteLine($"Timer restart retained {selected.PendingKey}. One run completed with 2 accessible documents.");
        fixture.Clock.Set(Utc(12, 1, 3, 31));
        Sweep(fixture, 4);
        var caughtUp = await Current(fixture, Timer);
        Expect(caughtUp, 2);
        StringAssert.EndsWith(caughtUp.RecentRuns[0].Key, ":2026-12-01");
        fixture.Clock.Set(Utc(11, 30, 3, 30));
        Sweep(fixture, 4);
        Expect(await Current(fixture, Timer), 2);
        Console.WriteLine("Timer jumped from Nov 28 to Dec 1 and ran only Dec 1. Rolling back to Nov 30 left total at 2.");

        fixture.Clock.Set(Utc(12, 2, 3, 30));
        Sweep(fixture);
        var staged = await Current(fixture, Timer);
        Expect(staged, 2, pending: true);
        var paused = await Change(fixture, staged, "pause");
        Assert.AreEqual(WorkspaceRoutineStatus.Paused, paused.Status);
        Expect(paused, 2);
        await Status(HttpStatusCode.Conflict, () => Change(fixture, staged, "revoke"));
        fixture.Clock.Set(Utc(12, 4, 3, 31));
        await fixture.Restart();
        Sweep(fixture, 4);
        var restoredPause = await Current(fixture, Timer);
        Assert.AreEqual(WorkspaceRoutineStatus.Paused, restoredPause.Status);
        Expect(restoredPause, 2);
        var resumed = await Change(fixture, restoredPause, "resume");
        Assert.AreEqual(Utc(12, 5, 3, 30), resumed.NextDue);
        fixture.Clock.Set(Utc(12, 5, 3, 30));
        Sweep(fixture);
        var revoked = await Change(fixture, await Current(fixture, Timer), "revoke");
        Assert.AreEqual(WorkspaceRoutineStatus.Revoked, revoked.Status);
        Sweep(fixture, 4);
        Expect(await Current(fixture, Timer), 2);
        Console.WriteLine("Pausing dropped the Dec 2 pending trigger. Resume set Dec 5 03:30 UTC, then revocation dropped it. Total stayed 2.");
    }

    [TestMethod]
    [DoNotParallelize]
    public async Task DailyRoutineHandlesPacificSpringGapAndFallRepeat()
    {
        await using var fixture = await Fixture.Start(runRoutines: false);
        await fixture.Configure(Writer, Read, Checker);
        fixture.Clock.Set(Utc(3, 8, 9, 59));
        var spring = await Create(fixture, Writer, Timer, new(2, 30), "America/Los_Angeles");
        Assert.AreEqual(Utc(3, 8, 10, 0), spring.NextDue);
        Sweep(fixture, 2);
        Expect(await Current(fixture, Timer), 0);
        fixture.Clock.Set(Utc(3, 8, 10, 0));
        Sweep(fixture, 2);
        var springRun = await Current(fixture, Timer);
        Expect(springRun, 1);
        Assert.AreEqual(spring.NextDue, springRun.RecentRuns[0].TriggeredAt);
        await Change(fixture, springRun, "revoke");
        fixture.Clock.Set(Utc(11, 1, 8, 29));
        var fall = await Create(fixture, Writer, Timer, new(1, 30), "America/Los_Angeles");
        Assert.AreNotEqual(spring.Id, fall.Id);
        Assert.AreEqual(Utc(11, 1, 8, 30), fall.NextDue);
        fixture.Clock.Set(Utc(11, 1, 8, 30));
        Sweep(fixture, 2);
        Expect(await Current(fixture, Timer), 1);
        fixture.Clock.Set(Utc(11, 1, 9, 30));
        Sweep(fixture, 2);
        var fallRun = await Current(fixture, Timer);
        Expect(fallRun, 1);
        Assert.AreEqual(fall.NextDue, fallRun.RecentRuns[0].TriggeredAt);
        Console.WriteLine($"Spring 02:30 moved to {springRun.RecentRuns[0].TriggeredAt:O}. Fall 01:30 ran once at {fallRun.RecentRuns[0].TriggeredAt:O}.");
    }

    [TestMethod]
    [DoNotParallelize]
    public async Task ApprovalRoutineDeduplicatesReplaysSkipsPausedEventsAndRevokesInFlight()
    {
        await using var fixture = await Fixture.Start(runRoutines: false);
        await Denied(() => Create(fixture, Writer, Approval));
        await fixture.Configure(Writer, Write, Queue);
        await fixture.Configure(Publisher, Write, Queue);
        var before = await ApproveNew(fixture, Writer);
        var created = await Create(fixture, Writer, Approval);
        await Status(HttpStatusCode.NotFound, () => fixture.Client.ChangeRoutine(fixture.Account(Publisher), Key(Publisher), created, "pause", Token));
        await fixture.Approve(Writer, before.Id);
        await ApproveNew(fixture, Publisher);
        var unapproved = await fixture.Preview(Writer, Queue);
        Sweep(fixture, 4);
        Expect(await Current(fixture, Approval), 0);

        var approval = await fixture.Approve(Writer, unapproved.Id);
        Sweep(fixture);
        var staged = await Current(fixture, Approval);
        Expect(staged, 0, pending: true);
        Assert.AreEqual($"queue-approved:{created.Id:N}:{approval.Id:N}", staged.PendingKey);
        await fixture.Restart();
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => fixture.Approve(Writer, approval.Id)));
        fixture.Clock.Advance(TimeSpan.FromHours(-1));
        Sweep(fixture, 4);
        var completed = await Current(fixture, Approval);
        Expect(completed, 1);
        var run = completed.RecentRuns.Single();
        Assert.AreEqual(staged.PendingKey, run.Key);
        Assert.AreEqual(approval.ItemNumber, run.QueueItemNumber);
        Assert.AreEqual(approval.ApprovedAt, run.TriggeredAt);
        Assert.AreEqual(run.TriggeredAt, run.CompletedAt);
        Assert.IsNull(run.DocumentCount);
        Console.WriteLine($"Approval {approval.Id:D} for item {approval.ItemNumber} survived worker restart and 8 replays. Total 1.");

        await Change(fixture, completed, "pause");
        var pausedItem = await ApproveNew(fixture, Writer);
        Sweep(fixture, 4);
        var paused = await Current(fixture, Approval);
        Expect(paused, 1);
        await Change(fixture, paused, "resume");
        await fixture.Approve(Writer, pausedItem.Id);
        Sweep(fixture, 4);
        Expect(await Current(fixture, Approval), 1);
        var inFlight = await ApproveNew(fixture, Writer);
        Sweep(fixture);
        var pending = await Current(fixture, Approval);
        Expect(pending, 1, pending: true);
        StringAssert.EndsWith(pending.PendingKey!, $":{inFlight.Id:N}");
        await fixture.Client.Disconnect(fixture.Account(Writer), Key(Writer), Token);
        var revoked = await Current(fixture, Approval);
        Assert.AreEqual(WorkspaceRoutineStatus.Revoked, revoked.Status);
        Expect(revoked, 1);
        await fixture.Restart();
        await fixture.Connect(Writer, Write);
        await fixture.Approve(Writer, inFlight.Id);
        Sweep(fixture, 4);
        Expect(await Current(fixture, Approval), 1);
        await Status(HttpStatusCode.Conflict, () => Change(fixture, revoked, "resume"));
        Assert.HasCount(4, await fixture.Receipts(Writer));
        Console.WriteLine($"Item {pausedItem.ItemNumber} was skipped while paused and item {inFlight.ItemNumber} was dropped on disconnect. Reconnection and replay left total at 1.");
    }

    [TestMethod]
    [DoNotParallelize]
    public async Task HostedRoutineWorkerRunsBothTriggersAndAgentRemovalRetiresTheTimer()
    {
        await using var fixture = await Fixture.Start();
        fixture.Clock.Set(Utc(11, 28, 9, 59));
        await fixture.Configure(Writer, Read | Write, Checker);
        await fixture.Install(Writer, Queue);
        await Create(fixture, Writer, Timer, new(10, 0), "UTC");
        await Create(fixture, Writer, Approval);
        var approval = await ApproveNew(fixture, Writer);
        fixture.Clock.Set(Utc(11, 28, 10, 0));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        WorkspaceRoutineInfo[] routines;
        do
        {
            routines = await fixture.Client.Routines(fixture.Account(Writer), Key(Writer), deadline.Token);
            if (routines.Length == 2 && routines.All(item => item.CompletedCount == 1)) break;
            await Task.Delay(100, deadline.Token);
        } while (true);
        var timer = routines.Single(item => item.Kind == Timer);
        Assert.AreEqual(2, timer.RecentRuns.Single().DocumentCount);
        Assert.AreEqual(approval.ItemNumber, routines.Single(item => item.Kind == Approval).RecentRuns.Single().QueueItemNumber);
        await fixture.Client.Remove(fixture.Account(Writer), Key(Writer), Checker, Token);
        var removed = await Current(fixture, Timer);
        Assert.AreEqual(WorkspaceRoutineStatus.Revoked, removed.Status);
        Expect(removed, 1);
        Console.WriteLine("Hosted worker ran both triggers without a test sweep. Removing Knowledge Checker revoked only the daily routine.");
    }

    private static async Task<QueueReceipt> ApproveNew(Fixture fixture, string account) =>
        await fixture.Approve(account, (await fixture.Preview(account, Queue)).Id);

    private static Task<WorkspaceRoutineInfo> Create(Fixture fixture, string account, WorkspaceRoutineKind kind,
        TimeOnly? time = null, string? zone = null) =>
        fixture.Client.CreateRoutine(fixture.Account(account), Key(account), new(kind, time, zone), Token);

    private static Task<WorkspaceRoutineInfo> Change(Fixture fixture, WorkspaceRoutineInfo state, string command) =>
        fixture.Client.ChangeRoutine(fixture.Account(Writer), Key(Writer), state, command, Token);

    private static async Task<WorkspaceRoutineInfo> Current(Fixture fixture, WorkspaceRoutineKind kind) =>
        (await fixture.Client.Routines(fixture.Account(Writer), Key(Writer), Token)).Single(item => item.Kind == kind);

    private static void Sweep(Fixture fixture, int times = 1)
    {
        var worker = fixture.Services.GetRequiredService<WorkspaceRoutineWorker>();
        for (int i = 0; i < times; i++) worker.Sweep();
    }

    private static void Expect(WorkspaceRoutineInfo routine, long completed, bool pending = false)
    {
        Assert.AreEqual(completed, routine.CompletedCount);
        Assert.AreEqual(pending, routine.PendingKey is not null);
    }

    private static DateTimeOffset Utc(int month, int day, int hour, int minute, int second = 0) =>
        new(2026, month, day, hour, minute, second, TimeSpan.Zero);
}
