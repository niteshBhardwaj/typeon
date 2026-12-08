using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using TypeOn.Guides;
using TypeOn.Preferences;

namespace WritingAssistant.Engine;

public sealed class GuideClient
{
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(2),
        MaxResponseContentBufferSize = 256 * 1024,
    };

    public async Task<OrganizationGuide?> Read(PreferenceAccount account, string key, CancellationToken cancellationToken = default)
    {
        account = PreferenceAccount.Create(account.Endpoint, account.Id);
        if (!PreferenceAccount.ValidAccessKey(key))
            throw new ArgumentException("The access key has the wrong format.");
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(account.Endpoint), "v1/style-guides/" + account.Id));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true };
        using var response = await Http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        var access = await response.Content.ReadFromJsonAsync<GuideAccess>(PreferenceFiles.Json, cancellationToken).ConfigureAwait(false);
        if (access?.Account != account.Id || !PreferenceAccount.ValidId(access.Organization) || !PreferenceAccount.ValidId(access.Group))
            throw new InvalidDataException("The service returned a different guide account.");
        if (access.Guide is { } guide)
        {
            if (guide.Organization != access.Organization || guide.Group != access.Group || guide.Version <= 0 || guide.Pack is null)
                throw new InvalidDataException("The service returned a different group or an invalid guide.");
            guide.Pack.Validate();
        }
        return access.Guide;
    }
}
