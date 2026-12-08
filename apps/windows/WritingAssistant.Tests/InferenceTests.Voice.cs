using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TypeOn.Inference;
using WritingAssistant.Engine;

namespace WritingAssistant.Tests;

public sealed partial class InferenceTests
{
    private const string MessageSample = "Hi team, we’ll keep the handoff simple and send the checklist tomorrow. Thanks for checking the details and helping us stay on schedule.";
    private const string DocumentSample = "Pursuant to the project charter, the operating team will document each decision and retain the approved supporting material. Accordingly, the review record will identify the decision owner and next steps.";

    [TestMethod]
    public void PersonalVoiceUsesOnlyAuthorizedBoundedSamples()
    {
        Assert.ThrowsExactly<ArgumentException>(() => VoiceEnrollment.Analyze(MessageSample, false));
        Assert.ThrowsExactly<ArgumentException>(() => VoiceEnrollment.Analyze("One very short sentence.", true));
        Assert.ThrowsExactly<ArgumentException>(() => VoiceEnrollment.Analyze(new string('x', VoiceEnrollment.SampleLimit + 1), true));
        var message = VoiceEnrollment.Analyze(MessageSample, true);
        var document = VoiceEnrollment.Analyze(DocumentSample, true);
        Assert.AreEqual("conversational", message.Register);
        Assert.IsTrue(message.Contractions);
        Assert.AreEqual("formal", document.Register);
        Assert.IsFalse(document.Contractions);
    }

    [TestMethod]
    [DoNotParallelize]
    public async Task PersonalVoiceIsVersionedAndRestrictedToEntitledAccounts()
    {
        const string passage = "We can send the draft to Maya by Friday with 12 entries and the notes from https://example.org/brief.";
        const string message = "We can send Maya the draft by Friday. It’ll include 12 entries and the notes from https://example.org/brief.";
        const string document = "We can provide the draft to Maya by Friday, including 12 entries and the notes from https://example.org/brief.";
        await using var test = await Fixture.Start((_, req) =>
        {
            string valid = req.Instruction.Contains("for a message", StringComparison.Ordinal) ? message : document;
            return Task.FromResult<IResult>(Results.Ok(new InferencePreview(1, req.ContextId, req.RequestId, req.Revision,
                [valid, valid.Replace("12", "14"), valid.Replace("/brief", "/summary")])));
        }, personalVoice: true);
        var owner = test.Account("writer");
        var other = test.Account("other");
        var key = test.Key("writer");
        var client = new VoiceClient();
        var token = CancellationToken.None;
        var messageTraits = VoiceEnrollment.Analyze(MessageSample, true);
        var documentTraits = VoiceEnrollment.Analyze(DocumentSample, true);
        var update = new VoiceUpdate(null, messageTraits, documentTraits);
        Assert.IsNull((await client.Read(owner, key, token))?.Profile);
        Assert.IsNull(await client.Save(other, test.Key("other"), update, token));
        var unauthorized = await Assert.ThrowsExactlyAsync<HttpRequestException>(
            () => client.Read(owner, test.Key("other"), token));
        Assert.AreEqual(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        using (var http = new HttpClient())
        using (var containingRawSample = new HttpRequestMessage(HttpMethod.Put, new Uri(owner.Endpoint + "v1/voice/writer")))
        {
            containingRawSample.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            containingRawSample.Content = new StringContent("""
                {"message":{"register":"neutral","sentenceLength":"short","contractions":true},
                "document":{"register":"formal","sentenceLength":"varied","contractions":false},"sample":"not uploaded"}
                """, Encoding.UTF8, "application/json");
            using var response = await http.SendAsync(containingRawSample);
            Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        }
        var saved = (await client.Save(owner, key, update, token))!.Profile!;
        var file = await File.ReadAllTextAsync(test.VoiceStore("writer"));
        Assert.IsFalse(file.Contains("checklist", StringComparison.Ordinal));
        Assert.IsFalse(file.Contains("project charter", StringComparison.Ordinal));
        var conflicting = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => client.Save(owner, key, update, token));
        Assert.AreEqual(HttpStatusCode.Conflict, conflicting.StatusCode);
        var input = Request() with { Voice = new(saved.Revision, VoiceAudience.Message) };
        Assert.AreEqual("voice_not_allowed", (await test.Fresh("other", input)).Code);
        Assert.AreEqual("voice_language", (await test.Fresh("writer", input with { Locale = "fr" })).Code);
        Assert.IsEmpty(test.Calls);
        var rewrite = new ParagraphRewrite(new InferenceClient());
        var first = await rewrite.Preview(owner, key, passage, 10, "en-US", RewriteStyle.PersonalMessage, null, token,
            new(saved.Revision, VoiceAudience.Message));
        var second = await rewrite.Preview(owner, key, passage, 11, "en-US", RewriteStyle.PersonalDocument, null, token,
            new(saved.Revision, VoiceAudience.Document));
        CollectionAssert.AreEqual(new[] { message }, first.Alternatives);
        CollectionAssert.AreEqual(new[] { document }, second.Alternatives);
        Assert.IsEmpty(ParagraphRewrite.Filter(passage, [message.Replace("Maya", "Amara"), document.Replace("can", "will").Replace("12", "13")]));
        Assert.IsTrue(test.Calls.All(call => call.Request.Passage == passage && call.Request.Voice is null &&
            !call.Request.Instruction.Contains("project charter", StringComparison.Ordinal)));
        StringAssert.Contains(test.Calls.First().Request.Instruction, "conversational voice for a message");
        StringAssert.Contains(test.Calls.Last().Request.Instruction, "formal voice for a document");
        var updated = (await client.Save(owner, key, update with
        {
            ExpectedRevision = saved.Revision,
            Message = messageTraits with { SentenceLength = "varied", Contractions = false },
        }, token))!.Profile!;
        Assert.AreNotEqual(saved.Revision, updated.Revision);
        Assert.AreEqual("varied", updated.Message.SentenceLength);
        Assert.IsFalse(updated.Message.Contractions);
        Assert.AreEqual("voice_changed", (await test.Fresh("writer", input)).Code);
        await test.RestartGateway();
        owner = test.Account("writer");
        Assert.AreEqual(updated, (await client.Read(owner, key, token))?.Profile);
        test.DisableVoice();
        Assert.IsFalse((await client.Read(owner, key, token))!.Enabled);
        await client.Delete(owner, key, updated.Revision, token);
        Assert.IsFalse(File.Exists(test.VoiceStore("writer")));
        Assert.IsNull(await client.Read(owner, key, token));
        await test.RestartGateway();
        Assert.IsNull((await client.Read(test.Account("writer"), key, token))?.Profile);
    }

