using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TypeOn.Preferences;
using WritingAssistant.Engine;

namespace WritingAssistant.Tests;

[TestClass]
public sealed class AccountToolsTests
{
    private static KnowledgeTerm[] Terms() =>
        PreferenceFiles.Read<KnowledgeTerm[]>(Path.Combine(AppContext.BaseDirectory, "knowledge.json"))!;

    [TestMethod]
    [DoNotParallelize]
    public async Task KnowledgeImportsUpdatesAndRevokesTermsWithinAnAuthorizedGroup()
    {
        string data = Directory.CreateTempSubdirectory("typeon-knowledge-").FullName;
        var clock = new TestClock();
        using var http = new HttpClient();
        var client = new AccountToolsClient();
        try
        {
            await using var service = await Start(data, clock);
            var origin = new Uri(service.Urls.Single());
            var entries = Terms();
            var expiring = new KnowledgeTerm("short", "Temporary term", [], false, "Available briefly.",
                "Operations starter list", ExpiresAt: clock.GetUtcNow().AddSeconds(10));
            await Check("editor", "import", new KnowledgeImport(0, [.. entries, expiring]), HttpStatusCode.OK);
            await Check("reader", "import", new KnowledgeImport(1, entries), HttpStatusCode.Forbidden);
            await Check("editor", "import", new KnowledgeImport(0, entries), HttpStatusCode.Conflict);
            await Check("editor", "import", new KnowledgeImport(1, [entries[0] with { Link = "https://user@example.org/" }]),
                HttpStatusCode.BadRequest);
            using (var wrongKey = await Send(http, origin, HttpMethod.Get, "knowledge/reader", "other", null))
                Assert.AreEqual(HttpStatusCode.Unauthorized, wrongKey.StatusCode);
            using (var noAdmin = await Send(http, origin, HttpMethod.Get, "knowledge/reader/admin", "reader", null))
                Assert.AreEqual(HttpStatusCode.Forbidden, noAdmin.StatusCode);
            Assert.IsNull(await Read("unassigned"));
            Assert.IsEmpty((await Read("same-org"))!.Terms);
            Assert.IsEmpty((await Read("other"))!.Terms);

            var before = (await Read("reader"))!;
            Assert.AreEqual(1L, before.Version);
            Assert.AreEqual("northwind", before.Organization);
            Assert.AreEqual("editing", before.Group);
            Assert.AreEqual("Operations starter list", before.Terms.Single(term => term.Id == "relay-board").List);
            CollectionAssert.AreEqual(new[] { "relay-board", "cad", "short" },
                before.Match("RB then cad and CAD; xRB launch desk and Temporary term.").Select(term => term.Id).ToArray());
            Assert.IsEmpty(before.Match("pre-RBish; xCAD, launch desk, cad."));
            await Check("editor", "import", new KnowledgeImport(1, [entries[0] with { Definition = "Updated company definition." }]),
                HttpStatusCode.OK);
            var updated = (await Read("reader"))!;
            Assert.AreEqual(2L, updated.Version);
            Assert.AreEqual("Updated company definition.", updated.Match("Relay Board.").Single().Definition);
            clock.Advance(TimeSpan.FromSeconds(11));
            Assert.IsEmpty((await Read("reader"))!.Match("Temporary term"));
            await Check("editor", "revoke", new KnowledgeRemoval(2, "relay-board"), HttpStatusCode.OK);
            var revoked = (await Read("reader"))!;
            Assert.AreEqual(3L, revoked.Version);
            Assert.IsEmpty(revoked.Match("RB or Relay Board or handoff board"));
            Assert.AreEqual("cad", revoked.Match("CAD").Single().Id);

            await service.StopAsync();
            await using var restarted = await Start(data, clock);
            var after = await client.ReadKnowledge(Account(restarted, "reader"), Key("reader"), CancellationToken.None);
            Assert.AreEqual(3L, after!.Version);
            Assert.IsEmpty(after.Match("RB or Temporary term"));

            Task<KnowledgeCatalog?> Read(string account) => client.ReadKnowledge(Account(service, account), Key(account), CancellationToken.None);
            async Task Check<T>(string account, string action, T body, HttpStatusCode expected)
            {
                using var result = await Send(http, origin, HttpMethod.Post, $"knowledge/{account}/{action}", account, body!);
                Assert.AreEqual(expected, result.StatusCode);
            }
        }
        finally { Directory.Delete(data, recursive: true); }
    }

