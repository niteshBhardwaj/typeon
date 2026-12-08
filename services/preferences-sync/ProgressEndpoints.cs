using TypeOn.Preferences;

internal static class ProgressEndpoints
{
    public static void MapProgress(this WebApplication app, string data, Func<HttpContext, string?, IResult?> authorize, TimeProvider clock)
    {
        const string route = "/v1/progress/{account}";
        const int maximumEvents = 25_000;
        var gate = new object();
        var assignments = app.Configuration.GetSection("Reporting:Accounts");

        app.MapGet(route, (HttpContext http, string account) =>
            Use(http, account, (state, _, now) => Results.Ok(Report(account, state, now))));
        app.MapPut(route + "/consent", (HttpContext http, string account, ProgressConsent input) =>
            Use(http, account, (state, path, now) =>
            {
                if (input.Enabled is not { } enabled) return Results.BadRequest();
                if (enabled != (state.Consent is not null))
                {
                    state = enabled ? new(Guid.NewGuid(), now, []) : Empty;
                    PreferenceFiles.Save(path, state);
                }
                return Results.Ok(Report(account, state, now));
            }));
        app.MapPost(route + "/events", (HttpContext http, string account, ProgressEvent input) =>
            Use(http, account, (state, path, now) =>
            {
                if (state.Consent is null || input.Consent != state.Consent)
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (input.Id == Guid.Empty || input.OccurredAt < state.Since - TimeSpan.FromMinutes(2) ||
                    input.OccurredAt < now - TimeSpan.FromHours(48) || input.OccurredAt > now + TimeSpan.FromMinutes(2))
                    return Results.BadRequest();
                var first = Day(now).AddDays(-29);
                var current = state.Events.Where(item => item.Day >= first).ToArray();
                if (current.Any(item => item.Id == input.Id)) return Results.NoContent();
                if (current.Length >= maximumEvents) return Results.StatusCode(StatusCodes.Status429TooManyRequests);
                PreferenceFiles.Save(path, state with { Events = [.. current, new Receipt(input.Id, Day(now))] });
                return Results.NoContent();
            }));

        IResult Use(HttpContext http, string account, Func<State, string, DateTimeOffset, IResult> action)
        {
            if (authorize(http, account) is { } denied) return denied;
            lock (gate)
            {
                http.RequestAborted.ThrowIfCancellationRequested();
                string path = PathFor(account);
                try { return action(PreferenceFiles.Read<State>(path) ?? Empty, path, clock.GetUtcNow()); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
                { return Results.StatusCode(StatusCodes.Status503ServiceUnavailable); }
            }
        }

        ProgressReport Report(string account, State state, DateTimeOffset now)
        {
            DateOnly first = Day(now).AddDays(-29);
            var days = state.Events.Where(item => item.Day >= first).GroupBy(item => item.Day).OrderBy(group => group.Key)
                .Select(group => new ProgressDay(group.Key, group.Count())).ToArray();
            var manager = Assignment(account);
            bool canViewTeam = manager?.Role == "manager";
            TeamProgress? team = null;
            if (canViewTeam && manager is not null)
            {
                var optedIn = assignments.GetChildren().Where(entry => PreferenceAccount.ValidId(entry.Key))
                    .Select(entry => (entry.Key, Member: Assignment(entry.Key)))
                    .Where(entry => entry.Member is { } member && member.Organization == manager.Organization && member.Group == manager.Group)
                    .Select(entry => PreferenceFiles.Read<State>(PathFor(entry.Key))).Where(entry => entry?.Consent is not null)
                    .Select(entry => entry!.Events.Count(item => item.Day >= first)).Where(count => count > 0).ToArray();
                if (optedIn.Length >= 2)
                    team = new(optedIn.Length, optedIn.Sum());
            }
            return new(account, state.Consent, first, days, canViewTeam, team);
        }

        Member? Assignment(string account)
        {
            var configured = assignments.GetSection(account);
            return configured["Organization"] is { } organization && PreferenceAccount.ValidId(organization) &&
                configured["Group"] is { } group && PreferenceAccount.ValidId(group) &&
                configured["Role"] is "member" or "manager" ? new(organization, group, configured["Role"]!) : null;
        }

        string PathFor(string account) => Path.Combine(data, "progress", account + ".json");
    }

    private static DateOnly Day(DateTimeOffset time) => DateOnly.FromDateTime(time.UtcDateTime);
    private static readonly State Empty = new(null, DateTimeOffset.MinValue, []);
    private sealed record Member(string Organization, string Group, string Role);
    private sealed record Receipt(Guid Id, DateOnly Day);
    private sealed record State(Guid? Consent, DateTimeOffset Since, Receipt[] Events);
}
