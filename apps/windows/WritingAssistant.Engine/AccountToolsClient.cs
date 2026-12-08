using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using TypeOn.Preferences;

namespace WritingAssistant.Engine;

public sealed class AccountToolsClient
{
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(4),
        MaxResponseContentBufferSize = 256 * 1024,
    };

    public async Task<KnowledgeCatalog?> ReadKnowledge(PreferenceAccount account, string key, CancellationToken cancellationToken)
    {
        using var response = await Send(HttpMethod.Get, "knowledge", "", account, key, null, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        var result = await Read<KnowledgeCatalog>(response, cancellationToken).ConfigureAwait(false);
        if (result.Account != account.Id || !PreferenceAccount.ValidId(result.Organization) ||
            !PreferenceAccount.ValidId(result.Group) || result.Version < 0)
            throw new InvalidDataException("The catalog belongs to a different account.");
        KnowledgeCatalog.ValidateTerms(result.Terms);
        return result;
    }

    public Task<ProgressReport> ReadProgress(PreferenceAccount account, string key, CancellationToken cancellationToken)
        => GetProgress(HttpMethod.Get, "", account, key, null, cancellationToken);

    public Task<ProgressReport> SetProgress(PreferenceAccount account, string key, bool enabled, CancellationToken cancellationToken)
        => GetProgress(HttpMethod.Put, "/consent", account, key, new(enabled), cancellationToken);

    public async Task RecordCorrection(PreferenceAccount account, string key, ProgressEvent correction,
        CancellationToken cancellationToken)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                using var response = await Send(HttpMethod.Post, "progress", "/events", account, key,
                    JsonContent.Create(correction, options: PreferenceFiles.Json), cancellationToken).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                return;
            }
            catch (HttpRequestException error) when (attempt == 0 && (error.StatusCode is null || (int)error.StatusCode >= 500)) { }
            catch (OperationCanceledException) when (attempt == 0 && !cancellationToken.IsCancellationRequested) { }
            await Task.Delay(150, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<ProgressReport> GetProgress(HttpMethod method, string path, PreferenceAccount account,
        string key, ProgressConsent? consent, CancellationToken cancellationToken)
    {
        using var response = await Send(method, "progress", path, account, key,
            consent is null ? null : JsonContent.Create(consent, options: PreferenceFiles.Json), cancellationToken).ConfigureAwait(false);
        var result = await Read<ProgressReport>(response, cancellationToken).ConfigureAwait(false);
        if (result.Account != account.Id || result.Days is null)
            throw new InvalidDataException("The progress report belongs to a different account.");
        return result;
    }

    private static async Task<T> Read<T>(HttpResponseMessage response, CancellationToken cancellationToken) where T : class
    {
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(PreferenceFiles.Json, cancellationToken).ConfigureAwait(false) ??
            throw new InvalidDataException("The service returned an empty response.");
    }

    private static async Task<HttpResponseMessage> Send(HttpMethod method, string resource, string suffix,
        PreferenceAccount account, string key, HttpContent? content, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, (Uri?)null) { Content = content };
        account = PreferenceAccount.Create(account.Endpoint, account.Id);
        if (!PreferenceAccount.ValidAccessKey(key))
            throw new ArgumentException("The access key has the wrong format.");
        request.RequestUri = new Uri(new Uri(account.Endpoint), "v1/" + resource + "/" + account.Id + suffix);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true };
        return await Http.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }
}
