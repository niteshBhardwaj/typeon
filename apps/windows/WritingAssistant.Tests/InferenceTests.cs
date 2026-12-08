using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TypeOn.Inference;
using TypeOn.Preferences;
using WritingAssistant.Engine;

namespace WritingAssistant.Tests;

[TestClass]
public sealed partial class InferenceTests
{
    private static readonly TimeSpan AwaitLimit = TimeSpan.FromSeconds(7);
    private static readonly AnalysisRequest Sample = new(1, "typeon", "sample", 17, "en-US", "We was ready.", 1);

    [TestMethod]
    public async Task DraftDispatchSharesOnlyThePromptAndUsesGenerationAccess()
    {
        await using var test = await Fixture.Start(extraSettings: ["--Inference:Accounts:other=chat"]);
        var draft = Request("Draft a short welcome note.", "draft") with { Passage = "" };
        Assert.AreEqual(403, (await test.Open("other", test.Lease(draft))).Status);
        Assert.AreEqual(204, (await test.Open("writer", test.Lease(draft))).Status);
        Assert.AreEqual("invalid_request", (await test.Post("writer", draft with { Passage = "A different draft." })).Code);
        Assert.AreEqual("invalid_request", (await test.Post("writer", draft with { Instruction = " " })).Code);
        Assert.IsEmpty(test.Calls);

        var first = await test.Post("writer", draft);
        var retry = draft with { RequestId = Guid.NewGuid() };
        var second = await test.Post("writer", retry);
        Assert.IsNotNull(first.Preview);
        Assert.IsNotNull(second.Preview);
        Assert.IsTrue(first.Preview.Matches(draft));
        Assert.IsTrue(second.Preview.Matches(retry));
        CollectionAssert.AreEqual(new[] { draft, retry }, test.Calls.Select(call => call.Request).ToArray());
    }

    [TestMethod]
    public async Task AuthorizationAndSnapshotScopeAreEnforcedBeforeProviderDispatch()
    {
        await using var test = await Fixture.Start();
        var input = Request();
        var grant = test.Lease(input);
        Assert.AreEqual(401, (await test.Open("writer", grant, test.Key("other"))).Status);
        Assert.AreEqual(403, (await test.Open("denied", grant)).Status);
        Assert.AreEqual(404, (await test.Post("writer", input)).Status);
        Assert.AreEqual(204, (await test.Open("writer", grant)).Status);
        Assert.AreEqual(204, (await test.Open("writer", grant)).Status);
        Assert.AreEqual("context_conflict", (await test.Open("writer", grant with { Revision = 2 })).Code);
        Assert.AreEqual(404, (await test.Post("other", input)).Status);
        Assert.AreEqual("snapshot_conflict", (await test.Post("writer", input with { Revision = 2 })).Code);
        Assert.AreEqual("snapshot_conflict", (await test.Post("writer", input with { Operation = "chat" })).Code);
        Assert.AreEqual("invalid_request", (await test.Post("writer", input with { Passage = new string('x', 4097) })).Code);
        Assert.IsEmpty(test.Calls);

        var result = await test.Post("writer", input);
        Assert.AreEqual(200, result.Status);
        Assert.IsTrue(result.Preview!.Matches(input));
        Assert.AreEqual("no-store", result.CacheControl);
        Assert.AreEqual("request_conflict", (await test.Post("writer", input with { Passage = "Another draft." })).Code);
        Assert.AreEqual(200, (await test.Post("writer", input)).Status);
        Assert.HasCount(1, test.Calls);
        Assert.AreEqual("Bearer fixture-provider-key", test.Calls.Single().Authorization);
        Assert.AreEqual(input, test.Calls.Single().Request);
    }

