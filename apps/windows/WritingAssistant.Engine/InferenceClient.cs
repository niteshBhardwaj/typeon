using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using TypeOn.Inference;
using TypeOn.Preferences;

namespace WritingAssistant.Engine;

public sealed record InferenceAttempt(InferencePreview? Preview, string? Failure, TimeSpan? RetryAfter = null,
    bool PassageRedacted = false)
{
    public string? Model { get; init; }
}

public sealed record InferenceContentPolicy(SensitiveData Redact, CancellationToken Revoked, Func<bool> IsCurrent)
{
    public AiEndpoint? PopupEndpoint { get; init; }
}

public sealed record SamplePreview(InferenceAttempt Remote, AnalysisResult? Local);

public sealed class InferenceClient
{
    private static readonly HttpClient Shared = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = InferencePreview.MaxResponseBytes,
    };
    private readonly HttpClient http;
    private readonly Func<InferenceContentPolicy>? contentPolicy;

    public InferenceClient(Func<InferenceContentPolicy>? contentPolicy = null) : this(Shared, contentPolicy) { }
    internal InferenceClient(HttpClient http, Func<InferenceContentPolicy>? contentPolicy = null) =>
        (this.http, this.contentPolicy) = (http, contentPolicy);

    public async Task<InferenceCapabilities?> ChatAccess(PreferenceAccount account, string key, CancellationToken token)
    {
        account = PreferenceAccount.Create(account.Endpoint, account.Id);
        if (!PreferenceAccount.ValidAccessKey(key))
            throw new ArgumentException("Provide a valid account access key.");
        using var message = Create(HttpMethod.Get,
            new Uri(new Uri(account.Endpoint), $"v1/inference/{account.Id}/capabilities"), key, null);
        try
        {
            using var response = await http.SendAsync(message, token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.Forbidden)
                return new(account.Id, false, false);
            if (!response.IsSuccessStatusCode)
                return null;
            var access = await response.Content.ReadFromJsonAsync<InferenceCapabilities>(PreferenceFiles.Json, token).ConfigureAwait(false);
            return access?.Account == account.Id && (access.Chat || !access.ChatAttachments) ? access : null;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
        catch (Exception error) when (error is JsonException or NotSupportedException or HttpRequestException or IOException) { return null; }
    }

    public Task<SamplePreview> PreviewSample(PreferenceAccount account, string accessKey, AnalysisRequest sample,
        CancellationToken cancellationToken, bool proofread = false) => PreviewSample(sample,
        (request, token) => Preview(account, accessKey, request, token), cancellationToken, proofread);

    public static async Task<SamplePreview> PreviewSample(AnalysisRequest sample,
        Func<InferenceRequest, CancellationToken, Task<InferenceAttempt>> send, CancellationToken cancellationToken, bool proofread)
    {
        var request = new InferenceRequest(InferenceRequest.Version, Guid.NewGuid(), Guid.NewGuid(), sample.Revision,
            proofread ? "correct" : "rewrite", sample.Locale, sample.Text,
            proofread ? ParagraphRewrite.ProofreadInstruction : "Suggest a clearer version while preserving the meaning.");
        var remote = await send(request, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (remote.Preview is not null)
            return new(remote, null);

        var local = await Task.Run(() =>
        {
            using var checker = new CheckerClient();
            return checker.Analyze(sample);
        }, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return new(remote, local);
    }

    public async Task<InferenceAttempt> Preview(PreferenceAccount account, string accessKey, InferenceRequest input,
        CancellationToken cancellationToken)
    {
        account = PreferenceAccount.Create(account.Endpoint, account.Id);
        if (!PreferenceAccount.ValidAccessKey(accessKey))
            throw new ArgumentException("Provide a valid account access key.");
        if (!input.IsValid())
            return new(null, "invalid_request");

        var policy = contentPolicy?.Invoke();
        using var linked = policy is null ? null : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, policy.Revoked);
        CancellationToken dispatch = linked?.Token ?? cancellationToken;
        if (!Current())
            return new(null, "policy_changed");
        var passage = ContentRedaction.Apply(input.Passage, policy?.Redact ?? SensitiveData.None);
        var instruction = ContentRedaction.Apply(input.Instruction, policy?.Redact ?? SensitiveData.None);
        var outgoing = input with { Passage = passage.Text, Instruction = instruction.Text };
        var context = new Uri(new Uri(account.Endpoint), $"v1/inference/{account.Id}/contexts/{input.ContextId}");
        var request = new Uri(context.AbsoluteUri + $"/requests/{input.RequestId}");
        var grant = new InferenceGrant(input.ContextId, input.Revision, input.Channel!, DateTimeOffset.UtcNow.AddMinutes(2));
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using var opened = await Send(HttpMethod.Put, context, accessKey, grant, dispatch).ConfigureAwait(false);
            if (opened.StatusCode != HttpStatusCode.NoContent)
                return await Rejection(opened, dispatch).ConfigureAwait(false);
            if (!Current())
                return new(null, "policy_changed");

            using var received = await Send(HttpMethod.Post, request, accessKey, outgoing, dispatch).ConfigureAwait(false);
            if (!received.IsSuccessStatusCode)
                return await Rejection(received, dispatch).ConfigureAwait(false);
            InferencePreview? preview = await received.Content.ReadFromJsonAsync<InferencePreview>(PreferenceFiles.Json,
                dispatch).ConfigureAwait(false);
            if (!Current())
                return new(null, "policy_changed");
            return preview?.Matches(outgoing) == true ? new(preview, null, PassageRedacted: passage.Ranges.Length > 0) :
                new(null, "invalid_response");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && !Current())
        { return new(null, "policy_changed"); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return new(null, "timeout"); }
        catch (Exception error) when (error is JsonException or NotSupportedException) { return new(null, "invalid_response"); }
        catch (Exception error) when (error is HttpRequestException or IOException) { return new(null, "service_unavailable"); }
        finally
        {
            // Release the grant even when the caller cancels during upload. A lost response does not authorize more work.
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            try
            {
                using var message = Create(HttpMethod.Delete, context, accessKey, null);
                using var response = await http.SendAsync(message, cleanup.Token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is OperationCanceledException or HttpRequestException or IOException) { }
        }

        bool Current() => policy is null || !policy.Revoked.IsCancellationRequested && policy.IsCurrent();
    }

    private async Task<HttpResponseMessage> Send(HttpMethod method, Uri target, string key, object input, CancellationToken token)
    {
        // A transport loss can follow successful dispatch. Replay the exact IDs and body once.
        try
        {
            using var first = Create(method, target, key, input);
            return await http.SendAsync(first, token).ConfigureAwait(false);
        }
        catch (Exception error) when (!token.IsCancellationRequested &&
            (error is HttpRequestException or IOException or OperationCanceledException))
        {
            using var retry = Create(method, target, key, input);
            return await http.SendAsync(retry, token).ConfigureAwait(false);
        }
    }

    private static HttpRequestMessage Create(HttpMethod method, Uri uri, string key, object? body)
    {
        var message = new HttpRequestMessage(method, uri);
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        if (body is not null)
            message.Content = JsonContent.Create(body, body.GetType(), options: PreferenceFiles.Json);
        return message;
    }

    private static async Task<InferenceAttempt> Rejection(HttpResponseMessage response, CancellationToken token)
    {
        string code = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "inference_not_allowed",
            HttpStatusCode.GatewayTimeout => "timeout",
            HttpStatusCode.TooManyRequests => "usage_limit",
            HttpStatusCode.Gone => "context_revoked",
            _ => "service_unavailable",
        };
        if (response.Content.Headers.ContentType?.MediaType == "application/json")
        {
            try
            {
                var failure = await response.Content.ReadFromJsonAsync<InferenceError>(PreferenceFiles.Json, token).ConfigureAwait(false);
                code = failure?.Code is { Length: > 0 and <= 40 } known ? known : code;
            }
            catch (JsonException) { }
        }
        return new(null, code, response.Headers.RetryAfter?.Delta);
    }
}
