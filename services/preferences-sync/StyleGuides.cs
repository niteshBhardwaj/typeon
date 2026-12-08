using System.Collections.Concurrent;
using TypeOn.Guides;
using TypeOn.Preferences;

internal static class StyleGuides
{
    private const string Route = "/v1/style-guides/{account}";
    private const int HistoryLimit = 20;

    public static void MapStyleGuides(this WebApplication app, string data,
        Func<HttpContext, string?, IResult?> authorize, TimeProvider clock)
    {
        var accounts = app.Configuration.GetSection("StyleGuides:Accounts");
        var gates = new ConcurrentDictionary<(string, string), object>();

        app.MapGet(Route, (HttpContext http, string account) =>
            Use(http, account, false, (assignment, history) => Results.Ok(new GuideAccess(account, assignment.Organization,
                assignment.Group, assignment.Publisher, history.LastOrDefault()?.Guide))));

        app.MapGet(Route + "/history", (HttpContext http, string account) =>
            Use(http, account, true, (_, history) => Results.Ok(history.Select(item => item.Version).Reverse().ToArray())));

        app.MapPost(Route + "/preview", (HttpContext http, string account, GuidePack pack) =>
            Use(http, account, true, (assignment, history) =>
            {
                pack.Validate();
                return Results.Ok(new OrganizationGuide(assignment.Organization, assignment.Group,
                    Number(history) + 1, pack));
            }));

        app.MapPost(Route + "/publish", (HttpContext http, string account, GuidePublication input) =>
            Use(http, account, true, (assignment, history) =>
            {
                if (Number(history) != input.ExpectedVersion)
                    return Results.Conflict();
                if (input.Pack is null)
                    return Results.BadRequest();
                input.Pack.Validate();
                return Save(assignment, history, input.Pack, restored: null);
            }));

        app.MapPost(Route + "/rollback", (HttpContext http, string account, GuideRollback input) =>
            Use(http, account, true, (assignment, history) =>
            {
                if (Number(history) != input.ExpectedVersion)
                    return Results.Conflict();
                var target = history.SingleOrDefault(item => item.Version.Version == input.RestoreVersion);
                return target is null ? Results.NotFound() :
                    Save(assignment, history, target.Guide.Pack, target.Version.Version);
            }));

        IResult Use(HttpContext http, string account, bool publish, Func<Assignment, StoredVersion[], IResult> action)
        {
            if (authorize(http, account) is { } denied)
                return denied;
            if (Access(account) is not { } assignment)
                return Results.NotFound();
            lock (gates.GetOrAdd((assignment.Organization, assignment.Group), _ => new()))
            {
                if (Access(account) != assignment)
                    return Results.NotFound();
                if (publish && !assignment.Publisher)
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                http.RequestAborted.ThrowIfCancellationRequested();
                try
                {
                    return action(assignment, PreferenceFiles.Read<StoredVersion[]>(PathFor(assignment)) ?? []);
                }
                catch (InvalidDataException error)
                {
                    return Results.BadRequest(new { error = error.Message });
                }
            }
        }

        IResult Save(Assignment assignment, StoredVersion[] history, GuidePack pack, long? restored)
        {
            long number = checked(Number(history) + 1);
            var guide = new OrganizationGuide(assignment.Organization, assignment.Group, number, pack);
            var entry = new StoredVersion(new GuideVersion(number, restored, clock.GetUtcNow()), guide);
            PreferenceFiles.Save<StoredVersion[]>(PathFor(assignment), [.. history.TakeLast(HistoryLimit - 1), entry]);
            return Results.Ok(guide);
        }

        Assignment? Access(string account)
        {
            var configured = accounts.GetSection(account);
            string? organization = configured["Organization"];
            string? group = configured["Group"];
            return organization is not null && group is not null && PreferenceAccount.ValidId(organization) &&
                PreferenceAccount.ValidId(group) && configured["Role"] is "reader" or "publisher"
                ? new(organization, group, configured["Role"] == "publisher") : null;
        }

        string PathFor(Assignment assignment) =>
            Path.Combine(data, "style-guides", assignment.Organization, assignment.Group + ".json");
    }

    private static long Number(StoredVersion[] history) => history.LastOrDefault()?.Version.Version ?? 0;
    private sealed record Assignment(string Organization, string Group, bool Publisher);
    private sealed record StoredVersion(GuideVersion Version, OrganizationGuide Guide);
}