    [TestMethod]
    public async Task RateAndDailyLimitsAreIndependentByAccountAndChannelAndPersistThroughRestart()
    {
        await using var test = await Fixture.Start(perMinute: 1, generationDaily: 2, chatDaily: 1);
        Assert.AreEqual(200, (await test.Fresh("writer", Request())).Status);
        var rate = await test.Fresh("writer", Request());
        Assert.AreEqual(429, rate.Status);
        Assert.AreEqual("rate_limit", rate.Code);
        Assert.IsTrue(rate.RetryAfter?.TotalSeconds is > 0 and <= 60);
        Assert.AreEqual(200, (await test.Fresh("writer", Request(operation: "chat"))).Status);
        Assert.AreEqual("daily_limit", (await test.Fresh("writer", Request(operation: "chat"))).Code);
        Assert.AreEqual(200, (await test.Fresh("other", Request())).Status);
        test.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.AreEqual(200, (await test.Fresh("writer", Request())).Status);
        var daily = await test.Fresh("writer", Request());
        Assert.AreEqual("daily_limit", daily.Code);
        Assert.IsTrue(daily.RetryAfter?.TotalSeconds is > 0 and <= 86400);
        Assert.HasCount(4, test.Calls);

        await test.RestartGateway();
        Assert.AreEqual("daily_limit", (await test.Fresh("writer", Request())).Code);
        test.Clock.Advance(TimeSpan.FromDays(1));
        Assert.AreEqual(200, (await test.Fresh("writer", Request())).Status);
        Assert.AreEqual(200, (await test.Fresh("writer", Request(operation: "chat"))).Status);
        Assert.HasCount(6, test.Calls);
    }

    [TestMethod]
    public async Task BoundedQueueRejectsOverflowAndCancellationStopsActiveAndQueuedWork()
    {
        var started = Signal();
        var cancelled = Signal();
        await using var test = await Fixture.Start(async (http, request) =>
        {
            if (request.Instruction == "hold")
            {
                started.TrySetResult();
                try { await Task.Delay(Timeout.InfiniteTimeSpan, http.RequestAborted); }
                finally { if (http.RequestAborted.IsCancellationRequested) cancelled.TrySetResult(); }
            }
            return Preview(request);
        }, timeoutMs: 5000, generationDaily: 2);
        var active = Request("hold");
        var pending = test.Fresh("writer", active);
        await started.Task.WaitAsync(AwaitLimit);
        var a = Request();
        var b = Request();
        Assert.AreEqual(204, (await test.Open("writer", test.Lease(a))).Status);
        Assert.AreEqual(204, (await test.Open("writer", test.Lease(b))).Status);
        Task<Reply> first = test.Post("writer", a), second = test.Post("writer", b);
        Task<Reply> overflow = await Task.WhenAny(first, second).WaitAsync(AwaitLimit);
        Reply denied = await overflow;
        Assert.AreEqual(503, denied.Status);
        Assert.AreEqual("queue_full", denied.Code);
        var queued = ReferenceEquals(overflow, first) ? b : a;
        var queuedReply = ReferenceEquals(overflow, first) ? second : first;
        Assert.AreEqual(204, (await test.Cancel("writer", queued)).Status);
        Assert.AreEqual("cancelled", (await queuedReply).Code);
        Assert.AreEqual(204, (await test.Cancel("writer", active)).Status);
        Assert.AreEqual("cancelled", (await pending).Code);
        await cancelled.Task.WaitAsync(AwaitLimit);
        Assert.HasCount(1, test.Calls);
        Assert.AreEqual("cancelled", (await test.Post("writer", active)).Code);
        Assert.AreEqual(200, (await test.Fresh("writer", Request())).Status);
        Assert.AreEqual("daily_limit", (await test.Fresh("writer", Request())).Code);
    }