    [TestMethod]
    [DoNotParallelize]
    public async Task AWindowsRetryRecordsOneCorrectionAcrossRestartAndReportingIsOptIn()
    {
        string data = Directory.CreateTempSubdirectory("typeon-progress-").FullName;
        var clock = new TestClock();
        using var http = new HttpClient();
        var client = new AccountToolsClient();
        var cancel = CancellationToken.None;
        try
        {
            await using var service = await Start(data, clock);
            var origin = new Uri(service.Urls.Single());
            var reader = Account(service, "reader");
            var before = await client.ReadProgress(reader, Key("reader"), cancel);
            Assert.IsNull(before.Consent);
            Assert.IsEmpty(before.Days);
            var eventId = Guid.NewGuid();
            using (var denied = await Send(http, origin, HttpMethod.Post, "progress/reader/events", "reader",
                new ProgressEvent(eventId, Guid.NewGuid(), clock.GetUtcNow())))
                Assert.AreEqual(HttpStatusCode.Forbidden, denied.StatusCode);
            var enabled = await client.SetProgress(reader, Key("reader"), true, cancel);
            var correction = new ProgressEvent(eventId, enabled.Consent!.Value, clock.GetUtcNow());
            var attempts = new List<string>();
            await using var proxy = WebApplication.Create(["--urls=http://127.0.0.1:0", "--Logging:LogLevel:Default=Warning"]);
            proxy.MapPost("/v1/progress/reader/events", async (HttpContext context) =>
            {
                using var input = new StreamReader(context.Request.Body);
                string payload = await input.ReadToEndAsync();
                attempts.Add(payload);
                using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(origin, "v1/progress/reader/events"))
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json")
                };
                request.Headers.Authorization = AuthenticationHeaderValue.Parse(context.Request.Headers.Authorization.ToString());
                using var result = await http.SendAsync(request);
                result.EnsureSuccessStatusCode();
                if (attempts.Count == 1) context.Abort();
                else context.Response.StatusCode = (int)result.StatusCode;
            });
            await proxy.StartAsync();
            await client.RecordCorrection(Account(proxy, "reader"), Key("reader"), correction, cancel);
            Assert.HasCount(2, attempts);
            Assert.AreEqual(attempts[0], attempts[1]);
            Assert.AreEqual(1, (await client.ReadProgress(reader, Key("reader"), cancel)).Days.Single().CorrectionsApplied);
            var manager = Account(service, "editor");
            Assert.IsNull((await client.ReadProgress(manager, Key("editor"), cancel)).Team);
            var partner = Account(service, "partner");
            var partnerConsent = (await client.SetProgress(partner, Key("partner"), true, cancel)).Consent!.Value;
            await client.RecordCorrection(partner, Key("partner"), new(Guid.NewGuid(), partnerConsent, clock.GetUtcNow()), cancel);
            var aggregate = await client.ReadProgress(manager, Key("editor"), cancel);
            Assert.IsTrue(aggregate.CanViewTeam);
            Assert.AreEqual(new TeamProgress(2, 2), aggregate.Team);
            Assert.IsEmpty(aggregate.Days);
            Assert.IsFalse((await client.ReadProgress(reader, Key("reader"), cancel)).CanViewTeam);
            Assert.IsNull((await client.ReadProgress(Account(service, "other"), Key("other"), cancel)).Team);
            using (var other = await Send(http, origin, HttpMethod.Get, "progress/reader", "other", null))
                Assert.AreEqual(HttpStatusCode.Unauthorized, other.StatusCode);
            using (var draft = await Send(http, origin, HttpMethod.Post, "progress/reader/events", "reader",
                new { correction.Id, correction.Consent, correction.OccurredAt, text = "Never store this data." }))
                Assert.AreEqual(HttpStatusCode.BadRequest, draft.StatusCode);
            await service.StopAsync();
            await using var restarted = await Start(data, clock);
            var restartedReader = Account(restarted, "reader");
            await client.RecordCorrection(restartedReader, Key("reader"), correction, cancel);
            Assert.AreEqual(1, (await client.ReadProgress(restartedReader, Key("reader"), cancel)).Days.Single().CorrectionsApplied);
            var off = await client.SetProgress(restartedReader, Key("reader"), false, cancel);
            Assert.IsEmpty(off.Days);
            Assert.IsNull(off.Consent);
            Assert.IsNull((await client.ReadProgress(Account(restarted, "editor"), Key("editor"), cancel)).Team);
            var again = await client.SetProgress(restartedReader, Key("reader"), true, cancel);
            Assert.AreNotEqual(correction.Consent, again.Consent);
            using var stale = await Send(http, new Uri(restarted.Urls.Single()), HttpMethod.Post,
                "progress/reader/events", "reader", correction);
            Assert.AreEqual(HttpStatusCode.Forbidden, stale.StatusCode);
            Assert.IsEmpty((await client.ReadProgress(restartedReader, Key("reader"), cancel)).Days);
            clock.Advance(TimeSpan.FromDays(30));
            Assert.IsEmpty((await client.ReadProgress(Account(restarted, "partner"), Key("partner"), cancel)).Days);
        }
        finally { Directory.Delete(data, recursive: true); }
    }

    private static PreferenceAccount Account(WebApplication app, string id) => PreferenceAccount.Create(app.Urls.Single(), id);
    private static string Key(string account) => account.PadRight(43, 'k');

    private static async Task<WebApplication> Start(string data, TimeProvider clock)
    {
        var settings = new List<string> { "--urls=http://127.0.0.1:0", "--DataDirectory=" + data, "--Logging:LogLevel:Default=Warning" };
        foreach (string account in new[] { "editor", "reader", "partner", "same-org", "other", "unassigned" })
            settings.Add("--AccountKeys:" + account + "=" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Key(account)))));
        foreach (var (account, organization, group) in new[] { ("editor", "northwind", "editing"), ("reader", "northwind", "editing"),
            ("partner", "northwind", "editing"), ("same-org", "northwind", "finance"), ("other", "harbour", "editing") })
        {
            settings.Add($"--Knowledge:Accounts:{account}:Organization={organization}");
            settings.Add($"--Knowledge:Accounts:{account}:Group={group}");
            settings.Add($"--Knowledge:Accounts:{account}:Role={(account == "editor" ? "editor" : "reader")}");
            settings.Add($"--Reporting:Accounts:{account}:Organization={organization}");
            settings.Add($"--Reporting:Accounts:{account}:Group={group}");
            settings.Add($"--Reporting:Accounts:{account}:Role={(account is "editor" or "other" ? "manager" : "member")}");
        }
        var service = SyncService.Build([.. settings], clock);
        await service.StartAsync();
        return service;
    }

    private static async Task<HttpResponseMessage> Send(HttpClient client, Uri origin, HttpMethod method, string path, string account, object? body)
    {
        using var request = new HttpRequestMessage(method, new Uri(origin, "v1/" + path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Key(account));
        if (body is not null) request.Content = JsonContent.Create(body, options: PreferenceFiles.Json);
        var response = await client.SendAsync(request);
        if (response.StatusCode != HttpStatusCode.BadRequest)
            Assert.AreEqual("no-store", response.Headers.CacheControl?.ToString());
        return response;
    }

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan duration) => now += duration;
    }
}
