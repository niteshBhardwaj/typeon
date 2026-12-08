using System.Text.Json.Serialization;

namespace TypeOn.Preferences;

public enum WorkspaceRoutineKind { DailyLibrarySummary, QueueItemApproved }
public enum WorkspaceRoutineStatus { Active, Paused, Revoked }

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateWorkspaceRoutine(WorkspaceRoutineKind Kind, TimeOnly? LocalTime, string? TimeZone);

public sealed record WorkspaceRoutineRun(string Key, DateTimeOffset TriggeredAt, DateTimeOffset CompletedAt,
    int? DocumentCount, long? QueueItemNumber);

public sealed record WorkspaceRoutineInfo(Guid Id, long Revision, WorkspaceRoutineKind Kind, WorkspaceRoutineStatus Status,
    TimeOnly? LocalTime, string? TimeZone, DateTimeOffset? NextDue, string? PendingKey, long CompletedCount,
    WorkspaceRoutineRun[] RecentRuns);