    [TestMethod]
    public async Task RevokedContextRejectsLateProviderOutputAndCannotBeReopened()
    {
        var started = Signal();
        var release = Signal();
        var finished = Signal();
        await using var test = await Fixture.Start(async (_, input) =>
        {
            started.TrySetResult();
            await release.Task.WaitAsync(AwaitLimit); // The fixture ignores the gateway's attempt to stop the provider.
            finished.TrySetResult();
            return Preview(input);
        });
        var request = Request();
        var grant = test.Lease(request);
        Assert.AreEqual(204, (await test.Open("writer", grant)).Status);
        var waiting = test.Post("writer", request);
        try
        {
            await started.Task.WaitAsync(AwaitLimit);
            Assert.AreEqual(204, (await test.Revoke("writer", request)).Status);
            Reply stale = await waiting;
            Assert.AreEqual(410, stale.Status);
            Assert.AreEqual("context_revoked", stale.Code);
            Assert.IsNull(stale.Preview);
            Assert.AreEqual(410, (await test.Open("writer", grant)).Status);
        }
        finally { release.TrySetResult(); }
        await finished.Task.WaitAsync(AwaitLimit);
        Assert.AreEqual(410, (await test.Post("writer", request)).Status);
        Assert.HasCount(1, test.Calls);
    }