    [TestMethod]
    [DoNotParallelize]
    public async Task DeletingVoiceInvalidatesACompletedReplayAndAnInFlightResponse()
    {
        var entered = Signal();
        var release = Signal();
        try
        {
            await using var test = await Fixture.Start(async (_, request) =>
            {
                if (request.Revision == 3)
                {
                    entered.TrySetResult();
                    await release.Task.WaitAsync(AwaitLimit);
                }
                return Preview(request);
            }, personalVoice: true);
            var client = new VoiceClient();
            var owner = test.Account("writer");
            var key = test.Key("writer");
            var profile = (await client.Save(owner, key, new(null, new("conversational", "short", true),
                new("formal", "balanced", false)), CancellationToken.None))!.Profile!;
            var cached = Request() with { Voice = new(profile.Revision, VoiceAudience.Message) };
            Assert.AreEqual(200, (await test.Fresh("writer", cached)).Status);
            var running = Request() with { Revision = 3, Voice = new(profile.Revision, VoiceAudience.Document) };
            Assert.AreEqual(204, (await test.Open("writer", test.Lease(running))).Status);
            var pending = test.Post("writer", running);
            await entered.Task.WaitAsync(AwaitLimit);
            await client.Delete(owner, key, profile.Revision, CancellationToken.None);
            Assert.AreEqual("voice_changed", (await test.Post("writer", cached)).Code);
            var result = await pending.WaitAsync(AwaitLimit);
            Assert.AreEqual("voice_changed", result.Code);
            Assert.IsNull(result.Preview);
            release.TrySetResult();
            Assert.IsNull((await client.Read(owner, key, CancellationToken.None))?.Profile);
            Assert.HasCount(2, test.Calls);
        }
        finally { release.TrySetResult(); }
    }
}
