using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Windows.Security.Cryptography;
using Windows.Security.Cryptography.DataProtection;

namespace WritingAssistant.Engine;

public sealed record AiEndpoint(string Id, string Url, string Model)
{
    public string Host => new Uri(Url).IdnHost;
    public string Label => Host == "api.groq.com" ? "Groq" : Host;
    public static bool IsCustom(string? id) => id?.StartsWith("api:", StringComparison.Ordinal) == true;
}

// Keep secrets out of UI models, preference sync, logs and ChatGPT credentials.
public sealed class CompatibleConnections
{
    private sealed class Entry
    {
        public required AiEndpoint Endpoint { get; init; }
        public required string Key { get; init; }
    }

    private sealed record State(Entry[] Entries, string? Active, string? ChatAccount = null, string? ChatModel = null);
    public string? DefaultChatModel(string id) => state is { Active: null } current && current.ChatAccount == id ? current.ChatModel : null;

    public Task SetDefault(string? id, string? account, string? model, CancellationToken token) =>
        Change(current =>
        {
            if (id is not null && !current.Entries.Any(e => e.Endpoint.Id == id))
                throw new ArgumentException("Select a saved model.");
            if (model is not null && (id is not null || account is null || !ChatGptConnection.IsModelId(model)))
                throw new ArgumentException("Choose an available ChatGPT model.");
            return new(current.Entries, id, account, model);
        }, token);
    private readonly string path;
    private readonly HttpClient http;
    private volatile State state = new([], null);
    private readonly SemaphoreSlim gate = new(1, 1);

    internal CompatibleConnections(string directory, HttpClient http)
        => (path, this.http) = (Path.Combine(directory, "compatible.dpapi"), http);

    public AiEndpoint[] Saved => state.Entries.Select(e => e.Endpoint).ToArray();
    public AiEndpoint? Active
    {
        get
        {
            var snapshot = state;
            return snapshot.Entries.FirstOrDefault(e => e.Endpoint.Id == snapshot.Active)?.Endpoint;
        }
    }

