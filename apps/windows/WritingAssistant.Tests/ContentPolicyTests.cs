using System.Net.Http.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TypeOn.Inference;
using TypeOn.Preferences;
using WritingAssistant.Engine;

namespace WritingAssistant.Tests;

[TestClass]
public sealed class ContentPolicyTests
{
    internal static ContentFixture Sample => PreferenceFiles.Read<ContentFixture>(Path.Combine(AppContext.BaseDirectory, "content-policy.json"))!;

    [TestMethod]
    public void RulesDistinguishExactDomainsNestedSubdomainsAndIdnAndRequireBrowserMetadata()
    {
        var fixture = Sample;
        var rules = new DomainExclusions(fixture.Domains);
        foreach (string url in fixture.Allowed)
            Assert.IsTrue(rules.Allows([DomainExclusions.DocumentHost(url)!]), url);
        foreach (string url in fixture.Excluded)
            Assert.IsFalse(rules.Allows([DomainExclusions.DocumentHost(url)!]), url);
        Assert.IsFalse(rules.Allows(["public.example", "sub.internal.example"]));
        Assert.IsFalse(rules.Allows(null));
        Assert.IsNull(DomainExclusions.DocumentHost("about:blank"));
        Assert.IsNull(DomainExclusions.DocumentHost("https://private.example@public.example/"));
        Assert.ThrowsExactly<ArgumentException>(() => new DomainExclusions(["https://private.example/path"]));
    }

    [TestMethod]
    public void MaskedUtf16OffsetsMatchTheOriginalAndAnAdjacentEditLeavesEveryValueIntact()
    {
        var fixture = Sample;
        var masked = ContentRedaction.Apply(fixture.Text, ContentRedaction.All);
        Assert.AreEqual(fixture.Masked, masked.Text);
        Assert.AreEqual(fixture.Text.Length, masked.Text.Length);
        Assert.HasCount(4, masked.Ranges);
        Assert.IsTrue(masked.Intersects(masked.Ranges[0].Start - 1, masked.Ranges[0].Start + 1));
        Assert.IsFalse(masked.Intersects(masked.Ranges[0].Start - 1, masked.Ranges[0].Start));
        Assert.IsFalse(masked.Intersects(masked.Ranges[0].End, masked.Ranges[0].End + 1));
        using var checker = new CheckerClient();
        var result = checker.Analyze(new(1, "fixture", "draft", 9, "en-US", masked.Text, 1));
        var edit = result.Suggestions.Last(item => item.Original == "was" && item.Replacements.Contains("were"));
        Assert.AreEqual(fixture.Text.LastIndexOf("was", StringComparison.Ordinal), edit.Start);
        Assert.IsFalse(masked.Intersects(edit.Start, edit.End));
        Assert.AreEqual(edit.Original, fixture.Text[edit.Start..edit.End]);
        string corrected = fixture.Text[..edit.Start] + "were" + fixture.Text[edit.End..];
        Assert.EndsWith("We were ready.", corrected);
        foreach (string value in fixture.Values)
            Assert.Contains(value, corrected);
        Assert.AreEqual(fixture.Text.Replace(fixture.Values[0], new string(ContentRedaction.Mask, fixture.Values[0].Length)),
            ContentRedaction.Apply(fixture.Text, SensitiveData.Email).Text);
    }

    internal sealed record ContentFixture(string Text, string[] Values, string Instruction, string[] Domains,
        string[] Allowed, string[] Excluded)
    {
        public string Masked => Values.Aggregate(Text, (text, secret) => text.Replace(secret, new string(ContentRedaction.Mask, secret.Length)));
    }
}

