using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace TypeOn.Preferences;

public enum DraftAccess { View = 1, Comment = 2, Edit = 3, Owner = 4 }

public sealed record SharedDraftInfo(Guid Id, string Title, DraftAccess Access, long Revision);
public sealed record SharedDraftGrant(string Account, DraftAccess Access);
public sealed record SharedDraftComment(string Account, long Revision, string Text, DateTimeOffset CreatedAt);
public sealed record SharedDraft(SharedDraftInfo Info, string Text, SharedDraftGrant[] Grants, SharedDraftComment[] Comments)
{
    public const int MaxLength = 32_768;
    public const int MaxTitleLength = 100;
    public const int MaxCommentLength = 2_000;
}

public sealed record ShareDraftInput(string Title, string Text);
public sealed record SharedDraftEdit(long ExpectedRevision, string Text);
public sealed record SharedDraftGrantInput(string Account, DraftAccess? Access);
public sealed record SharedDraftCommentInput(long ExpectedRevision, string Text);

public sealed class SharedDraftException(HttpStatusCode status) : HttpRequestException(
    "The shared draft request could not be completed.", null, status);

public sealed class SharedDraftClient(PreferenceAccount account, string accessKey)
{
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(8),
        MaxResponseContentBufferSize = 2 * 1024 * 1024
    };

    private readonly PreferenceAccount account = PreferenceAccount.Create(account.Endpoint, account.Id);

    public Task<SharedDraftInfo[]> List(CancellationToken token) => Send<SharedDraftInfo[]>(HttpMethod.Get, "", null, token);
    public Task<SharedDraft> Read(Guid id, CancellationToken token) => Send<SharedDraft>(HttpMethod.Get, $"/{id:D}", null, token);
    public Task<SharedDraft> Publish(ShareDraftInput input, CancellationToken token) =>
        Send<SharedDraft>(HttpMethod.Post, "", input, token);
    public Task<SharedDraft> Save(Guid id, SharedDraftEdit input, CancellationToken token) =>
        Send<SharedDraft>(HttpMethod.Put, $"/{id:D}", input, token);
    public Task<SharedDraft> Comment(Guid id, SharedDraftCommentInput input, CancellationToken token) =>
        Send<SharedDraft>(HttpMethod.Post, $"/{id:D}/comments", input, token);
    public Task<SharedDraft> SetAccess(Guid id, SharedDraftGrantInput input, CancellationToken token) =>
        Send<SharedDraft>(HttpMethod.Put, $"/{id:D}/access", input, token);

    private async Task<T> Send<T>(HttpMethod method, string suffix, object? input, CancellationToken token) where T : class
    {
        if (!PreferenceAccount.ValidAccessKey(accessKey))
            throw new ArgumentException("The access key has the wrong format.");
        using var request = new HttpRequestMessage(method, new Uri(new Uri(account.Endpoint), $"v1/drafts/{account.Id}{suffix}"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessKey);
        if (input is not null)
            request.Content = JsonContent.Create(input, options: PreferenceFiles.Json);
        using var response = await Http.SendAsync(request, token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new SharedDraftException(response.StatusCode);
        return await response.Content.ReadFromJsonAsync<T>(PreferenceFiles.Json, token).ConfigureAwait(false) ??
            throw new InvalidDataException("The service did not return a shared draft.");
    }
}
