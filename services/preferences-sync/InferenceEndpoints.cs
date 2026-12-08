using System.Net.Http.Headers;
using Microsoft.AspNetCore.Http.Features;
using TypeOn.Inference;
using TypeOn.Preferences;

internal static class InferenceEndpoints
{
    public static void MapInference(this WebApplication app, string data, Func<HttpContext, string?, IResult?> authorize,
        TimeProvider clock, ManagedPolicies workPolicies)
    {
        var settings = app.Configuration.GetSection("Inference");
        string? endpoint = settings["ProviderUrl"];
        var voice = new PersonalVoice(data, account => !string.IsNullOrWhiteSpace(endpoint) && Allowed(account, "generation") &&
            bool.TryParse(settings.GetSection("PersonalVoice")[account], out bool enabled) && enabled);
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            voice.Map(app, authorize, (_, _) => { });
            return;
        }
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var provider) ||
            !(provider.Scheme == "https" || (provider.Scheme == "http" && provider.IsLoopback)) ||
            provider.UserInfo.Length != 0 || provider.Fragment.Length != 0 || provider.Query.Length != 0)
            throw new InvalidOperationException("Configure an HTTPS inference provider URL or an isolated loopback test URL.");

        var gateway = new InferenceGateway(data, clock, Allowed, CanAttach, voice, new InferenceProvider(provider, settings["ProviderKey"]),
            TimeSpan.FromMilliseconds(Option("TimeoutMs", 6000, 100, 60000)),
            Option("Concurrent", 2, 1, 16), Option("Queue", 8, 0, 64),
            Option("GenerationDaily", 30, 1, 100000), Option("ChatDaily", 60, 1, 100000),
            Option("PerMinute", 10, 1, 1000), account => workPolicies.Get(account)?.Redact ?? SensitiveData.None);
        app.Lifetime.ApplicationStopped.Register(gateway.Dispose);
        voice.Map(app, authorize, gateway.InvalidateVoice);

        app.MapGet("/v1/inference/{account}/capabilities", (HttpContext http, string account) =>
            authorize(http, account) ?? Results.Ok(new InferenceCapabilities(account, Allowed(account, "chat"), CanAttach(account))));

        const string prefix = "/v1/inference/{account}/contexts/{context:guid}";
        app.MapPut(prefix, async (HttpContext http, string account, Guid context) =>
        {
            if (authorize(http, account) is { } denied)
                return denied;
            var grant = await Read<InferenceGrant>(http, 2048);
            return grant is null || grant.ContextId != context ? Results.BadRequest() : Reply(http, gateway.Open(account, grant));
        });
        app.MapDelete(prefix, (HttpContext http, string account, Guid context) =>
        {
            if (authorize(http, account) is { } denied)
                return denied;
            return Reply(http, gateway.Revoke(account, context));
        });
        const string requestPath = prefix + "/requests/{request:guid}";
        app.MapPost(requestPath, async (HttpContext http, string account, Guid context, Guid request) =>
        {
            if (authorize(http, account) is { } denied)
                return denied;
            var input = await Read<InferenceRequest>(http, 32768);
            if (input is null || input.ContextId != context || input.RequestId != request || !input.IsValid())
                return Results.BadRequest(new InferenceError("invalid_request"));
            return Reply(http, await gateway.Submit(account, input, http.RequestAborted));
        });
        app.MapDelete(requestPath, (HttpContext http, string account, Guid context, Guid request) =>
        {
            if (authorize(http, account) is { } denied)
                return denied;
            return Reply(http, gateway.Cancel(account, context, request));
        });

        bool Allowed(string account, string channel) => settings.GetSection("Accounts")[account] is { } rule &&
            (rule == "both" || rule == channel) &&
            workPolicies.Allows(account, channel == "generation" ? ManagedFeature.Ai | ManagedFeature.Rewrite : ManagedFeature.Ai);

        bool CanAttach(string account) => Allowed(account, "chat") &&
            (settings.GetSection("ChatAttachments")[account] is null ||
                bool.TryParse(settings.GetSection("ChatAttachments")[account], out bool allowed) && allowed);

        int Option(string name, int fallback, int min, int max)
        {
            int value = settings.GetValue(name, fallback);
            return value >= min && value <= max ? value :
                throw new InvalidOperationException($"Inference option {name} must be between {min} and {max}.");
        }
    }

    internal static async Task<T?> Read<T>(HttpContext http, long maximum) where T : class
    {
        if (!http.Request.HasJsonContentType() || http.Request.ContentLength > maximum)
            return null;
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } feature)
            feature.MaxRequestBodySize = maximum;
        try { return await http.Request.ReadFromJsonAsync<T>(cancellationToken: http.RequestAborted); }
        catch (System.Text.Json.JsonException) { return null; }
        catch (BadHttpRequestException) { return null; }
    }

    private static IResult Reply(HttpContext http, InferenceOutcome outcome)
    {
        if (outcome.RetryAfter is { } seconds)
            http.Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (outcome.Preview is { } preview)
            return Results.Ok(preview);
        if (outcome.Status == 204)
            return Results.NoContent();
        return Results.Json(new InferenceError(outcome.Code!), statusCode: outcome.Status);
    }
}

internal sealed class InferenceProvider(Uri endpoint, string? key) : IDisposable
{
    private readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = Timeout.InfiniteTimeSpan,
        MaxResponseContentBufferSize = InferencePreview.MaxResponseBytes,
    };

    public async Task<InferencePreview?> Run(InferenceRequest request, CancellationToken token)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, endpoint);
        if (!string.IsNullOrEmpty(key))
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        message.Content = JsonContent.Create(request, options: PreferenceFiles.Json);
        using var response = await http.SendAsync(message, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<InferencePreview>(PreferenceFiles.Json, token).ConfigureAwait(false);
    }

    public void Dispose() => http.Dispose();
}
