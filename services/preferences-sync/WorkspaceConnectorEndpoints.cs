using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using TypeOn.Preferences;

internal static partial class WorkspaceConnectorEndpoints
{
    private const string Destination = QueuePreview.LocalDestination;
    private const ConnectorScope Read = ConnectorScope.ReadEvidence;
    private const ConnectorScope Write = ConnectorScope.CreateReviewItem;
    private static readonly AgentDefinition[] BuiltIns =
    [
        new(AgentDefinition.BuiltInId, 1, "Knowledge Checker",
            "Look up supporting or conflicting passages in the internal library.", Read),
        new(AgentDefinition.QueueAgentId, 1, "Review Queue",
            "Prepare a review queue item and approve it after checking the destination and text.", Write),
    ];
    private static readonly Regex Line = new(@"(?<=[.!?])\s+|[\r\n]+", RegexOptions.CultureInvariant);
    private static readonly Regex Space = new(@"\s+", RegexOptions.CultureInvariant);
    private static readonly Regex Number = new(@"[+\-−]?\p{Nd}+(?:[.,]\p{Nd}+)*", RegexOptions.CultureInvariant);

    public static void MapWorkspaceConnectors(this WebApplication app, string data,
        Func<HttpContext, string?, IResult?> authorize, ManagedPolicies policy, TimeProvider clock)
    {
        var assignments = app.Configuration.GetSection("WorkspaceConnectors:Accounts");
        var documents = ReadDocuments(app.Configuration.GetSection("WorkspaceConnectors:Documents"));
        var gates = new ConcurrentDictionary<(string, string), object>();
        var route = app.MapGroup("/v1/workspace-connectors/{account}");
        route.MapGet("", (HttpContext http, string account) => Use(http, account, session =>
        {
            var grant = session.Grant;
            var catalog = session.CurrentDefinitions.Where(agent => (!agent.Revoked || session.Member.Publisher) &&
                (agent.Scopes & session.Allowed) == agent.Scopes).ToArray();
            return Results.Ok(new ConnectorCatalog(account, session.Member.Organization, session.Member.Group, session.Allowed,
                (grant?.Scopes ?? ConnectorScope.None) & session.Allowed, session.Member.Publisher, catalog,
                session.State.Installs.Where(item => item.Account == account && catalog.Any(agent =>
                    agent.Id == item.Agent.Id && agent.Version == item.Agent.Version)).Select(item => item.Agent).ToArray(),
                session.Documents.Select(document => new ConnectorSource(document.Id, document.Title)).ToArray()));
        }));
        route.MapPost("/connect", (HttpContext http, string account, ConnectWorkspace input) => Use(http, account, session =>
        {
            if (!AgentDefinition.ValidScopes(input.Scopes)) return Results.BadRequest();
            if ((session.Allowed & input.Scopes) != input.Scopes) return Forbidden();
            if (session.Grant?.Scopes != input.Scopes)
                session.Save(InvalidateRoutines(session.State, account) with
                {
                    Grants = [.. session.State.Grants.Where(grant => grant.Account != account), new(account, Guid.NewGuid(), input.Scopes)],
                });
            return Results.NoContent();
        }));
        route.MapPost("/disconnect", (HttpContext http, string account) => Use(http, account, session =>
        {
            if (session.Grant is not null)
                session.Save(InvalidateRoutines(session.State, account) with { Grants = session.State.Grants.Where(grant => grant.Account != account).ToArray(),
                    Actions = session.State.Actions.Where(item => item.Account != account || item.Receipt is not null).ToArray() });
            return Results.NoContent();
        }));
        route.MapGet("/sources/{id}", (HttpContext http, string account, string id) => Use(http, account, session =>
        {
            var document = session.Documents.FirstOrDefault(item => item.Id == id);
            return document is null ? Results.NotFound() : Results.Ok(new ConnectorDocument(document.Id, document.Title, document.Text));
        }));
        route.MapDelete("/sources/{id}", (HttpContext http, string account, string id) => Use(http, account, session =>
        {
            if (!session.Member.Publisher) return Forbidden();
            if (!documents.Any(document => document.Id == id && session.Owns(document))) return Results.NotFound();
            if (!session.State.RemovedSources.Contains(id, StringComparer.Ordinal))
                session.Save(session.State with { RemovedSources = [.. session.State.RemovedSources, id] });
            return Results.NoContent();
        }));
        route.MapPost("/evidence", (HttpContext http, string account, ClaimInput input) => Use(http, account, session =>
        {
            if (!AgentDefinition.ValidText(input.Claim, 600)) return Results.BadRequest();
            if (!session.CanRun(input.AgentId, input.Version, Read) || session.HasProtectedText(input.Claim)) return Forbidden();
            return Results.Ok(CheckEvidence(input.Claim, session.Documents));
        }));
        route.MapPost("/agents/publish", (HttpContext http, string account, AgentPublish input) => Use(http, account, session =>
        {
            if (!session.Member.Publisher) return Forbidden();
            if (!PreferenceAccount.ValidId(input.Id) || BuiltIns.Any(item => input.Id == item.Id) || !AgentDefinition.ValidText(input.Name, 72) ||
                !AgentDefinition.ValidText(input.Instructions, 1600) || !AgentDefinition.ValidScopes(input.Scopes) ||
                input.ExpectedVersion < 0)
                return Results.BadRequest();
            if ((session.Allowed & input.Scopes) != input.Scopes || session.HasProtectedText(input.Instructions) ||
                session.HasProtectedText(input.Name)) return Forbidden();
            var previous = session.State.Definitions.LastOrDefault(agent => agent.Id == input.Id);
            if ((previous?.Version ?? 0) != input.ExpectedVersion) return Results.Conflict();
            if (session.State.Definitions.Length >= 256) return Results.StatusCode(StatusCodes.Status507InsufficientStorage);
            AgentDefinition next = new(input.Id, input.ExpectedVersion + 1, input.Name.Trim(), input.Instructions.Trim(), input.Scopes);
            session.Save(session.State with { Definitions = [.. session.State.Definitions, next],
                Installs = session.State.Installs.Where(item => item.Agent.Id != input.Id).ToArray(),
                Actions = session.State.Actions.Where(item => item.AgentId != input.Id || item.Receipt is not null).ToArray() });
            return Results.Ok(next);
        }));
        route.MapPost("/agents/revoke", (HttpContext http, string account, AgentVersionInput input) => Use(http, account, session =>
        {
            if (!session.Member.Publisher) return Forbidden();
            var agent = session.Published.FirstOrDefault(item => item.Id == input.Id && BuiltIns.All(builtIn => item.Id != builtIn.Id));
            if (agent is null || agent.Version != input.Version) return Results.Conflict();
            session.Save(session.State with { Definitions = session.State.Definitions.Select(item =>
                item == agent ? item with { Revoked = true } : item).ToArray(),
                Installs = session.State.Installs.Where(item => item.Agent.Id != input.Id).ToArray(),
                Actions = session.State.Actions.Where(item => item.AgentId != input.Id || item.Receipt is not null).ToArray() });
            return Results.NoContent();
        }));
        route.MapPost("/agents/install", (HttpContext http, string account, AgentVersionInput input) => Use(http, account, session =>
        {
            var agent = session.Published.FirstOrDefault(item => item.Id == input.Id && item.Version == input.Version);
            if (agent is null) return Results.NotFound();
            if ((session.Allowed & agent.Scopes) != agent.Scopes) return Forbidden();
            if (!session.HasInstalled(input.Id, input.Version))
                session.Save(session.State with { Installs = [.. session.State.Installs.Where(item =>
                    item.Account != account || item.Agent.Id != input.Id), new(account, new(input.Id, input.Version))] });
            return Results.NoContent();
        }));
        route.MapPost("/agents/remove", (HttpContext http, string account, AgentVersionInput input) => Use(http, account, session =>
        {
            if (session.HasInstalled(input.Id, input.Version))
            {
                // Removing an installation invalidates its pending actions, even if it is installed again.
                session.Save(InvalidateRoutines(session.State, account, input.Id) with { Installs = session.State.Installs.Where(item => item.Account != account ||
                    item.Agent != new AgentInstallation(input.Id, input.Version)).ToArray(),
                    Actions = session.State.Actions.Where(item => item.Account != account || item.AgentId != input.Id ||
                        item.Version != input.Version || item.Receipt is not null).ToArray() });
            }
            return Results.NoContent();
        }));
        route.MapPost("/queue/preview", (HttpContext http, string account, QueuePreviewInput input) => Use(http, account, session =>
        {
            if (!AgentDefinition.ValidText(input.Title, 120) || !AgentDefinition.ValidText(input.Body, 4000)) return Results.BadRequest();
            if (!session.CanRun(input.AgentId, input.Version, Write) ||
                session.HasProtectedText(input.Title) || session.HasProtectedText(input.Body)) return Forbidden();
            var actions = session.State.Actions.Where(action => action.Receipt is not null || action.Preview.ExpiresAt > session.Now)
                .ToArray();
            if (actions.Length >= 1024) return Results.StatusCode(StatusCodes.Status507InsufficientStorage);
            QueuePreview preview = new(Guid.NewGuid(), Destination, input.Title, input.Body, session.Now.AddMinutes(5));
            session.Save(session.State with { Actions = [.. actions, new(account, session.Grant!.Id, input.AgentId,
                input.Version, preview, null)] });
            return Results.Ok(preview);
        }));
        route.MapPost("/queue/{id:guid}/cancel", (HttpContext http, string account, Guid id) => Use(http, account, session =>
        {
            var action = session.Find(id);
            if (action is null) return Results.NoContent();
            if (action.Receipt is not null) return Results.Conflict();
            session.Save(session.State with { Actions = session.State.Actions.Where(item => item != action).ToArray() });
            return Results.NoContent();
        }));
        route.MapPost("/queue/{id:guid}/approve", (HttpContext http, string account, Guid id) => Use(http, account, session =>
        {
            var action = session.Find(id);
            if (action is null) return Results.NotFound();
            if (action.Receipt is { } receipt) return Results.Ok(receipt);
            if (session.Grant?.Id != action.GrantId || !session.CanRun(action.AgentId, action.Version, Write) ||
                session.HasProtectedText(action.Preview.Body) || session.HasProtectedText(action.Preview.Title))
                return Forbidden();
            if (action.Preview.ExpiresAt <= session.Now) return Results.StatusCode(StatusCodes.Status410Gone);
            QueueReceipt committed = new(id, session.State.NextItem, Destination, session.Now);
            // The committed action is the local queue item. Its content, approval and receipt are one atomic write.
            session.Save(session.State with { NextItem = checked(session.State.NextItem + 1),
                Actions = session.State.Actions.Select(item => item == action ? action with { Receipt = committed } : item).ToArray() });
            return Results.Ok(committed);
        }));
        route.MapGet("/queue", (HttpContext http, string account) => Use(http, account, session =>
            (session.Allowed & Write) == 0 ? Forbidden() : Results.Ok(session.State.Actions
                .Where(action => action.Account == account && action.Receipt is not null)
                .Select(action => action.Receipt).ToArray())));

        var worker = app.Services.GetRequiredService<WorkspaceRoutineWorker>();
        MapRoutines(route, Use);
        if (assignments.GetChildren().Any())
            worker.Configure(token =>
            {
                foreach (var entry in assignments.GetChildren())
                {
                    token.ThrowIfCancellationRequested();
                    worker.ProcessAccount(() => Access(entry.Key, token, session =>
                    {
                        SweepRoutines(session);
                        return Results.NoContent();
                    }, existingOnly: true));
                }
            });

        IResult Use(HttpContext http, string account, Func<Session, IResult> action)
        {
            if (authorize(http, account) is { } denied) return denied;
            return Access(account, http.RequestAborted, action);
        }

        IResult Access(string account, CancellationToken token, Func<Session, IResult> action, bool existingOnly = false)
        {
            var config = assignments.GetSection(account);
            if (!policy.Allows(account, ManagedFeature.WorkspaceAgents) || config["Organization"] is not { } organization ||
                config["Group"] is not { } group || !PreferenceAccount.ValidId(organization) || !PreferenceAccount.ValidId(group) ||
                config["Role"] is not ("publisher" or "member") || !Enum.TryParse(config["Scopes"], true, out ConnectorScope allowed) ||
                !AgentDefinition.ValidScopes(allowed) || policy.Get(account) is { } managed && !managed.Groups.Contains(group))
                return Forbidden();
            var member = new Member(organization, group, config["Role"] == "publisher");
            lock (gates.GetOrAdd((organization, group), _ => new()))
            {
                token.ThrowIfCancellationRequested();
                string directory = Path.Combine(data, "workspace-connectors", organization, group);
                string path = Path.Combine(directory, "state.json");
                if (existingOnly && !File.Exists(path)) return Results.NoContent();
                Directory.CreateDirectory(directory);
                FileStream ownership;
                try
                {
                    ownership = new FileStream(Path.Combine(directory, "state.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite,
                        FileShare.None);
                }
                catch (IOException) { return Results.StatusCode(StatusCodes.Status503ServiceUnavailable); }
                using (ownership)
                {
                    State state = PreferenceFiles.Read<State>(path) ?? new([], [], [], [], [], 1);
                    var redact = policy.Get(account)?.Redact ?? SensitiveData.None;
                    return action(new(account, member, allowed, state, documents, path, clock.GetUtcNow(), redact));
                }
            }
        }
    }

    private static IResult Forbidden() => Results.StatusCode(StatusCodes.Status403Forbidden);

    private static Document[] ReadDocuments(IConfigurationSection config)
    {
        var sources = config.GetChildren().Select(source =>
        {
            string org = source["Organization"] ?? "";
            string group = source["Group"] ?? "";
            string title = source["Title"] ?? "";
            string text = source["Text"] ?? "";
            string[] readers = (source["Readers"] ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (!PreferenceAccount.ValidId(source.Key) || !PreferenceAccount.ValidId(org) || !PreferenceAccount.ValidId(group) ||
                !AgentDefinition.ValidText(title, 120) || !AgentDefinition.ValidText(text, 16000) ||
                readers.Length > 128 || readers.Any(reader => !PreferenceAccount.ValidId(reader)))
                throw new InvalidOperationException("Invalid internal library document configuration.");
            return new Document(source.Key, org, group, title, text, readers);
        }).ToArray();
        if (sources.Length > 128) throw new InvalidOperationException("The internal library supports up to 128 documents.");
        return sources;
    }

    private static ClaimEvidence CheckEvidence(string claim, IEnumerable<Document> documents)
    {
        string normalized = Normalize(claim);
        string numbers = Number.Replace(normalized, "#");
        var citations = new List<ClaimCitation>();
        // Retrieval is deliberately narrow. A conflicting number needs an otherwise identical statement.
        foreach (var doc in documents)
        {
            foreach (string text in Line.Split(doc.Text))
            {
                string passage = Normalize(text);
                if (passage.Length == 0 || text.Length > 600 || normalized.Length == 0) continue;
                bool matches = normalized == passage;
                bool conflict = !matches && Number.IsMatch(normalized) && Number.IsMatch(passage) &&
                    Number.Replace(passage, "#") == numbers;
                if (matches || conflict) citations.Add(new(doc.Id, doc.Title, text.Trim(), conflict));
            }
        }
        ClaimCitation[] result = [.. citations.Where(item => item.Conflicts).Distinct().Take(4),
            .. citations.Where(item => !item.Conflicts).Distinct().Take(4)];
        return new(result.Any(citation => citation.Conflicts) ? ClaimSupport.Conflicting :
            result.Length > 0 ? ClaimSupport.Supported : ClaimSupport.Insufficient, result);
    }

    private static string Normalize(string text) => Space.Replace(text.Trim().TrimEnd('.', '!', '?'), " ").ToLowerInvariant();

    private sealed record Member(string Organization, string Group, bool Publisher);
    private sealed record Document(string Id, string Organization, string Group, string Title, string Text, string[] Readers);
    private sealed record Grant(string Account, Guid Id, ConnectorScope Scopes);
    private sealed record Install(string Account, AgentInstallation Agent);
    private sealed record ActionEntry(string Account, Guid GrantId, string AgentId, int Version, QueuePreview Preview, QueueReceipt? Receipt);
    private sealed record State(Grant[] Grants, Install[] Installs, AgentDefinition[] Definitions, string[] RemovedSources,
        ActionEntry[] Actions, long NextItem, StoredRoutine[]? Routines = null);

    private sealed class Session(string account, Member member, ConnectorScope allowed, State state, Document[] library,
        string path, DateTimeOffset now, SensitiveData redact)
    {
        public Member Member => member;
        public string Account => account;
        public ConnectorScope Allowed => allowed;
        public State State => state;
        public DateTimeOffset Now => now;
        public Grant? Grant => state.Grants.FirstOrDefault(grant => grant.Account == account);
        public IEnumerable<AgentDefinition> CurrentDefinitions => state.Definitions.GroupBy(agent => agent.Id)
            .Select(group => group.Last()).Concat(BuiltIns);
        public IEnumerable<AgentDefinition> Published => CurrentDefinitions.Where(agent => !agent.Revoked);
        public IEnumerable<Document> Documents => CanUse(Read) ? library.Where(document => Owns(document) &&
            (document.Readers.Length == 0 || document.Readers.Contains(account, StringComparer.Ordinal)) &&
            !state.RemovedSources.Contains(document.Id, StringComparer.Ordinal) &&
            !HasProtectedText(document.Text) && !HasProtectedText(document.Title)) : [];
        public bool Owns(Document document) => document.Organization == member.Organization && document.Group == member.Group;
        public bool HasProtectedText(string text) => ContentRedaction.Apply(text, redact).Ranges.Length != 0;
        public void Save(State value) => PreferenceFiles.Save(path, value);
        public ActionEntry? Find(Guid id) => state.Actions.FirstOrDefault(action => action.Account == account && action.Preview.Id == id);
        public bool HasInstalled(string id, int version) => state.Installs.Any(item =>
            item.Account == account && item.Agent.Id == id && item.Agent.Version == version);
        private bool CanUse(ConnectorScope scope) => (allowed & scope) == scope && Grant is { } grant && (grant.Scopes & scope) == scope;
        public bool CanRun(string id, int version, ConnectorScope scope) => HasInstalled(id, version) && CanUse(scope) &&
            Published.Any(agent => agent.Id == id && agent.Version == version &&
                (agent.Scopes & scope) == scope && (agent.Scopes & allowed) == agent.Scopes);
    }
}
