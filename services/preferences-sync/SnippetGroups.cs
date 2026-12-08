using System.Collections.Concurrent;
using System.Text.Json;
using TypeOn.Preferences;
using TypeOn.Snippets;

internal static class SnippetGroups
{
    public static void MapSnippetGroups(this WebApplication app, string data, Func<HttpContext, string?, IResult?> authorize)
    {
        var gates = new ConcurrentDictionary<string, object>(StringComparer.Ordinal);
        var policy = app.Configuration.GetSection("SnippetGroups");

        string? Role(string group, string account) => PreferenceAccount.ValidId(group)
            ? policy.GetSection(group).GetSection("Members")[account]
            : null;
        string PathFor(string group) => Path.Combine(data, "snippet-groups", group + ".json");
        object Gate(string group) => gates.GetOrAdd(group, _ => new());
        SnippetCollection Read(string group) => SnippetCollection.Read(PathFor(group));

        app.MapGet("/v1/snippets/{account}", (HttpContext http, string account) =>
        {
            if (authorize(http, account) is { } denied)
                return denied;
            var groups = new List<SnippetGroup>();
            foreach (var group in policy.GetChildren())
            {
                string? role = Role(group.Key, account);
                if (role is not ("reader" or "editor"))
                    continue;
                // Publication is atomic. Readers see the previous or next complete collection.
                lock (Gate(group.Key))
                    groups.Add(new(group.Key, role == "editor", Read(group.Key).Snippets));
            }
            return Results.Ok(new SnippetCatalog(account, [.. groups]));
        });

        app.MapPut("/v1/snippets/{account}/{group}/{id:guid}", (HttpContext http, string account, string group, Guid id, Snippet snippet) =>
        {
            if (authorize(http, account) is { } denied)
                return denied;
            if (Role(group, account) is not ("reader" or "editor"))
                return Results.NotFound();
            lock (Gate(group))
            {
                if (Role(group, account) != "editor")
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                try
                {
                    if (snippet.Id != id)
                        return Results.BadRequest();
                    snippet.Validate();
                    var collection = Read(group);
                    Snippet[] current = collection.Snippets;
                    int index = Array.FindIndex(current, item => item.Id == id);
                    if ((index < 0 ? 0 : current[index].Version) != snippet.Version || snippet.Version == int.MaxValue ||
                        (index < 0 && current.Length >= SnippetCollection.Capacity) ||
                        current.Any(item => item.Id != id && item.Keyword.Equals(snippet.Keyword, StringComparison.OrdinalIgnoreCase)))
                        return Results.Conflict();
                    var published = snippet with { Version = snippet.Version + 1 };
                    if (index < 0)
                        current = [.. current, published];
                    else
                        current[index] = published;
                    (collection with { Snippets = current }).Save(PathFor(group));
                    return Results.Ok(published);
                }
                catch (InvalidDataException)
                {
                    return Results.BadRequest();
                }
            }
        });

        app.MapPost("/v1/snippets/{account}/{group}/imports", async (HttpContext http, string account, string group) =>
        {
            if (AuthorizeEditor(http, account, group) is { } denied)
                return denied;
            if (!http.Request.HasJsonContentType())
                return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
            if (http.Request.ContentLength > SnippetImport.MaximumBytes)
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);

            SnippetImport import;
            try
            {
                import = await SnippetImport.ReadAsync(http.Request.Body, http.RequestAborted);
            }
            catch (JsonException)
            {
                return Results.BadRequest(new { error = "Choose a well-formed UTF-8 JSON file." });
            }
            catch (InvalidDataException error)
            {
                return Results.BadRequest(new { error = error.Message });
            }
            lock (Gate(group))
            {
                if (AuthorizeEditor(http, account, group) is { } rejected)
                    return rejected;
                http.RequestAborted.ThrowIfCancellationRequested();
                var collection = Read(group);
                var (replacement, result) = import.Apply(collection, account);
                if (!ReferenceEquals(collection, replacement))
                    replacement.Save(PathFor(group));
                return Results.Ok(result);
            }
        });

        app.MapPost("/v1/snippets/{account}/{group}/imports/{receipt:guid}/undo",
            (HttpContext http, string account, string group, Guid receipt) =>
            {
                if (AuthorizeEditor(http, account, group) is { } denied)
                    return denied;
                lock (Gate(group))
                {
                    if (AuthorizeEditor(http, account, group) is { } rejected)
                        return rejected;
                    http.RequestAborted.ThrowIfCancellationRequested();
                    if (Read(group).UndoImport(receipt, account) is not { } replacement)
                        return Results.Conflict();
                    replacement.Save(PathFor(group));
                    return Results.NoContent();
                }
            });

        IResult? AuthorizeEditor(HttpContext http, string account, string group)
        {
            if (authorize(http, account) is { } denied)
                return denied;
            return Role(group, account) switch
            {
                "editor" => null,
                "reader" => Results.StatusCode(StatusCodes.Status403Forbidden),
                _ => Results.NotFound(),
            };
        }
    }
}