    [TestMethod]
    public async Task TimeoutLeavesTheNativeCheckerResponsiveAndFallsBackWithoutChangingTheSample()
    {
        var started = Signal();
        var stopped = Signal();
        await using var test = await Fixture.Start(async (http, request) =>
        {
            started.TrySetResult();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, http.RequestAborted); }
            finally { if (http.RequestAborted.IsCancellationRequested) stopped.TrySetResult(); }
            return Preview(request);
        }, timeoutMs: 1500);
        var localCheck = new TaskCompletionSource<ParagraphCheck>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var queue = new ParagraphCheckQueue(item => localCheck.TrySetResult(item));
        var pending = new InferenceClient().PreviewSample(test.Account("writer"), test.Key("writer"), Sample, CancellationToken.None);
        await started.Task.WaitAsync(AwaitLimit);
        queue.Schedule(Sample);
        var live = await localCheck.Task.WaitAsync(AwaitLimit);
        Assert.IsTrue(queue.TryPublish(live, item => Assert.AreEqual("were", item.Result!.Suggestions.Single().Replacements[0])));
        Assert.IsFalse(pending.IsCompleted, "The local queue must finish before the stalled remote request.");
        var result = await pending;
        Assert.AreEqual("timeout", result.Remote.Failure);
        Assert.IsNull(result.Remote.Preview);
        Assert.AreEqual("were", result.Local!.Suggestions.Single().Replacements[0]);
        Assert.AreEqual(17UL, result.Local.Revision);
        Assert.AreEqual("We was ready.", Sample.Text);
        await stopped.Task.WaitAsync(AwaitLimit);
    }

    [TestMethod]
    public async Task LostHttpReplyIsReplayedOnceWithoutDuplicateProviderWorkOrCharge()
    {
        await using var test = await Fixture.Start(generationDaily: 1);
        using var lost = new LoseFirstReply();
        using var http = new HttpClient(lost);
        var client = new InferenceClient(http);
        var result = await client.PreviewSample(test.Account("writer"), test.Key("writer"), Sample, CancellationToken.None);
        Assert.AreEqual(2, lost.Posts);
        Assert.HasCount(1, test.Calls);
        Assert.AreEqual("We were ready.", result.Remote.Preview!.Alternatives.Single());
        Assert.IsNull(result.Local);
        Assert.AreEqual("daily_limit", (await test.Fresh("writer", Request())).Code);
        Assert.HasCount(1, test.Calls);
    }

    [TestMethod]
    public async Task InvalidOutputAndNetworkLossReturnOnlyTheLocalResult()
    {
        await using var test = await Fixture.Start((_, request) => Task.FromResult<IResult>(
            Results.Ok(new InferencePreview(1, request.ContextId, request.RequestId, request.Revision + 1, ["wrong revision"]))));
        var account = test.Account("writer");
        var client = new InferenceClient();
        var invalid = await client.PreviewSample(account, test.Key("writer"), Sample, CancellationToken.None);
        Assert.AreEqual("invalid_response", invalid.Remote.Failure);
        Assert.IsNull(invalid.Remote.Preview);
        Assert.AreEqual("were", invalid.Local!.Suggestions.Single().Replacements[0]);
        await test.StopGateway();
        var offline = await client.PreviewSample(account, test.Key("writer"), Sample, CancellationToken.None);
        Assert.AreEqual("service_unavailable", offline.Remote.Failure);
        Assert.IsNull(offline.Remote.Preview);
        Assert.AreEqual("were", offline.Local!.Suggestions.Single().Replacements[0]);
        Assert.AreEqual("We was ready.", Sample.Text);
    }

    [TestMethod]
    public async Task ClientCancellationRevokesTheGrantAndPublishesNoLocalOrRemoteResult()
    {
        var seen = Signal();
        await using var test = await Fixture.Start(async (http, request) =>
        {
            seen.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, http.RequestAborted);
            return Preview(request);
        });
        using var stop = new CancellationTokenSource();
        var run = new InferenceClient().PreviewSample(test.Account("writer"), test.Key("writer"), Sample, stop.Token);
        await seen.Task.WaitAsync(AwaitLimit);
        stop.Cancel();
        try { await run; Assert.Fail("A cancelled preview must not publish a result."); }
        catch (OperationCanceledException) { }
        var original = test.Calls.Single().Request;
        Assert.AreEqual("context_revoked", (await test.Post("writer", original)).Code);
        Assert.HasCount(1, test.Calls);
    }

    [TestMethod]
    public async Task ParagraphRewritesUsePresetsAndRejectChangedNamesOrNumbers()
    {
        const string passage = "Maya Chen will send 2 invoices to Leo Ortiz by 11/27/2026 for $420.50.";
        const string clean = "Maya Chen will send Leo Ortiz 2 invoices by 11/27/2026. The total is $420.50.";
        await using var test = await Fixture.Start((_, request) =>
            Task.FromResult<IResult>(Results.Ok(new InferencePreview(1, request.ContextId, request.RequestId,
                request.Revision, [clean.Replace("Maya Chen", "Maya Rao"), clean.Replace("2 invoices", "3 invoices"), clean]))));
        var client = new ParagraphRewrite(new InferenceClient());
        foreach (RewriteStyle style in Enum.GetValues<RewriteStyle>()
            .Where(style => style is not (RewriteStyle.PersonalMessage or RewriteStyle.PersonalDocument or RewriteStyle.Proofread)))
        {
            var result = await client.Preview(test.Account("writer"), test.Key("writer"), passage, 82, "en-US",
                style, "Use active voice and keep the due date.", CancellationToken.None);
            CollectionAssert.AreEqual(new[] { clean }, result.Alternatives);
            Assert.IsNull(result.Failure);
        }
        Assert.HasCount(6, test.Calls);
        Assert.IsTrue(test.Calls.All(call => call.Request.Passage == passage && call.Request.Revision == 82 &&
            call.Request.Locale == "en-US" && call.Request.Operation == "rewrite" &&
            call.Request.Instruction.Contains("keep every name and number exactly as written", StringComparison.Ordinal)));
        Assert.HasCount(6, test.Calls.Select(call => call.Request.Instruction).Distinct());
        StringAssert.Contains(test.Calls.Last().Request.Instruction, "Use active voice and keep the due date.");
    }

    [TestMethod]
    public async Task ChangedParagraphCancelsThePendingRewriteAndRetryUsesAFreshSnapshot()
    {
        var started = Signal();
        var release = Signal();
        const string before = "Maya Chen plans to file 2 invoices.";
        const string revised = "Maya Chen plans to file 4 invoices.";
        await using var test = await Fixture.Start(async (_, request) =>
        {
            if (request.Revision == 82)
            {
                started.TrySetResult();
                await release.Task.WaitAsync(AwaitLimit);
            }
            string output = request.Passage.Replace("plans to file", "will file");
            return Results.Ok(new InferencePreview(1, request.ContextId, request.RequestId, request.Revision, [output]));
        });
        var client = new ParagraphRewrite(new InferenceClient());
        using var original = new CancellationTokenSource();
        var task = client.Preview(test.Account("writer"), test.Key("writer"), before, 82, "en-US",
            RewriteStyle.Custom, "Use active voice.", original.Token);
        try
        {
            await started.Task.WaitAsync(AwaitLimit);
            original.Cancel();
            try { await task; Assert.Fail("A cancelled paragraph revision must produce no preview."); }
            catch (OperationCanceledException) { }
            Assert.AreEqual("context_revoked", (await test.Post("writer", test.Calls.First().Request)).Code);
        }
        finally { release.TrySetResult(); }
        var retry = await client.Preview(test.Account("writer"), test.Key("writer"), revised, 83, "en-US",
            RewriteStyle.Custom, "Use active voice.", CancellationToken.None);
        CollectionAssert.AreEqual(new[] { "Maya Chen will file 4 invoices." }, retry.Alternatives);
        var requests = test.Calls.Select(call => call.Request).ToArray();
        Assert.HasCount(2, requests);
        Assert.AreEqual(requests[0].Instruction, requests[1].Instruction);
        Assert.AreNotEqual(requests[0].RequestId, requests[1].RequestId);
        Assert.AreNotEqual(requests[0].ContextId, requests[1].ContextId);
    }

    [TestMethod]
    public async Task DesktopChatSendsOnlyTheExplicitAttachmentAndRemovalClearsTheNextTurn()
    {
        await using var test = await Fixture.Start();
        var client = new InferenceClient();
        var account = test.Account("writer");
        string key = test.Key("writer");
        Assert.AreEqual(new InferenceCapabilities("writer", true, true), await client.ChatAccess(account, key, CancellationToken.None));
        var chat = new DesktopChat();
        var shown = new ChatAttachment("Review Draft A", "A contains the blue invoice.", 21);
        Assert.IsNotNull((await chat.Send(client, account, key, "en-US", "Hello.", CancellationToken.None)).Preview);
        chat.Attach(shown);
        Assert.IsNotNull((await chat.Send(client, account, key, "en-US", "Summarize the passage.", CancellationToken.None)).Preview);
        Assert.AreEqual(shown, chat.Attachment);
        chat.RemoveAttachment();
        Assert.IsNotNull((await chat.Send(client, account, key, "en-US", "Explain this term.", CancellationToken.None)).Preview);
        var sent = test.Calls.Select(call => call.Request).ToArray();
        CollectionAssert.AreEqual(new[] { "", shown.Text, "" }, sent.Select(input => input.Passage).ToArray());
        CollectionAssert.AreEqual(new[] { 0UL, 21UL, 0UL }, sent.Select(input => input.Revision).ToArray());
        CollectionAssert.AreEqual(new[] { "Hello.", "Summarize the passage.", "Explain this term." }, sent.Select(input => input.Instruction).ToArray());
        Assert.IsTrue(sent.All(input => input.Operation == "chat"));
        Assert.IsFalse(JsonSerializer.Serialize(sent).Contains(shown.Name, StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task RestrictedAccountsCannotDispatchChatOrAttachmentsBeyondTheirEntitlement()
    {
        await using var test = await Fixture.Start(chatRestrictions: true);
        var client = new InferenceClient();
        foreach (string id in new[] { "writer", "other", "denied" })
        {
            var expected = new InferenceCapabilities(id, id != "denied", id == "writer");
            Assert.AreEqual(expected, await client.ChatAccess(test.Account(id), test.Key(id), CancellationToken.None));
        }
        Assert.IsNull(await client.ChatAccess(test.Account("writer"), test.Key("other"), CancellationToken.None));
        var chat = new DesktopChat();
        chat.Attach(new("Draft A", "Fixture-only attachment.", 21));
        var blocked = await chat.Send(client, test.Account("other"), test.Key("other"), "en-US", "Explain.", CancellationToken.None);
        Assert.AreEqual("chat_attachment_not_allowed", blocked.Failure);
        Assert.IsNull(blocked.Preview);
        chat.RemoveAttachment();
        var denied = await chat.Send(client, test.Account("denied"), test.Key("denied"), "en-US", "Explain.", CancellationToken.None);
        Assert.AreEqual("inference_not_allowed", denied.Failure);
        Assert.IsEmpty(test.Calls);
        var promptOnly = await chat.Send(client, test.Account("other"), test.Key("other"), "en-US", "Explain.", CancellationToken.None);
        Assert.IsNotNull(promptOnly.Preview);
        Assert.AreEqual("", test.Calls.Single().Request.Passage);
    }

    private static InferenceRequest Request(string instruction = "Check this fixture.", string operation = "rewrite") =>
        new(1, Guid.NewGuid(), Guid.NewGuid(), 1, operation, "en-US", "We was ready.", instruction);
    private static IResult Preview(InferenceRequest input) =>
        Results.Ok(new InferencePreview(1, input.ContextId, input.RequestId, input.Revision, ["We were ready."]));
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private sealed record Reply(int Status, string? Code, InferencePreview? Preview, string? CacheControl, TimeSpan? RetryAfter);

    private sealed class LoseFirstReply() : DelegatingHandler(new HttpClientHandler { AllowAutoRedirect = false })
    {
        private int posts;
        public int Posts => posts;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var reply = await base.SendAsync(request, token);
            if (request.Method == HttpMethod.Post && Interlocked.Increment(ref posts) == 1)
            {
                reply.Dispose();
                throw new HttpRequestException("Simulated response loss after the service finished.");
            }
            return reply;
        }
    }

    private sealed class TestClock(DateTimeOffset start) : TimeProvider
    {
        private long ticks = start.UtcTicks;
        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref ticks), TimeSpan.Zero);
        public void Advance(TimeSpan by) => Interlocked.Add(ref ticks, by.Ticks);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly string directory = Directory.CreateTempSubdirectory("typeon-inference-").FullName;
        private readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(8) };
        private readonly Dictionary<string, string> keys = new[] { "writer", "other", "denied" }
            .ToDictionary(id => id, _ => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_'));
        private WebApplication? provider, gateway;
        private string[] settings = [];
        public TestClock Clock { get; } = new(DateTimeOffset.UtcNow);
        public ConcurrentQueue<(InferenceRequest Request, string Authorization)> Calls { get; } = new();

        public static async Task<Fixture> Start(Func<HttpContext, InferenceRequest, Task<IResult>>? respond = null,
            int timeoutMs = 5000, int perMinute = 10, int generationDaily = 30, int chatDaily = 60, bool chatRestrictions = false,
            bool personalVoice = false, string[]? extraSettings = null)
        {
            var test = new Fixture();
            try
            {
                string[] binding = ["--urls=http://127.0.0.1:0", "--Logging:LogLevel:Default=Critical"];
                var builder = WebApplication.CreateBuilder(binding);
                test.provider = builder.Build();
                test.provider.MapPost("/model", async (HttpContext http, InferenceRequest request) =>
                {
                    test.Calls.Enqueue((request, http.Request.Headers.Authorization.ToString()));
                    return respond is null ? Preview(request) : await respond(http, request);
                });
                await test.provider.StartAsync();
                test.settings = [..binding, "--DataDirectory=" + test.directory,
                    "--Inference:ProviderUrl=" + test.provider.Urls.Single() + "/model",
                    "--Inference:ProviderKey=fixture-provider-key", "--Inference:Accounts:writer=both", "--Inference:Accounts:other=both",
                    "--Inference:Concurrent=1", "--Inference:Queue=1", $"--Inference:TimeoutMs={timeoutMs}",
                    $"--Inference:PerMinute={perMinute}", $"--Inference:GenerationDaily={generationDaily}", $"--Inference:ChatDaily={chatDaily}",
                    ..test.keys.Select(entry => $"--AccountKeys:{entry.Key}={Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(entry.Value)))}")];
                if (chatRestrictions)
                    test.settings = [..test.settings, "--Inference:ChatAttachments:other=false", "--Inference:Accounts:denied=generation"];
                if (personalVoice)
                    test.settings = [..test.settings, "--Inference:PersonalVoice:writer=true"];
                if (extraSettings is not null)
                    test.settings = [..test.settings, ..extraSettings];
                await test.RestartGateway();
                return test;
            }
            catch { await test.DisposeAsync(); throw; }
        }

        public string Key(string account) => keys[account];
        public string VoiceStore(string account) => Path.Combine(directory, "personal-voice", account + ".json");
        public void DisableVoice() => gateway!.Configuration["Inference:PersonalVoice:writer"] = "false";
        public PreferenceAccount Account(string id) => PreferenceAccount.Create(gateway!.Urls.Single(), id);
        public InferenceGrant Lease(InferenceRequest input) => new(input.ContextId, input.Revision, input.Channel!, Clock.GetUtcNow().AddMinutes(2));
        public Task<Reply> Open(string id, InferenceGrant grant, string? key = null) => Send(HttpMethod.Put, id, grant.ContextId, null, grant, key);
        public Task<Reply> Post(string id, InferenceRequest request) => Send(HttpMethod.Post, id, request.ContextId, request.RequestId, request);
        public Task<Reply> Cancel(string id, InferenceRequest request) => Send(HttpMethod.Delete, id, request.ContextId, request.RequestId, null);
        public Task<Reply> Revoke(string id, InferenceRequest request) => Send(HttpMethod.Delete, id, request.ContextId, null, null);
        public async Task<Reply> Fresh(string id, InferenceRequest request)
        {
            Assert.AreEqual(204, (await Open(id, Lease(request))).Status);
            return await Post(id, request);
        }

        private async Task<Reply> Send(HttpMethod method, string id, Guid context, Guid? request, object? body, string? key = null)
        {
            string path = $"/v1/inference/{id}/contexts/{context}" + (request is { } job ? $"/requests/{job}" : "");
            using var message = new HttpRequestMessage(method, gateway!.Urls.Single() + path);
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key ?? keys[id]);
            if (body is not null)
                message.Content = JsonContent.Create(body, body.GetType(), options: PreferenceFiles.Json);
            using var response = await http.SendAsync(message);
            var preview = response.StatusCode == HttpStatusCode.OK
                ? await response.Content.ReadFromJsonAsync<InferencePreview>(PreferenceFiles.Json) : null;
            var error = !response.IsSuccessStatusCode && response.Content.Headers.ContentType?.MediaType == "application/json"
                ? await response.Content.ReadFromJsonAsync<InferenceError>(PreferenceFiles.Json) : null;
            return new((int)response.StatusCode, error?.Code, preview, response.Headers.CacheControl?.ToString(), response.Headers.RetryAfter?.Delta);
        }

        public async Task RestartGateway()
        {
            await StopGateway();
            gateway = SyncService.Build(settings, Clock);
            await gateway.StartAsync();
        }

        public async Task StopGateway()
        {
            if (gateway is not { } active)
                return;
            await active.StopAsync();
            await active.DisposeAsync();
            gateway = null;
        }

        public async ValueTask DisposeAsync()
        {
            http.Dispose();
            await StopGateway();
            if (provider is { } upstream)
            {
                await upstream.StopAsync();
                await upstream.DisposeAsync();
            }
            Directory.Delete(directory, recursive: true);
        }
    }
}
