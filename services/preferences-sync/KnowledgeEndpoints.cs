using System.Collections.Concurrent;
using TypeOn.Preferences;

internal static class KnowledgeEndpoints
{
    public static void MapKnowledge(this WebApplication app, string data, Func<HttpContext, string?, IResult?> authorize, TimeProvider clock)
    {
        const string route = "/v1/knowledge/{account}";
        var gates = new ConcurrentDictionary<(string, string), object>();
        var members = app.Configuration.GetSection("Knowledge:Accounts");

        app.MapGet(route, (HttpContext http, string account) =>
            Use(http, account, false, (_, _, _) => null));
        app.MapGet(route + "/admin", (HttpContext http, string account) =>
            Use(http, account, true, (_, _, _) => null));
        app.MapPost(route + "/import", (HttpContext http, string account, KnowledgeImport input) =>
            Use(http, account, true, (catalog, path, now) =>
            {
                if (catalog.Version != input.ExpectedVersion) return Results.Conflict();
                KnowledgeCatalog.ValidateTerms(input.Terms);
                if (input.Terms.Length == 0 || input.Terms.Any(term => term.ExpiresAt <= now)) return Results.BadRequest();
                var updated = catalog.Terms.ToDictionary(term => term.Id, StringComparer.Ordinal);
                foreach (var term in input.Terms) updated[term.Id] = term;
                return Save(catalog, path, updated.Values);
            }));
        app.MapPost(route + "/revoke", (HttpContext http, string account, KnowledgeRemoval input) =>
            Use(http, account, true, (catalog, path, _) =>
            {
                if (catalog.Version != input.ExpectedVersion) return Results.Conflict();
                if (!catalog.Terms.Any(term => term.Id == input.Id)) return Results.NotFound();
                return Save(catalog, path, catalog.Terms.Where(term => term.Id != input.Id));
            }));

        IResult Use(HttpContext http, string account, bool admin, Func<Stored, string, DateTimeOffset, IResult?> action)
        {
            if (authorize(http, account) is { } denied) return denied;
            if (Assignment(account) is not { } member) return Results.NotFound();
            lock (gates.GetOrAdd((member.Organization, member.Group), _ => new()))
            {
                if (Assignment(account) != member) return Results.NotFound();
                if (admin && !member.Editor) return Results.StatusCode(StatusCodes.Status403Forbidden);
                http.RequestAborted.ThrowIfCancellationRequested();
                var now = clock.GetUtcNow();
                string path = Path.Combine(data, "knowledge", member.Organization, member.Group + ".json");
                try
                {
                    var catalog = PreferenceFiles.Read<Stored>(path) ?? new(0, []);
                    return action(catalog, path, now) ?? Results.Ok(new KnowledgeCatalog(account, member.Organization,
                        member.Group, catalog.Version, now, admin ? catalog.Terms :
                        catalog.Terms.Where(term => term.ExpiresAt is null || term.ExpiresAt > now).ToArray()));
                }
                catch (InvalidDataException error)
                {
                    return Results.BadRequest(new { error = error.Message });
                }
            }
        }

        static IResult Save(Stored current, string path, IEnumerable<KnowledgeTerm> terms)
        {
            var next = new Stored(checked(current.Version + 1), terms.OrderBy(term => term.Id, StringComparer.Ordinal).ToArray());
            KnowledgeCatalog.ValidateTerms(next.Terms);
            PreferenceFiles.Save(path, next);
            return Results.Ok(next);
        }

        Member? Assignment(string account)
        {
            var config = members.GetSection(account);
            return config["Organization"] is { } organization && PreferenceAccount.ValidId(organization) &&
                config["Group"] is { } group && PreferenceAccount.ValidId(group) &&
                config["Role"] is "reader" or "editor" ? new(organization, group, config["Role"] == "editor") : null;
        }
    }

    private sealed record Member(string Organization, string Group, bool Editor);
    private sealed record Stored(long Version, KnowledgeTerm[] Terms);
}
