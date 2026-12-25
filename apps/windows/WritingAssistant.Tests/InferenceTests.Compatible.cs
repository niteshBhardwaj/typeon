using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TypeOn.Preferences;
using WritingAssistant.Engine;

namespace WritingAssistant.Tests;

public sealed partial class InferenceTests
{
    private const string GroqUrl = "https://api.groq.com/openai/v1/chat/completions";
    private const string GroqModel = "openai/gpt-oss-120b";

    [TestMethod]
    public async Task CompatibleApiUsesEncryptedProfilesAndChecksPrivacyBeforeSending()
    {
        using var directory = new TemporaryProfile();
        int sends = 0;
        const string key = "synthetic-test-key";
        using var http = new HttpClient(new ResponsesHandler(async (message, token) =>
        {
            sends++;
            Assert.AreEqual(HttpMethod.Post, message.Method);
            Assert.AreEqual(GroqUrl, message.RequestUri!.AbsoluteUri);
            Assert.AreEqual("Bearer " + key, message.Headers.Authorization!.ToString());
            using var doc = JsonDocument.Parse(await message.Content!.ReadAsStringAsync(token));
            var body = doc.RootElement;
            Assert.AreEqual(GroqModel, body.GetProperty("model").GetString());
            Assert.AreEqual(2, body.GetProperty("messages").GetArrayLength());
            Assert.AreEqual("system", body.GetProperty("messages")[0].GetProperty("role").GetString());
            Assert.AreEqual("user", body.GetProperty("messages")[1].GetProperty("role").GetString());
            Assert.DoesNotContain(key, body.ToString());
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { choices = new[] {
                new { finish_reason = "stop", message = new { content = "We were ready." } } } }) };
        }));
        var store = new CompatibleConnections(directory.Path, http);
        await store.SaveAndUse(null, GroqUrl, GroqModel, key, default);
        var id = store.Active!.Id;
        Assert.DoesNotContain(key, System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Directory.GetFiles(directory.Path).Single())));
        var connection = new ChatGptConnection(directory.Path, http, TimeProvider.System);
        await connection.Compatible.Load(default);
        Assert.AreEqual(id, connection.Compatible.Active!.Id);
        var input = Request("Proofread only.", "correct") with { Passage = "We was ready." };
        var policy = new InferenceContentPolicy(SensitiveData.Email, default, () => true);
        var result = await connection.Preview(id, input, policy, default, preferredModel: "ignore-me");
        Assert.AreEqual(GroqModel, result.Model);
        Assert.AreEqual("We were ready.", result.Preview!.Alternatives.Single());
        Assert.AreEqual("sensitive_passage", (await connection.Preview(id, input with { Passage = "Send to john@example.com." }, policy, default)).Failure);
        Assert.AreEqual("policy_changed", (await connection.Preview(id, input, policy with { IsCurrent = () => false }, default)).Failure);
        await connection.Compatible.SaveAndUse(null, "https://example.test/v1/chat/completions", "another/model", "second", default);
        Assert.HasCount(2, connection.Compatible.Saved);
        Assert.AreEqual("policy_changed", (await connection.Preview(id, input, policy, default)).Failure);
        await connection.Compatible.SaveAndUse(id, GroqUrl, "other-model:latest", "", default);
        Assert.AreEqual("other-model:latest", connection.Compatible.Active!.Model);
        await connection.Compatible.Remove(connection.Compatible.Active.Id, default);
        await store.Load(default);
        Assert.IsNull(store.Active);
        Assert.HasCount(1, store.Saved);
        Assert.AreEqual(1, sends);
    }

    [TestMethod]
    [DataRow("http://example.test/chat/completions")]
    [DataRow("https://user:pass@example.test/chat/completions")]
    [DataRow("https://example.test/chat/completions?token=secret")]
    [DataRow("https://example.test/chat/completions#fragment")]
    [DataRow("https://example.test/v1/responses")]
    public async Task CompatibleApiRejectsInvalidEndpoints(string url)
    {
        using var directory = new TemporaryProfile();
        using var http = new HttpClient();
        var store = new CompatibleConnections(directory.Path, http);
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => store.SaveAndUse(null, url, GroqModel, "test", default));
    }

    [TestMethod]
    public async Task CompatibleApiNeverReusesKeyAtAnotherUrlOrAcceptsPartialOutput()
    {
        using var directory = new TemporaryProfile();
        int sends = 0;
        using var http = new HttpClient(new ResponsesHandler((_, _) =>
        {
            sends++;
            return Task.FromResult(new HttpResponseMessage(sends == 1 ? HttpStatusCode.Unauthorized : HttpStatusCode.OK)
            { Content = JsonContent.Create(new { choices = new[] { new { finish_reason = "length", message = new { content = "half" } } } }) });
        }));
        var store = new CompatibleConnections(directory.Path, http);
        await store.SaveAndUse(null, GroqUrl, GroqModel, "synthetic", default);
        string id = store.Active!.Id;
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => store.Test(id, "https://other.test/chat/completions", GroqModel, "", default));
        Assert.AreEqual("api_key", await store.Test(id, GroqUrl, GroqModel, "", default));
        Assert.AreEqual("invalid_response", await store.Test(id, GroqUrl, GroqModel, "", default));
        await store.Disable(default);
        Assert.IsNull(store.Active);
        Assert.AreEqual(2, sends);
    }

    [TestMethod]
    public async Task CompatibleSelectionValidatesStructuredRepliesAndRejectsLateResults()
    {
        using var directory = new TemporaryProfile();
        string draft = "Please send the report by Friday.";
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        using var http = new HttpClient(new ResponsesHandler(async (_, token) =>
        {
            if (++calls == 3)
            {
                pending.SetResult(true);
                await release.Task.WaitAsync(token);
            }
            var content = JsonSerializer.Serialize(new { paragraphs = new[] { new { number = 1, text = draft } } });
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { choices = new[] { new { message = new { content } } } }) };
        }));
        var connection = new ChatGptConnection(directory.Path, http, TimeProvider.System);
        await connection.Compatible.SaveAndUse(null, GroqUrl, GroqModel, "synthetic", default);
        var id = connection.Compatible.Active!.Id;
        Task<WritingPreview> Preview() => connection.PreviewSelection(id, "Send the report by Friday.", 1, "en-US", [],
            new WritingRequest(RewriteStyle.Improve, null, "en-US", null, "") { Tone = TonePreset.Friendly },
            new(SensitiveData.None, default, () => true), default);
        Assert.AreEqual(draft, (await Preview()).WholeSelection);
        draft = "Please send the report after Friday.";
        Assert.AreEqual("details_changed", (await Preview()).Failure);
        draft = "Please send the report by Friday.";
        var late = Preview();
        await pending.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await connection.Compatible.Disable(default);
        release.SetResult(true);
        Assert.AreEqual("policy_changed", (await late).Failure);
    }

    [TestMethod]
    public async Task CompatibleRetryUsesOnlyTheSourceAndReturnsBothVersions()
    {
        using var directory = new TemporaryProfile();
        int calls = 0;
        using var http = new HttpClient(new ResponsesHandler(async (request, token) =>
        {
            calls++;
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var messages = body.RootElement.GetProperty("messages");
            Assert.AreEqual(2, messages.GetArrayLength());
            string instruction = messages[0].GetProperty("content").GetString()!;
            Assert.Contains("alternative second", instruction);
            Assert.Contains("Try a different sentence structure", instruction);
            string user = messages[1].GetProperty("content").GetString()!;
            using var input = JsonDocument.Parse(user);
            Assert.AreEqual(Launch, input.RootElement.GetProperty("paragraphs")[0].GetProperty("text").GetString());
            Assert.DoesNotContain(Direct, user);
            Assert.DoesNotContain(Reordered, user);
            var content = JsonSerializer.Serialize(new
            {
                paragraphs = new[] { new { number = 1, text = Direct } },
                alternative = new[] { new { number = 1, text = Reordered } }
            });
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { choices = new[] {
                new { finish_reason = "stop", message = new { content } } } }) };
        }));
        var connection = new ChatGptConnection(directory.Path, http, TimeProvider.System);
        await connection.Compatible.SaveAndUse(null, GroqUrl, GroqModel, "synthetic", default);
        var result = await connection.PreviewSelection(connection.Compatible.Active!.Id, Launch, 1, "en-US", [],
            new WritingRequest(RewriteStyle.Rephrase, null, "en-US", null, "") { Retry = true },
            new InferenceContentPolicy(SensitiveData.None, default, () => true), default);
        Assert.AreEqual(1, calls);
        Assert.AreEqual(GroqModel, result.Model);
        Assert.AreEqual(Direct, result.WholeSelection);
        Assert.AreEqual(Reordered, result.AlternateSelection);
    }

    [TestMethod]
    public async Task PopupModelUsesOnlyItsOwnKeyAndLeavesTheDefaultIntact()
    {
        using var directory = new TemporaryProfile();
        int sends = 0;
        using var http = new HttpClient(new ResponsesHandler(async (message, token) =>
        {
            sends++;
            Assert.AreEqual("other.test", message.RequestUri!.Host);
            Assert.AreEqual("second", message.Headers.Authorization!.Parameter);
            using var json = JsonDocument.Parse(await message.Content!.ReadAsStringAsync(token));
            Assert.AreEqual("alt/model", json.RootElement.GetProperty("model").GetString());
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { choices = new[] {
                new { message = new { content = "We were ready." } } } }) };
        }));
        var connection = new ChatGptConnection(directory.Path, http, TimeProvider.System);
        var store = connection.Compatible;
        await store.SaveAndUse(null, GroqUrl, GroqModel, "first", default);
        var primary = store.Active!;
        await store.AddModel(primary.Id, GroqUrl, "another/model", "", default);
        Assert.AreEqual(primary, store.Active);
        await store.SaveAndUse(null, "https://other.test/chat/completions", "alt/model", "second", default);
        var other = store.Active!;
        await store.SetDefault(primary.Id, null, null, default);
        var policy = new InferenceContentPolicy(SensitiveData.None, default, () => true) { PopupEndpoint = other };
        var input = Request("Proofread only.", "correct") with { Passage = "We was ready." };
        Assert.AreEqual("alt/model", (await connection.Preview(other.Id, input, policy, default)).Model);
        Assert.AreEqual(primary, store.Active);
        await store.Remove(other.Id, default);
        Assert.AreEqual("policy_changed", (await connection.Preview(other.Id, input, policy, default)).Failure);
        Assert.AreEqual(1, sends);
        await store.SetDefault(null, "account", "chosen-model", default);
        await store.Load(default);
        Assert.IsNull(store.Active);
        Assert.AreEqual("chosen-model", store.DefaultChatModel("account"));
        Assert.IsNull(store.DefaultChatModel("different-account"));
    }

    private sealed class TemporaryProfile : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("TypeOn-api-").FullName;
        public void Dispose() => Directory.Delete(Path, true);
    }
}
