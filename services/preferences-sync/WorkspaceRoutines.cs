using System.Globalization;
using TypeOn.Preferences;

internal static partial class WorkspaceConnectorEndpoints
{
    private const int RecentRoutineRuns = 20;

    private static void MapRoutines(RouteGroupBuilder route, Func<HttpContext, string, Func<Session, IResult>, IResult> use)
    {
        route.MapGet("/routines", (HttpContext http, string account) =>
            use(http, account, session => Results.Ok(OwnRoutines(session).Select(View).ToArray())));
        route.MapPost("/routines", (HttpContext http, string account, CreateWorkspaceRoutine input) =>
            use(http, account, session =>
            {
                if (!Enum.IsDefined(input.Kind)) return Results.BadRequest();
                TimeZoneInfo? zone = RoutineCalendar.Find(input.TimeZone);
                bool timer = input.Kind == WorkspaceRoutineKind.DailyLibrarySummary;
                if (timer ? zone is null || input.LocalTime is null || input.LocalTime.Value.Ticks % TimeSpan.TicksPerMinute != 0 :
                    input.LocalTime is not null || input.TimeZone is not null)
                    return Results.BadRequest();
                if (!CanRunRoutine(session, input.Kind) || session.Grant is not { } grant) return Forbidden();
                var previous = OwnRoutines(session).FirstOrDefault(value => value.Kind == input.Kind);
                if (previous is { Status: not WorkspaceRoutineStatus.Revoked }) return Results.Conflict();

                var routine = new StoredRoutine(account, Guid.NewGuid(), 1, grant.Id, input.Kind, WorkspaceRoutineStatus.Active,
                    input.LocalTime, zone?.Id, timer ? RoutineCalendar.Next(session.Now, input.LocalTime!.Value, zone!) : null,
                    session.State.NextItem - 1, null, 0, []);
                session.Save(session.State with { Routines =
                    [.. AllRoutines(session.State).Where(item => item != previous), routine] });
                return Results.Ok(View(routine));
            }));
        route.MapPost("/routines/{id:guid}/{revision:long}/{command}", (HttpContext http, string account, Guid id, long revision, string command) =>
            use(http, account, session =>
            {
                var routine = OwnRoutines(session).FirstOrDefault(item => item.Id == id);
                if (routine is null) return Results.NotFound();
                if (routine.Revision != revision) return Results.Conflict();
                var updated = command switch
                {
                    "pause" when routine.Status == WorkspaceRoutineStatus.Active =>
                        routine with { Status = WorkspaceRoutineStatus.Paused, Pending = null },
                    "resume" when routine.Status == WorkspaceRoutineStatus.Paused && HasRoutineAccess(session, routine) =>
                        ResumeRoutine(session, routine),
                    "revoke" when routine.Status != WorkspaceRoutineStatus.Revoked => RevokeRoutine(routine),
                    _ => null,
                };
                if (updated is null) return Results.Conflict();
                if (command != "revoke") updated = updated with { Revision = checked(routine.Revision + 1) };
                session.Save(session.State with { Routines = ReplaceRoutine(AllRoutines(session.State), updated) });
                return Results.Ok(View(updated));
            }));
    }

    private static StoredRoutine? ResumeRoutine(Session session, StoredRoutine routine)
    {
        DateOnly? next = routine.NextDate;
        if (routine.LocalTime is { } time)
        {
            if (RoutineCalendar.Find(routine.TimeZone) is not { } zone) return null;
            var candidate = RoutineCalendar.Next(session.Now, time, zone);
            if (next is null || candidate > next) next = candidate;
        }
        return routine with { Status = WorkspaceRoutineStatus.Active, NextDate = next, LastQueueItem = session.State.NextItem - 1 };
    }

    private static void SweepRoutines(Session session)
    {
        var updated = AllRoutines(session.State);
        foreach (var routine in OwnRoutines(session))
        {
            var next = AdvanceRoutine(session, routine);
            if (!ReferenceEquals(next, routine))
                updated = ReplaceRoutine(updated, next);
        }
        if (!ReferenceEquals(updated, AllRoutines(session.State)))
            session.Save(session.State with { Routines = updated });
    }

