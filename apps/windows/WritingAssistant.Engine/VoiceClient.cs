using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using TypeOn.Inference;
using TypeOn.Preferences;

namespace WritingAssistant.Engine;

public sealed class VoiceClient
{
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(4),
        MaxResponseContentBufferSize = 8192,
    };

    public Task<VoiceAccess?> Read(PreferenceAccount account, string key, CancellationToken token) =>
        Exchange(HttpMethod.Get, account, key, null, token);

    public Task<VoiceAccess?> Save(PreferenceAccount account, string key, VoiceUpdate update, CancellationToken token) =>
        Exchange(HttpMethod.Put, account, key, update, token);

    public async Task Delete(PreferenceAccount account, string key, Guid revision, CancellationToken token)
    {
        using var request = Request(HttpMethod.Delete, account, key, "/" + revision);
        using var response = await Http.SendAsync(request, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
    }

    private static async Task<VoiceAccess?> Exchange(HttpMethod method, PreferenceAccount account, string key,
        VoiceUpdate? update, CancellationToken token)
    {
        using var request = Request(method, account, key, "");
        if (update is not null)
            request.Content = JsonContent.Create(update, options: PreferenceFiles.Json);
        using var response = await Http.SendAsync(request, token).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        var access = await response.Content.ReadFromJsonAsync<VoiceAccess>(PreferenceFiles.Json, token).ConfigureAwait(false);
        if (access?.Account != account.Id || access.Profile is { } saved && !saved.IsValid())
            throw new InvalidDataException("TypeOn could not verify the voice profile.");
        return access;
    }

    private static HttpRequestMessage Request(HttpMethod method, PreferenceAccount account, string key, string suffix)
    {
        account = PreferenceAccount.Create(account.Endpoint, account.Id);
        if (!PreferenceAccount.ValidAccessKey(key))
            throw new ArgumentException("Provide a valid account access key.");
        var request = new HttpRequestMessage(method, new Uri(new Uri(account.Endpoint), "v1/voice/" + account.Id + suffix));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true };
        return request;
    }
}