public sealed partial class InferenceTests
{
    [TestMethod]
    public async Task DesktopMasksBothWireFieldsAndRejectsARewriteAcrossSensitiveText()
    {
        await using var test = await Fixture.Start();
        var fixture = ContentPolicyTests.Sample;
        var bodies = new List<(string? Passage, string? Instruction)>();
        using var capture = new RecordingHandler(async (request, token) =>
        {
            if (request.Method == HttpMethod.Post)
            {
                var body = await request.Content!.ReadFromJsonAsync<InferenceRequest>(PreferenceFiles.Json, token);
                bodies.Add((body!.Passage, body.Instruction));
            }
        });
        using var http = new HttpClient(capture);
        var client = new InferenceClient(http, () => new(ContentRedaction.All, CancellationToken.None, () => true));
        var request = Request(operation: "chat") with { Passage = fixture.Text, Instruction = fixture.Instruction };
        var result = await client.Preview(test.Account("writer"), test.Key("writer"), request, CancellationToken.None);
        Assert.IsNotNull(result.Preview);
        Assert.IsTrue(result.PassageRedacted);
        string maskedPrompt = fixture.Instruction.Replace("review@example.invalid", new string(ContentRedaction.Mask, 22));
        Assert.AreEqual((fixture.Masked, maskedPrompt), bodies.Single());
        Assert.AreEqual(fixture.Masked, test.Calls.Single().Request.Passage);
        Assert.AreEqual(maskedPrompt, test.Calls.Single().Request.Instruction);

        var rewrite = await new ParagraphRewrite(client).Preview(test.Account("writer"), test.Key("writer"), fixture.Text,
            request.Revision, request.Locale, RewriteStyle.Improve, null, CancellationToken.None);
        Assert.AreEqual("sensitive_passage", rewrite.Failure);
        Assert.IsEmpty(rewrite.Alternatives);
    }

    [TestMethod]
    public async Task ContentPolicyRevocationDiscardsInFlightResultsAndCancelsTheProvider()
    {
        var started = Signal();
        var stopped = Signal();
        await using var test = await Fixture.Start(async (http, request) =>
        {
            started.SetResult();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, http.RequestAborted); }
            finally { stopped.SetResult(); }
            return Preview(request);
        });
        using var revoke = new CancellationTokenSource();
        var client = new InferenceClient(() => new(ContentRedaction.All, revoke.Token, () => true));
        var sample = ContentPolicyTests.Sample;
        var result = client.Preview(test.Account("writer"), test.Key("writer"), Request() with { Passage = sample.Text },
            CancellationToken.None);
        await started.Task.WaitAsync(AwaitLimit);
        revoke.Cancel();
        var rejected = await result.WaitAsync(AwaitLimit);
        await stopped.Task.WaitAsync(AwaitLimit);
        Assert.AreEqual("policy_changed", rejected.Failure);
        Assert.IsNull(rejected.Preview);
        Assert.AreEqual(sample.Masked, test.Calls.Single().Request.Passage);
    }

    [TestMethod]
    public async Task WorkGroupsCombineContentRulesAndServiceMasksAnUnsanitizedClientRequest()
    {
        await using var test = await Fixture.Start(extraSettings:
        [
            "--ManagedPolicy:Groups:base:ExcludedDomains=private.example",
            "--ManagedPolicy:Groups:base:Redact=Email,Phone",
            "--ManagedPolicy:Groups:work:ExcludedDomains=*.internal.example",
            "--ManagedPolicy:Groups:work:Redact=PaymentCard,UsSsn",
            "--ManagedPolicy:Accounts:writer=base,work",
        ]);
        var policy = await new ManagedPolicyClient().Read(test.Account("writer"), test.Key("writer"));
        Assert.IsNotNull(policy);
        CollectionAssert.AreEquivalent(new[] { "private.example", "*.internal.example" }, policy.ExcludedDomains!);
        Assert.AreEqual(ContentRedaction.All, policy.Redact);
        var sample = ContentPolicyTests.Sample;
        var outcome = await test.Fresh("writer", Request() with { Passage = sample.Text });
        Assert.AreEqual(200, outcome.Status);
        Assert.AreEqual(sample.Masked, test.Calls.Single().Request.Passage);
    }

    private sealed class RecordingHandler(Func<HttpRequestMessage, CancellationToken, Task> capture)
        : DelegatingHandler(new HttpClientHandler { AllowAutoRedirect = false })
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await capture(request, cancellationToken);
            return await base.SendAsync(request, cancellationToken);
        }
    }
}
