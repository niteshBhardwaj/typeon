using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using TypeOn.Preferences;
using TypeOn.Snippets;

namespace WritingAssistant.Engine;

public sealed class SnippetLibrary(string directory)
{
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(5),
        MaxResponseContentBufferSize = 8 * 1024 * 1024,
    };

    public Snippet[] Personal(PreferenceAccount? account) => WithPersonal(account, (_, collection) => collection.Snippets);

    public static string? Conflict(IReadOnlyList<Snippet> saved, Snippet snippet)
    {
        var duplicate = saved.FirstOrDefault(item => item.Id != snippet.Id &&
            item.Keyword.Equals(snippet.Keyword, StringComparison.OrdinalIgnoreCase));
        if (duplicate is not null)
            return $"Keyword '{snippet.Keyword}' is already used by '{duplicate.Name}'. Choose another keyword.";
        return saved.Count >= SnippetCollection.Capacity && !saved.Any(item => item.Id == snippet.Id)
            ? $"This collection already contains {SnippetCollection.Capacity} snippets. Remove one before adding another."
            : null;
    }

    public Snippet[] SavePersonal(PreferenceAccount? account, Snippet snippet)
    {
        snippet.Validate();
        return WithPersonal(account, (path, collection) =>
        {
            Snippet[] saved = collection.Snippets;
            int index = Array.FindIndex(saved, item => item.Id == snippet.Id);
            if (Conflict(saved, snippet) is { } reason) throw new InvalidDataException(reason);
            if (index < 0)
                saved = [.. saved, snippet];
            else
                saved[index] = snippet;
            (collection with { Snippets = saved }).Save(path);
            return saved;
        });
    }

    public SnippetImportResult ImportPersonal(PreferenceAccount? account, SnippetImport import) =>
        WithPersonal(account, (path, collection) =>
        {
            var (replacement, result) = import.Apply(collection, null);
            if (!ReferenceEquals(replacement, collection))
                replacement.Save(path);
            return result;
        });

    public bool UndoPersonalImport(PreferenceAccount? account, Guid receipt) =>
        WithPersonal(account, (path, collection) =>
        {
            if (collection.UndoImport(receipt, null) is not { } replacement)
                return false;
            replacement.Save(path);
            return true;
        });

    public async Task<SnippetCatalog> ReadShared(PreferenceAccount account, string key, CancellationToken cancellationToken)
    {
        var catalog = await ReadResponse<SnippetCatalog>(account, key, HttpMethod.Get, "", null, cancellationToken).ConfigureAwait(false);
        return ValidateCatalog(account.Id, catalog);
    }

    internal static SnippetCatalog ValidateCatalog(string accountId, SnippetCatalog catalog)
    {
        if (catalog.Account != accountId || catalog.Groups is null)
            throw new InvalidDataException("The service returned a different account.");
        var groups = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in catalog.Groups)
        {
            if (group is null || !PreferenceAccount.ValidId(group.Id) || !groups.Add(group.Id) ||
                group.Snippets is null or { Length: > SnippetCollection.Capacity })
                throw new InvalidDataException("The service returned an invalid group.");
            var ids = new HashSet<Guid>();
            var keywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var snippet in group.Snippets)
            {
                if (snippet is null || !ids.Add(snippet.Id) || !keywords.Add(snippet.Keyword))
                    throw new InvalidDataException("The service returned an invalid snippet collection.");
                snippet.Validate();
            }
        }
        return catalog;
    }

    public async Task<Snippet> Publish(PreferenceAccount account, string key, string group, Snippet snippet, CancellationToken cancellationToken)
    {
        snippet.Validate();
        var published = await ReadResponse<Snippet>(account, key, HttpMethod.Put, GroupPath(group) + $"/{snippet.Id}",
            JsonContent.Create(snippet, options: PreferenceFiles.Json), cancellationToken).ConfigureAwait(false);
        return ConfirmPublication(snippet, published);
    }

    internal static Snippet ConfirmPublication(Snippet draft, Snippet published) =>
        draft.Version < int.MaxValue && published == (draft with { Version = draft.Version + 1 })
            ? published : throw new InvalidDataException("The service did not confirm your exact changes. Check the shared collection.");

    public Task<SnippetImportResult> ImportShared(PreferenceAccount account, string key, string group, SnippetImport import,
        CancellationToken cancellationToken)
    {
        string path = GroupPath(group) + "/imports";
        var body = new ReadOnlyMemoryContent(import.FileBytes);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return ReadResponse<SnippetImportResult>(account, key, HttpMethod.Post, path, body, cancellationToken);
    }

    public async Task<bool> UndoSharedImport(PreferenceAccount account, string key, string group, Guid receipt,
        CancellationToken cancellationToken)
    {
        using var response = await Send(account, key, HttpMethod.Post, GroupPath(group) + $"/imports/{receipt}/undo",
            null, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Conflict)
            return false;
        response.EnsureSuccessStatusCode();
        return true;
    }

    private T WithPersonal<T>(PreferenceAccount? account, Func<string, SnippetCollection, T> action)
    {
        string profile = account is null ? "local" : PreferenceProfiles.ProfileId(account);
        string path = Path.GetFullPath(Path.Combine(directory, "snippets", profile + ".json"));
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())));
        using var gate = new Mutex(false, @"Local\TypeOn.Snippets." + hash);
        try
        {
            if (!gate.WaitOne(TimeSpan.FromSeconds(5)))
                throw new IOException("The snippet collection is busy. Try again.");
        }
        catch (AbandonedMutexException) { }
        try { return action(path, SnippetCollection.Read(path)); }
        finally { gate.ReleaseMutex(); }
    }

    private static string GroupPath(string group) => PreferenceAccount.ValidId(group) ? "/" + group :
        throw new ArgumentException("Invalid snippet group.", nameof(group));

    private static async Task<T> ReadResponse<T>(PreferenceAccount account, string key, HttpMethod method, string path,
        HttpContent? body, CancellationToken cancellationToken)
    {
        using var response = await Send(account, key, method, path, body, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(PreferenceFiles.Json, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidDataException("The service returned an empty response.");
    }

    private static async Task<HttpResponseMessage> Send(PreferenceAccount account, string key, HttpMethod method, string path,
        HttpContent? body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage { Method = method, Content = body };
        account = PreferenceAccount.Create(account.Endpoint, account.Id);
        if (!PreferenceAccount.ValidAccessKey(key))
            throw new ArgumentException("The access key has the wrong format.");
        request.RequestUri = new Uri(new Uri(account.Endpoint), $"v1/snippets/{account.Id}{path}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return await Http.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }
}
