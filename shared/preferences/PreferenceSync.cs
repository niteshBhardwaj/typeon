using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.RegularExpressions;

namespace TypeOn.Preferences;

public sealed record PreferenceAccount(string Endpoint, string Id)
{
    public static PreferenceAccount Create(string endpoint, string id)
    {
        if (!Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out var uri) ||
            !(uri.Scheme == "https" || (uri.Scheme == "http" && uri.IsLoopback)) ||
            uri.AbsolutePath != "/" || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            !ValidId(id))
            throw new ArgumentException("Enter an HTTPS service address and a valid account ID.");

        return new(uri.AbsoluteUri, id);
    }

    public static bool ValidId(string id) => id is not null && Regex.IsMatch(id, @"\A[a-z0-9_-]{1,64}\z");
    public static bool ValidAccessKey(string key) => key is not null && Regex.IsMatch(key, @"\A[A-Za-z0-9_-]{43,128}\z");
}

public sealed record SyncRequest(string Account, PreferenceState State);
public sealed record SyncResponse(string Account, PreferenceState State);

public sealed class PreferenceSyncClient
{
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(8),
        MaxResponseContentBufferSize = 8 * 1024 * 1024
    };

    public async Task<PreferenceState> ExchangeAsync(PreferenceAccount account, string accessKey, PreferenceState state,
        CancellationToken cancellationToken = default)
    {
        account = PreferenceAccount.Create(account.Endpoint, account.Id);
        if (!PreferenceAccount.ValidAccessKey(accessKey))
            throw new ArgumentException("The access key has the wrong format.");
        using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(account.Endpoint), "v1/preferences"));
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessKey);
        message.Content = JsonContent.Create(new SyncRequest(account.Id, state), options: PreferenceFiles.Json);
        using var response = await Http.SendAsync(message, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var sync = await response.Content.ReadFromJsonAsync<SyncResponse>(PreferenceFiles.Json, cancellationToken)
            .ConfigureAwait(false);
        if (sync?.Account != account.Id || sync.State is null)
            throw new InvalidDataException("The sync service returned a different account.");
        sync.State.Validate();
        return sync.State;
    }
}
