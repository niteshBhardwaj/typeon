using TypeOn.Preferences;

internal static class SharedDraftEndpoints
{
    private const int MaxGrants = 20;
    private const int MaxComments = 100;
    private static readonly System.Text.UTF8Encoding Utf8 = new(false, true);

    public static void MapSharedDrafts(this WebApplication app, string data,
        Func<HttpContext, string?, IResult?> authorize, Func<string, bool> personalAccount, TimeProvider clock)
    {
        var memberships = app.Configuration.GetSection("DraftSharing:Accounts");
        var gates = Enumerable.Range(0, 64).Select(_ => new object()).ToArray();
        var route = app.MapGroup("/v1/drafts/{account}");
        route.MapGet("", (HttpContext http, string account) => Use(http, account, (group, directory) =>
        {
            if (!Directory.Exists(directory))
                return Results.Ok(Array.Empty<SharedDraftInfo>());
            var result = new List<SharedDraftInfo>();
            foreach (string path in Directory.EnumerateFiles(directory, "*.json"))
            {
                var draft = Read(path);
                if (draft is not null && Access(draft, group, account) is { } access)
                    result.Add(Info(draft, access));
            }
            return Results.Ok(result.OrderBy(info => info.Title, StringComparer.OrdinalIgnoreCase).ThenBy(info => info.Id));
        }));

        route.MapPost("", (HttpContext http, string account, ShareDraftInput input) => Use(http, account, (group, directory) =>
        {
            string? title = input.Title?.Trim();
            if (title is null || !ValidText(title, SharedDraft.MaxTitleLength, allowBlank: false) || title.Any(char.IsControl) ||
                !ValidText(input.Text, SharedDraft.MaxLength, allowBlank: true))
                return Results.BadRequest();
            var draft = new StoredDraft(Guid.NewGuid(), account, title, 1, input.Text, [], []);
            PreferenceFiles.Save(PathFor(directory, draft.Id), draft);
            return Results.Ok(View(draft, group, DraftAccess.Owner));
        }));

        route.MapGet("/{id:guid}", (HttpContext http, string account, Guid id) =>
            UseDraft(http, account, id, DraftAccess.View, (draft, group, _, access) => Results.Ok(View(draft, group, access))));

        route.MapPut("/{id:guid}", (HttpContext http, string account, Guid id, SharedDraftEdit input) =>
            UseDraft(http, account, id, DraftAccess.Edit, (draft, group, path, access) =>
            {
                if (!ValidText(input.Text, SharedDraft.MaxLength, allowBlank: true))
                    return Results.BadRequest();
                if (draft.Revision != input.ExpectedRevision)
                    return Results.Conflict();
                if (draft.Text != input.Text)
                {
                    draft = draft with { Revision = checked(draft.Revision + 1), Text = input.Text };
                    PreferenceFiles.Save(path, draft);
                }
                return Results.Ok(View(draft, group, access));
            }));

        route.MapPost("/{id:guid}/comments", (HttpContext http, string account, Guid id, SharedDraftCommentInput input) =>
            UseDraft(http, account, id, DraftAccess.Comment, (draft, group, path, access) =>
            {
                string? text = input.Text?.Trim();
                if (!ValidText(text, SharedDraft.MaxCommentLength, allowBlank: false))
                    return Results.BadRequest();
                if (draft.Revision != input.ExpectedRevision || draft.Comments.Length >= MaxComments)
                    return Results.Conflict();
                var comment = new SharedDraftComment(account, draft.Revision, text!, clock.GetUtcNow());
                draft = draft with { Comments = [.. draft.Comments, comment] };
                PreferenceFiles.Save(path, draft);
                return Results.Ok(View(draft, group, access));
            }));

        route.MapPut("/{id:guid}/access", (HttpContext http, string account, Guid id, SharedDraftGrantInput input) =>
            UseDraft(http, account, id, DraftAccess.Owner, (draft, group, path, access) =>
            {
                if (!PreferenceAccount.ValidId(input.Account) || input.Account == account ||
                    input.Access is not (null or DraftAccess.View or DraftAccess.Comment or DraftAccess.Edit))
                    return Results.BadRequest();
                if (input.Access is not null && Group(input.Account) != group)
                    return Results.NotFound();
                var grants = draft.Grants.Where(grant => grant.Account != input.Account).ToList();
                if (input.Access is { } role)
                    grants.Add(new(input.Account, role));
                if (grants.Count > MaxGrants)
                    return Results.Conflict();
                draft = draft with { Grants = grants.ToArray() };
                PreferenceFiles.Save(path, draft);
                return Results.Ok(View(draft, group, access));
            }));

        string? Group(string account)
        {
            string? group = memberships[account];
            return PreferenceAccount.ValidId(group!) && personalAccount(account) ? group : null;
        }

        IResult Use(HttpContext http, string account, Func<string, string, IResult> action)
        {
            if (authorize(http, account) is { } denied)
                return denied;
            if (Group(account) is not { } group)
                return Results.NotFound();
            http.RequestAborted.ThrowIfCancellationRequested();
            try
            {
                return action(group, Path.Combine(data, "shared-drafts", group));
            }
            catch (IOException)
            {
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
        }

        IResult UseDraft(HttpContext http, string account, Guid id, DraftAccess minimum,
            Func<StoredDraft, string, string, DraftAccess, IResult> action) => Use(http, account, (group, directory) =>
        {
            string path = PathFor(directory, id);
            lock (gates[(int)((uint)id.GetHashCode() % (uint)gates.Length)])
            {
                if (Read(path) is not { } observed || Access(observed, group, account) is null)
                    return Results.NotFound();
                using var lease = new FileStream(Path.ChangeExtension(path, ".lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
                http.RequestAborted.ThrowIfCancellationRequested();
                if (Read(path) is not { } draft || Access(draft, group, account) is not { } access)
                    return Results.NotFound();
                return access < minimum ? Results.StatusCode(StatusCodes.Status403Forbidden) : action(draft, group, path, access);
            }
        });

        DraftAccess? Access(StoredDraft draft, string group, string account) =>
            Group(draft.Owner) != group ? null : account == draft.Owner ? DraftAccess.Owner :
            draft.Grants.FirstOrDefault(grant => grant.Account == account)?.Access;

        SharedDraft View(StoredDraft draft, string group, DraftAccess access) =>
            new(Info(draft, access), draft.Text, access == DraftAccess.Owner ?
                draft.Grants.Where(grant => Group(grant.Account) == group).ToArray() : [], draft.Comments);
    }

    private static StoredDraft? Read(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return System.Text.Json.JsonSerializer.Deserialize<StoredDraft>(stream, PreferenceFiles.Json);
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static bool ValidText(string? text, int limit, bool allowBlank)
    {
        if (text is null || text.Length > limit || text.Contains('\0') || (!allowBlank && string.IsNullOrWhiteSpace(text)))
            return false;
        try
        {
            Utf8.GetByteCount(text);
            return true;
        }
        catch (System.Text.EncoderFallbackException) { return false; }
    }

    private static string PathFor(string directory, Guid id) => Path.Combine(directory, id.ToString("N") + ".json");
    private static SharedDraftInfo Info(StoredDraft draft, DraftAccess access) => new(draft.Id, draft.Title, access, draft.Revision);
    private sealed record StoredDraft(Guid Id, string Owner, string Title, long Revision, string Text,
        SharedDraftGrant[] Grants, SharedDraftComment[] Comments);
}
