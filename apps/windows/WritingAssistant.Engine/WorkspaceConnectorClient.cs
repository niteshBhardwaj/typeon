using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using TypeOn.Preferences;

namespace WritingAssistant.Engine;

public sealed class WorkspaceConnectorClient
{
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(5),
        MaxResponseContentBufferSize = 1024 * 1024,
    };

    public async Task<ConnectorCatalog> Read(PreferenceAccount account, string key, CancellationToken token)
    {
        var catalog = await Get<ConnectorCatalog>(account, key, "", token).ConfigureAwait(false);
        if (catalog.Account != account.Id || catalog.Agents is null || catalog.Installed is null || catalog.Sources is null)
            throw new InvalidDataException("The workspace catalog does not match this account.");
        return catalog;
    }

    public Task Connect(PreferenceAccount account, string key, ConnectorScope scopes, CancellationToken token) =>
        Change(account, key, HttpMethod.Post, "/connect", new ConnectWorkspace(scopes), token);

    public Task Disconnect(PreferenceAccount account, string key, CancellationToken token) =>
        Change(account, key, HttpMethod.Post, "/disconnect", null, token);

    public Task<ConnectorDocument> ReadSource(PreferenceAccount account, string key, string id, CancellationToken token) =>
        Get<ConnectorDocument>(account, key, "/sources/" + SafeId(id), token);

    public Task RemoveSource(PreferenceAccount account, string key, string id, CancellationToken token) =>
        Change(account, key, HttpMethod.Delete, "/sources/" + SafeId(id), null, token);

    public Task<AgentDefinition> Publish(PreferenceAccount account, string key, AgentPublish input, CancellationToken token) =>
        Post<AgentDefinition>(account, key, "/agents/publish", input, token);

    public Task Revoke(PreferenceAccount account, string key, AgentVersionInput agent, CancellationToken token) =>
        Change(account, key, HttpMethod.Post, "/agents/revoke", agent, token);

    public Task Install(PreferenceAccount account, string key, AgentVersionInput agent, CancellationToken token) =>
        Change(account, key, HttpMethod.Post, "/agents/install", agent, token);

    public Task Remove(PreferenceAccount account, string key, AgentVersionInput agent, CancellationToken token) =>
        Change(account, key, HttpMethod.Post, "/agents/remove", agent, token);

    public Task<ClaimEvidence> Evidence(PreferenceAccount account, string key, ClaimInput input, CancellationToken token) =>
        Post<ClaimEvidence>(account, key, "/evidence", input, token);

    public Task<QueuePreview> Preview(PreferenceAccount account, string key, QueuePreviewInput input, CancellationToken token) =>
        Post<QueuePreview>(account, key, "/queue/preview", input, token);

    public async Task<QueueReceipt> Approve(PreferenceAccount account, string key, Guid id, CancellationToken token)
    {
        string route = $"/queue/{id:D}/approve";
        try { return await Post<QueueReceipt>(account, key, route, null, token).ConfigureAwait(false); }
        catch (HttpRequestException error) when (!token.IsCancellationRequested &&
            error.StatusCode is null or HttpStatusCode.ServiceUnavailable)
        {
            return await Post<QueueReceipt>(account, key, route, null, token).ConfigureAwait(false);
        }
    }

    public Task Cancel(PreferenceAccount account, string key, Guid id, CancellationToken token) =>
        Change(account, key, HttpMethod.Post, $"/queue/{id:D}/cancel", null, token);

    public Task<QueueReceipt[]> Receipts(PreferenceAccount account, string key, CancellationToken token) =>
        Get<QueueReceipt[]>(account, key, "/queue", token);

    public Task<WorkspaceRoutineInfo[]> Routines(PreferenceAccount account, string key, CancellationToken token) =>
        Get<WorkspaceRoutineInfo[]>(account, key, "/routines", token);

    public Task<WorkspaceRoutineInfo> CreateRoutine(PreferenceAccount account, string key, CreateWorkspaceRoutine input, CancellationToken token) =>
        Post<WorkspaceRoutineInfo>(account, key, "/routines", input, token);

    public Task<WorkspaceRoutineInfo> ChangeRoutine(PreferenceAccount account, string key, WorkspaceRoutineInfo routine,
        string command, CancellationToken token)
    {
        if (command is not ("pause" or "resume" or "revoke")) throw new ArgumentException("Invalid routine command.");
        return Post<WorkspaceRoutineInfo>(account, key, FormattableString.Invariant($"/routines/{routine.Id:D}/{routine.Revision}/{command}"), null, token);
    }

    private static Task<T> Get<T>(PreferenceAccount account, string key, string route, CancellationToken token) =>
        Read<T>(account, key, HttpMethod.Get, route, null, token);

    private static Task<T> Post<T>(PreferenceAccount account, string key, string route, object? body, CancellationToken token) =>
        Read<T>(account, key, HttpMethod.Post, route, body, token);

    private static async Task<T> Read<T>(PreferenceAccount account, string key, HttpMethod method, string route, object? body,
        CancellationToken token)
    {
        using var response = await Send(account, key, method, route, body, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(PreferenceFiles.Json, token).ConfigureAwait(false) ??
            throw new InvalidDataException("The workspace service returned no result.");
    }

    private static async Task Change(PreferenceAccount account, string key, HttpMethod method, string route, object? body,
        CancellationToken token)
    {
        using var response = await Send(account, key, method, route, body, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
    }

    private static async Task<HttpResponseMessage> Send(PreferenceAccount account, string key, HttpMethod method, string route,
        object? body, CancellationToken token)
    {
        account = PreferenceAccount.Create(account.Endpoint, account.Id);
        if (!PreferenceAccount.ValidAccessKey(key)) throw new ArgumentException("Invalid account access key.");
        using var request = new HttpRequestMessage(method, new Uri(new Uri(account.Endpoint), "v1/workspace-connectors/" + account.Id + route));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true };
        if (body is not null) request.Content = JsonContent.Create(body, options: PreferenceFiles.Json);
        return await Http.SendAsync(request, token).ConfigureAwait(false);
    }

    private static string SafeId(string id) => PreferenceAccount.ValidId(id) ? id : throw new ArgumentException("Invalid source ID.");
}