    public async Task Load(CancellationToken token)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!File.Exists(path)) return;
            if (new FileInfo(path).Length > 512 * 1024) throw new InvalidDataException();
            var bytes = await File.ReadAllBytesAsync(path, token).ConfigureAwait(false);
            var plain = await new DataProtectionProvider().UnprotectAsync(CryptographicBuffer.CreateFromByteArray(bytes));
            CryptographicBuffer.CopyToByteArray(plain, out byte[] json);
            var saved = JsonSerializer.Deserialize<State>(json);
            if (saved?.Entries is null || saved.Entries.Any(e => e?.Endpoint is null || !AiEndpoint.IsCustom(e.Endpoint.Id)) ||
                saved.Active is not null && !saved.Entries.Any(e => e.Endpoint.Id == saved.Active)) throw new InvalidDataException();
            foreach (var e in saved.Entries) Validate(e.Endpoint.Url, e.Endpoint.Model, e.Key);
            token.ThrowIfCancellationRequested();
            state = saved;
        }
        finally { gate.Release(); }
    }

    private static void Validate(string url, string model, string key)
    {
        if (url.Length > 1024 || !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length != 0 || uri.Query.Length != 0 ||
            uri.Fragment.Length != 0 || url.Any(char.IsWhiteSpace) || url.Contains('\\') ||
            !uri.AbsolutePath.EndsWith("/chat/completions", StringComparison.Ordinal))
            throw new ArgumentException("Enter the full HTTPS URL ending in /chat/completions without credentials or query parameters.");
        if (model.Length is 0 or > 200 || model.Any(c => c < '!' || c > '~'))
            throw new ArgumentException("Enter the model ID exactly as your provider lists it, without spaces.");
        if (key.Length is 0 or > 4096 || key.Any(c => c < '!' || c > '~'))
            throw new ArgumentException("Enter the API key without the Bearer prefix or spaces.");
    }

    private Entry Resolve(string? id, string url, string model, string key)
    {
        var existing = state.Entries.FirstOrDefault(e => e.Endpoint.Id == id);
        if (id is not null && existing is null) throw new ArgumentException("Select the saved connection again.");
        if (key.Length == 0 && existing is not null)
        {
            if (url != existing.Endpoint.Url) throw new ArgumentException("Enter a new key when changing the URL.");
            key = existing.Key;
        }
        Validate(url, model, key);
        return new() { Endpoint = new("api:" + Guid.NewGuid().ToString("N"), url, model), Key = key };
    }

    public Task SaveAndUse(string? id, string url, string model, string key, CancellationToken token) =>
        Change(current =>
        {
            var entry = Resolve(id, url, model, key);
            var entries = current.Entries.Where(e => e.Endpoint.Id != id).Append(entry).ToArray();
            if (entries.Length > 24) throw new ArgumentException("Remove an unused connection before adding another.");
            return new(entries, entry.Endpoint.Id);
        }, token);

    public Task AddModel(string id, string url, string model, string key, CancellationToken token) =>
        Change(current =>
        {
            var entry = Resolve(id, url, model, key);
            if (current.Entries.Length >= 24) throw new ArgumentException("Remove an unused connection before adding another.");
            if (current.Entries.Any(e => e.Endpoint.Url == url && e.Endpoint.Model == model))
                throw new ArgumentException("Enter a different model ID to add another model.");
            return current with { Entries = [.. current.Entries, entry] };
        }, token);

    public Task Disable(CancellationToken token) => Change(current => current with { Active = null }, token);
    public Task Remove(string id, CancellationToken token) => Change(current =>
        current with { Entries = current.Entries.Where(e => e.Endpoint.Id != id).ToArray(), Active = current.Active == id ? null : current.Active }, token);

    private async Task Change(Func<State, State> change, CancellationToken token)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var next = change(state);
            var encrypted = await new DataProtectionProvider("LOCAL=user")
                .ProtectAsync(CryptographicBuffer.CreateFromByteArray(JsonSerializer.SerializeToUtf8Bytes(next)));
            CryptographicBuffer.CopyToByteArray(encrypted, out byte[] data);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temp = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                await File.WriteAllBytesAsync(temp, data, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                File.Move(temp, path, true);
                state = next;
            }
            finally { File.Delete(temp); }
        }
        finally { gate.Release(); }
    }

    public async Task<string?> Test(string? id, string url, string model, string key, CancellationToken token)
    {
        var entry = Resolve(id, url, model, key);
        var result = await Send(entry, "Reply with OK.", "Connection test", token).ConfigureAwait(false);
        return result.Failure;
    }

    internal async Task<(string? Text, string? Failure, string? Model)> Complete(string id, string instructions,
        string content, CancellationToken token, AiEndpoint? selected = null)
    {
        var snapshot = state;
        var entry = snapshot.Entries.FirstOrDefault(e => e.Endpoint.Id == id && (id == snapshot.Active || ReferenceEquals(e.Endpoint, selected)));
        if (entry is null) return (null, "policy_changed", null);
        var result = await Send(entry, instructions, content, token).ConfigureAwait(false);
        return ReferenceEquals(snapshot, state) ? result : (null, "policy_changed", null);
    }

    private async Task<(string? Text, string? Failure, string? Model)> Send(Entry entry, string instructions,
        string content, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, entry.Endpoint.Url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", entry.Key);
        request.Content = JsonContent.Create(new { model = entry.Endpoint.Model, messages = new[] {
            new { role = "system", content = instructions }, new { role = "user", content } } });
        try
        {
            using var response = await http.SendAsync(request, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return (null, response.StatusCode switch {
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "api_key",
                    HttpStatusCode.TooManyRequests => "api_limit",
                    HttpStatusCode.BadRequest or HttpStatusCode.NotFound => "api_model",
                    _ => "api_unavailable" }, null);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("choices", out var choices) ||
                choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0 ||
                choices[0].ValueKind != JsonValueKind.Object ||
                choices[0].TryGetProperty("finish_reason", out var finish) && (finish.ValueKind != JsonValueKind.String || !finish.ValueEquals("stop")) ||
                !choices[0].TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object ||
                !message.TryGetProperty("content", out var text) || text.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(text.GetString())) return (null, "invalid_response", null);
            return (text.GetString(), null, entry.Endpoint.Model);
        }
        catch (JsonException) { return (null, "invalid_response", null); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return (null, "timeout", null); }
        catch (Exception e) when (e is IOException or HttpRequestException) { return (null, "api_unavailable", null); }
    }
}
