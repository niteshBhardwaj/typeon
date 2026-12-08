using System.Text.Json.Serialization;

namespace TypeOn.Preferences;

public sealed record ProgressDay(DateOnly Day, int CorrectionsApplied);
public sealed record TeamProgress(int Contributors, int CorrectionsApplied);
public sealed record ProgressReport(string Account, Guid? Consent, DateOnly FirstDay,
    ProgressDay[] Days, bool CanViewTeam, TeamProgress? Team);
public sealed record ProgressConsent(bool? Enabled);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ProgressEvent(Guid Id, Guid Consent, DateTimeOffset OccurredAt);