    private static StoredRoutine AdvanceRoutine(Session session, StoredRoutine routine)
    {
        if (routine.Status == WorkspaceRoutineStatus.Revoked) return routine;
        if (!HasRoutineAccess(session, routine)) return RevokeRoutine(routine);
        if (routine.Status != WorkspaceRoutineStatus.Active) return routine;

        if (routine.Pending is { } pending)
        {
            // A selection and its result are separate checkpoints. Recheck access under the same lock as connector changes.
            if (pending.QueueItemNumber is null && pending.At > session.Now) return routine;
            int? documents = pending.QueueItemNumber is null ? session.Documents.Count() : null;
            var completedAt = pending.At > session.Now ? pending.At : session.Now;
            var run = new WorkspaceRoutineRun(pending.Key, pending.At, completedAt, documents, pending.QueueItemNumber);
            return routine with { Pending = null, CompletedCount = checked(routine.CompletedCount + 1),
                RecentRuns = [run, .. routine.RecentRuns.Take(RecentRoutineRuns - 1)] };
        }

        if (routine.Kind == WorkspaceRoutineKind.QueueItemApproved)
        {
            var approval = session.State.Actions.Where(action => action.Account == routine.Account &&
                action.GrantId == routine.GrantId && action.Receipt is { } receipt && receipt.ItemNumber > routine.LastQueueItem)
                .Select(action => action.Receipt!).MinBy(receipt => receipt.ItemNumber);
            return approval is null ? routine : routine with { LastQueueItem = approval.ItemNumber,
                Pending = new($"queue-approved:{routine.Id:N}:{approval.Id:N}", approval.ApprovedAt, approval.ItemNumber) };
        }

        if (RoutineCalendar.Find(routine.TimeZone) is not { } zone ||
            routine.LocalTime is not { } time || routine.NextDate is not { } nextDate)
            return RevokeRoutine(routine);
        var dueDay = RoutineCalendar.LocalDate(session.Now, zone);
        if (dueDay < nextDate) return routine;
        var dueAt = RoutineCalendar.Due(dueDay, time, zone);
        if (dueAt > session.Now)
        {
            dueDay = dueDay.AddDays(-1);
            if (dueDay < nextDate) return routine;
            dueAt = RoutineCalendar.Due(dueDay, time, zone);
        }
        if (dueAt > session.Now) return routine;
        string dateKey = dueDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return routine with { NextDate = dueDay.AddDays(1), Pending = new($"timer:{routine.Id:N}:{dateKey}", dueAt, null) };
    }

    private static WorkspaceRoutineInfo View(StoredRoutine routine)
    {
        DateTimeOffset? next = routine.Status == WorkspaceRoutineStatus.Active && routine.NextDate is { } date &&
            routine.LocalTime is { } time && RoutineCalendar.Find(routine.TimeZone) is { } zone
            ? RoutineCalendar.Due(date, time, zone) : null;
        return new(routine.Id, routine.Revision, routine.Kind, routine.Status, routine.LocalTime, routine.TimeZone, next,
            routine.Pending?.Key, routine.CompletedCount, routine.RecentRuns);
    }

    private static State InvalidateRoutines(State state, string account, string? agent = null)
    {
        if (state.Routines is null) return state;
        var items = state.Routines.Select(routine => routine.Account == account && routine.Status != WorkspaceRoutineStatus.Revoked &&
            (agent is null || agent == RoutineAgent(routine.Kind)) ? RevokeRoutine(routine) : routine).ToArray();
        return state with { Routines = items };
    }

    private static StoredRoutine RevokeRoutine(StoredRoutine routine) =>
        routine with { Status = WorkspaceRoutineStatus.Revoked, Pending = null, Revision = checked(routine.Revision + 1) };

    private static string RoutineAgent(WorkspaceRoutineKind kind) => kind == WorkspaceRoutineKind.DailyLibrarySummary
        ? AgentDefinition.BuiltInId : AgentDefinition.QueueAgentId;

    private static bool CanRunRoutine(Session session, WorkspaceRoutineKind kind) => session.CanRun(RoutineAgent(kind), 1,
        kind == WorkspaceRoutineKind.DailyLibrarySummary ? Read : Write);

    private static bool HasRoutineAccess(Session session, StoredRoutine routine) => session.Grant?.Id == routine.GrantId &&
        CanRunRoutine(session, routine.Kind);

    private static StoredRoutine[] AllRoutines(State state) => state.Routines ?? [];
    private static IEnumerable<StoredRoutine> OwnRoutines(Session session) =>
        AllRoutines(session.State).Where(routine => routine.Account == session.Account);

    private static StoredRoutine[] ReplaceRoutine(StoredRoutine[] routines, StoredRoutine value) =>
        routines.Select(item => item.Id == value.Id ? value : item).ToArray();

    private sealed record RoutineTrigger(string Key, DateTimeOffset At, long? QueueItemNumber);
    private sealed record StoredRoutine(string Account, Guid Id, long Revision, Guid GrantId, WorkspaceRoutineKind Kind,
        WorkspaceRoutineStatus Status, TimeOnly? LocalTime, string? TimeZone, DateOnly? NextDate, long LastQueueItem,
        RoutineTrigger? Pending, long CompletedCount, WorkspaceRoutineRun[] RecentRuns);
}
