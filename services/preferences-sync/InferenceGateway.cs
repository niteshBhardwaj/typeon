using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.RateLimiting;
using TypeOn.Inference;
using TypeOn.Preferences;

internal sealed record InferenceOutcome(int Status, string? Code = null, InferencePreview? Preview = null, int? RetryAfter = null);

internal sealed class InferenceGateway : IDisposable
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);
    private static readonly InferenceOutcome Revoked = new(410, "context_revoked");
    private static readonly InferenceOutcome Cancelled = new(409, "cancelled");
    private static readonly InferenceOutcome Forbidden = new(403, "inference_not_allowed");
    private static readonly InferenceOutcome Complete = new(204);
    private readonly Dictionary<(string Account, Guid Id), Context> contexts = new();
    private readonly Dictionary<(string Account, string Channel), Usage> usage = new();
    private readonly object gate = new();
    private readonly string data;
    private readonly TimeProvider clock;
    private readonly Func<string, string, bool> allows;
    private readonly Func<string, SensitiveData> redaction;
    private readonly Func<string, bool> canAttach;
    private readonly PersonalVoice voice;
    private readonly InferenceProvider provider;
    private readonly TimeSpan timeout;
    private readonly int generationDaily, chatDaily, perMinute;
    private readonly ConcurrencyLimiter queue;
    private readonly Timer cleanup;

    public InferenceGateway(string data, TimeProvider clock, Func<string, string, bool> allows, Func<string, bool> canAttach,
        PersonalVoice voice, InferenceProvider provider,
        TimeSpan timeout, int concurrency, int backlog, int generationDaily, int chatDaily, int perMinute,
        Func<string, SensitiveData> redaction)
    {
        (this.data, this.clock, this.allows, this.provider, this.timeout) = (data, clock, allows, provider, timeout);
        this.canAttach = canAttach;
        this.redaction = redaction;
        this.voice = voice;
        (this.generationDaily, this.chatDaily, this.perMinute) = (generationDaily, chatDaily, perMinute);
        queue = new(new ConcurrencyLimiterOptions
        {
            PermitLimit = concurrency, QueueLimit = backlog, QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
        });
        cleanup = new(_ => { lock (gate) Sweep(clock.GetUtcNow()); }, null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(15));
    }

    public InferenceOutcome Open(string account, InferenceGrant grant)
    {
        lock (gate)
        {
            DateTimeOffset now = clock.GetUtcNow();
            Sweep(now);
            if (grant.ContextId == Guid.Empty || grant.Channel is not ("generation" or "chat") ||
                grant.ExpiresAt <= now || grant.ExpiresAt > now + Lifetime)
                return new(400, "invalid_context");
            if (!allows(account, grant.Channel))
                return Forbidden;
            var key = (account, grant.ContextId);
            if (contexts.TryGetValue(key, out var existing))
                return existing.Revoked ? Revoked : existing.Grant == grant ? Complete : new(409, "context_conflict");
            if (AtCapacity(account))
                return new(429, "context_limit");
            contexts.Add(key, new(grant, grant.ExpiresAt));
            return Complete;
        }
    }

    public InferenceOutcome Revoke(string account, Guid id)
    {
        lock (gate)
        {
            DateTimeOffset now = clock.GetUtcNow();
            Sweep(now);
            if (contexts.TryGetValue((account, id), out var context))
                Revoke(context);
            else if (id != Guid.Empty && !AtCapacity(account))
                contexts.Add((account, id), new(null, now + Lifetime));
            return Complete;
        }
    }

    public InferenceOutcome Cancel(string account, Guid contextId, Guid requestId)
    {
        lock (gate)
        {
            if (Find(account, contextId, out var context) is { } denied)
                return denied;
            if (context.Jobs.TryGetValue(requestId, out var job))
                job.Stop(Cancelled);
            else if (context.Jobs.Count < 32)
            {
                var rejected = new Job(null);
                rejected.Stop(Cancelled);
                context.Jobs.Add(requestId, rejected);
            }
            return Complete;
        }
    }

    public async Task<InferenceOutcome> Submit(string account, InferenceRequest request, CancellationToken waiting)
    {
        Job job;
        Context context;
        bool start = false;
        byte[] fingerprint = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request, PreferenceFiles.Json));
        lock (gate)
        {
            if (Find(account, request.ContextId, out context) is { } denied)
                return denied;
            if (context.Grant!.Revision != request.Revision || context.Grant.Channel != request.Channel)
                return new(409, "snapshot_conflict");
            if (AttachmentDenied(account, request) is { } restricted)
                return restricted;
            if (voice.Resolve(account, request).Denied is { } voiceDenied)
                return voiceDenied;
            if (context.Jobs.TryGetValue(request.RequestId, out var earlier))
            {
                if (earlier.Fingerprint is { } saved && !saved.AsSpan().SequenceEqual(fingerprint))
                    return new(409, "request_conflict");
                job = earlier;
            }
            else
            {
                if (context.Jobs.Count >= 32)
                    return new(429, "request_limit");
                job = new(fingerprint, request.Voice?.Revision);
                context.Jobs.Add(request.RequestId, job);
                start = true;
            }
        }
        if (start)
            _ = Run(account, context, job, request);
        // A lost HTTP response leaves the job available for a retry with the same ID.
        await job.Ready.Task.WaitAsync(waiting).ConfigureAwait(false);
        lock (gate)
            return Find(account, request.ContextId, out _) ?? AttachmentDenied(account, request) ??
                voice.Resolve(account, request).Denied ?? job.Outcome!;
    }

    public void InvalidateVoice(string account, Guid revision)
    {
        lock (gate)
            foreach (var context in contexts.Where(entry => entry.Key.Account == account).Select(entry => entry.Value))
                foreach (var job in context.Jobs.Values.Where(job => job.VoiceRevision == revision))
                    job.Stop(new(410, "voice_changed"));
    }

    private async Task Run(string account, Context context, Job job, InferenceRequest request)
    {
        using var deadline = new CancellationTokenSource(timeout);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(job.Cancellation.Token, deadline.Token);
        InferenceOutcome result;
        try
        {
            using var slot = await queue.AcquireAsync(cancellationToken: stop.Token).ConfigureAwait(false);
            if (!slot.IsAcquired)
                result = new(503, "queue_full", RetryAfter: 1);
            else
            {
                InferenceRequest providerRequest;
                lock (gate)
                {
                    var resolved = voice.Resolve(account, request);
                    providerRequest = resolved.Request;
                    result = job.Outcome ?? Find(account, request.ContextId, out _) ??
                        AttachmentDenied(account, request) ?? resolved.Denied ?? ReserveUsage(account, context.Grant!.Channel);
                }
                if (result == Complete)
                {
                    stop.Token.ThrowIfCancellationRequested();
                    var mask = redaction(account);
                    providerRequest = providerRequest with
                    {
                        Passage = ContentRedaction.Apply(providerRequest.Passage, mask).Text,
                        Instruction = ContentRedaction.Apply(providerRequest.Instruction, mask).Text,
                    };
                    var preview = await provider.Run(providerRequest, stop.Token).ConfigureAwait(false);
                    stop.Token.ThrowIfCancellationRequested();
                    result = preview?.Matches(request) == true ? new(200, Preview: preview) : new(502, "invalid_response");
                }
            }
        }
        catch (OperationCanceledException) { result = deadline.IsCancellationRequested ? new(504, "timeout") : Cancelled; }
        catch (Exception error) when (error is JsonException or NotSupportedException or FormatException or ArgumentException)
        { result = new(502, "invalid_response"); }
        catch (Exception error) when (error is HttpRequestException or IOException)
        { result = new(502, "provider_unavailable"); }
        catch (ObjectDisposedException) { result = Cancelled; }
        lock (gate)
            job.Finish(Find(account, request.ContextId, out _) ?? voice.Resolve(account, request).Denied ?? result);
    }

    private InferenceOutcome? Find(string account, Guid id, out Context context)
    {
        if (!contexts.TryGetValue((account, id), out context!))
            return new(404, "unknown_context");
        if (context.ExpiresAt <= clock.GetUtcNow())
            return new(410, "context_expired");
        if (context.Revoked)
            return Revoked;
        return allows(account, context.Grant!.Channel) ? null : Forbidden;
    }

    private InferenceOutcome? AttachmentDenied(string account, InferenceRequest request) =>
        request.Channel == "chat" && request.Passage.Length > 0 && !canAttach(account)
            ? new(403, "chat_attachment_not_allowed") : null;

    private InferenceOutcome ReserveUsage(string account, string channel)
    {
        var key = (account, channel);
        string path = Path.Combine(data, "inference-usage", $"{account}-{channel}.json");
        DateTimeOffset now = clock.GetUtcNow();
        DateOnly today = DateOnly.FromDateTime(now.UtcDateTime);
        long minute = now.ToUnixTimeSeconds() / 60;
        Usage saved;
        try
        {
            saved = usage.GetValueOrDefault(key) ?? PreferenceFiles.Read<Usage>(path) ?? new(today, 0, minute, 0);
            if (saved.Daily < 0 || saved.PerMinute < 0 || saved.Day > today || saved.Minute > minute)
                return new(503, "usage_unavailable");
        }
        catch (Exception error) when (error is JsonException or IOException or InvalidDataException or UnauthorizedAccessException)
        { return new(503, "usage_unavailable"); }
        int dailyCount = saved.Day == today ? saved.Daily : 0;
        int minuteCount = saved.Minute == minute ? saved.PerMinute : 0;
        if (dailyCount >= (channel == "chat" ? chatDaily : generationDaily))
            return new(429, "daily_limit", RetryAfter: Math.Max(1, (int)Math.Ceiling((now.UtcDateTime.Date.AddDays(1) - now.UtcDateTime).TotalSeconds)));
        if (minuteCount >= perMinute)
            return new(429, "rate_limit", RetryAfter: (int)((minute + 1) * 60 - now.ToUnixTimeSeconds()));
        var updated = new Usage(today, dailyCount + 1, minute, minuteCount + 1);
        try { PreferenceFiles.Save(path, updated); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return new(503, "usage_unavailable"); }
        usage[key] = updated;
        return Complete;
    }

    private bool AtCapacity(string account) => contexts.Keys.Count(key => key.Account == account) >= 24;

    private void Sweep(DateTimeOffset now)
    {
        foreach (var item in contexts.Where(item => item.Value.ExpiresAt <= now).ToArray())
        {
            Revoke(item.Value);
            contexts.Remove(item.Key);
        }
    }

    private static void Revoke(Context context)
    {
        context.Revoked = true;
        foreach (var job in context.Jobs.Values)
            job.Stop(Revoked);
        context.Jobs.Clear();
    }

    public void Dispose()
    {
        cleanup.Dispose();
        lock (gate)
        {
            foreach (var context in contexts.Values)
                Revoke(context);
            contexts.Clear();
        }
        queue.Dispose();
        provider.Dispose();
    }

    private sealed record Usage(DateOnly Day, int Daily, long Minute, int PerMinute);

    private sealed class Context(InferenceGrant? grant, DateTimeOffset expiresAt)
    {
        public InferenceGrant? Grant { get; } = grant;
        public DateTimeOffset ExpiresAt { get; } = expiresAt;
        public bool Revoked { get; set; } = grant is null;
        public Dictionary<Guid, Job> Jobs { get; } = new();
    }

    private sealed class Job(byte[]? fingerprint, Guid? voiceRevision = null)
    {
        public byte[]? Fingerprint { get; } = fingerprint;
        public Guid? VoiceRevision { get; } = voiceRevision;
        public CancellationTokenSource Cancellation { get; } = new();
        public TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public InferenceOutcome? Outcome { get; private set; }

        public void Finish(InferenceOutcome result)
        {
            Outcome ??= result;
            Ready.TrySetResult();
        }

        public void Stop(InferenceOutcome result)
        {
            Outcome = result;
            _ = Cancellation.CancelAsync();
            Ready.TrySetResult();
        }
    }
}
