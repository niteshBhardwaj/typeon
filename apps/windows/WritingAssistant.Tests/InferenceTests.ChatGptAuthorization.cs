using System.Buffers.Text;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TypeOn.Inference;
using TypeOn.Preferences;
using WritingAssistant.Engine;

namespace WritingAssistant.Tests;

public sealed partial class InferenceTests
{
    [TestMethod]
    public async Task ChatGptPlanChatAndCorrectionsUseBrowserConsentAndStopAfterSignOut()
    {
        var directory = Directory.CreateTempSubdirectory("typeon-chatgpt-");
        using var rsa = RSA.Create(2048);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var browser = new HttpClient();
        var clock = new TestClockForChatGpt();
        const string id = "oaiapp_fixture";
        const string initialToken = "fixture-access-token";
        const string refreshedToken = "fixture-rotated-access";
        const string initialRefresh = "fixture-refresh-token";
        const string rotatedRefresh = "fixture-rotated-refresh";
        const string scope = "openid profile email offline_access resource.invoke chatgpt.tokens.use.direct";
        const string passage = "Mira will deliver 30 units on Friday.";
        const string firstMessage = "Summarize this passage.";
        const string secondMessage = "Suggest an opening for a status report.";
        const string french = "Mira livrera 30 unités vendredi.";
        const string reworded = "Mira will deliver the 30 units on Friday.";
        const string secondParagraph = "Please confirm the delivery with Leo by Friday.";
        const string secondRewrite = "Confirm the delivery with Leo by Friday.";
        const string secondFrench = "Veuillez confirmer la livraison avec Leo d’ici vendredi.";
        const string customPrompt = "Use direct, everyday wording.\nKeep the existing level of formality.";
        const string editModel = "fixture-edit";
        const string proofreadingSource = "Mira have 30 units ready on Friday.";
        const string proofreadingResult = "Mira has 30 units ready on Friday.";
        string? nonce = null, pkce = null, redirect = null, host = null;
        int turns = 0, catalogRequests = 0, lunaRequests = 0, selectionRequests = 0, refreshes = 0, revocations = 0;
        int customSelectionRequests = 0;
        bool currentLunaListed = true, olderLunaListed = true;
        bool rejectLuna = false;
        string expectedSelectionModel = "gpt-6-luna";
        string? reportedSelectionModel = null;
        bool chatAccountIsCurrent = true;
        var parameters = rsa.ExportParameters(false);
        using var provider = new HttpClient(new ResponsesHandler(async (request, token) =>
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path == "/api/accounts/oauth/token")
            {
                var form = HttpUtility.ParseQueryString(await request.Content!.ReadAsStringAsync(token));
                Assert.AreEqual(id, form["client_id"]);
                Assert.AreEqual("https://api.openai.com/v1", form["resource"]);
                Assert.IsNull(form["client_secret"]);
                if (form["grant_type"] == "refresh_token")
                {
                    refreshes++;
                    Assert.AreEqual(initialRefresh, form["refresh_token"]);
                    return new(HttpStatusCode.OK) { Content = JsonContent.Create(new
                    {
                        access_token = refreshedToken, refresh_token = rotatedRefresh, token_type = "Bearer", expires_in = 3600,
                    }) };
                }
                Assert.AreEqual("authorization_code", form["grant_type"]);
                Assert.AreEqual("fixture-authorization-code", form["code"]);
                Assert.AreEqual(redirect, form["redirect_uri"]);
                Assert.AreEqual(pkce, Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"]!))));
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new
                {
                    access_token = initialToken, refresh_token = initialRefresh, token_type = "Bearer", expires_in = 90, scope,
                    id_token = IdentityToken(rsa, id, nonce!, clock.GetUtcNow().AddMinutes(5)),
                }) };
            }
            if (path == "/.well-known/jwks.json") return new(HttpStatusCode.OK) { Content = JsonContent.Create(new
            {
                keys = new[] { new { kid = "fixture", kty = "RSA", n = Base64Url.EncodeToString(parameters.Modulus!),
                    e = Base64Url.EncodeToString(parameters.Exponent!) } },
            }) };
            if (path == "/.well-known/openid-configuration") return new(HttpStatusCode.OK) { Content = JsonContent.Create(new
            { revocation_endpoint = "https://auth.openai.com/api/accounts/oauth/revoke" }) };
            if (path == "/api/accounts/oauth/revoke")
            {
                revocations++;
                var form = HttpUtility.ParseQueryString(await request.Content!.ReadAsStringAsync(token));
                Assert.AreEqual(rotatedRefresh, form["token"]);
                Assert.AreEqual(id, form["client_id"]);
                return new(HttpStatusCode.OK);
            }
            Assert.AreEqual("Bearer " + refreshedToken, request.Headers.Authorization!.ToString());
            if (path == "/v1/models")
            {
                catalogRequests++;
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new
                {
                    models = new[]
                    {
                        new { visibility = "list", slug = "fixture-model" },
                        new { visibility = "list", slug = "fixture-chat" },
                        new { visibility = "list", slug = editModel },
                        new { visibility = "list", slug = "fixture-translation" },
                        new { visibility = "hide", slug = "fixture-hidden" },
                        new { visibility = olderLunaListed ? "list" : "hide", slug = "gpt-5.6-luna" },
                        new { visibility = currentLunaListed ? "list" : "hide", slug = "gpt-6-luna" },
                    },
                }) };
            }
            Assert.AreEqual("/v1/responses", path);

            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var root = body.RootElement;
            Assert.IsFalse(root.GetProperty("store").GetBoolean());
            Assert.IsTrue(root.GetProperty("stream").GetBoolean());
            var messages = root.GetProperty("input");
            using var message = JsonDocument.Parse(messages[0].GetProperty("content").GetString()!);
            string? systemInstruction = root.GetProperty("instructions").GetString();
            if (systemInstruction?.StartsWith("Create a new draft", StringComparison.Ordinal) == true)
            {
                var submittedBrief = message.RootElement.GetProperty("instruction").GetString();
                StringAssert.EndsWith(submittedBrief!, DraftWriting.VideoStarters()[0].Seed);
                Assert.AreEqual("", message.RootElement.GetProperty("passage").GetString());
                return Response("completed", "output_text", DraftWriting.VideoExample, "At dawn,");
            }
            if (message.RootElement.TryGetProperty("paragraphs", out var paragraphs))
            {
                selectionRequests++;
                Assert.AreEqual(expectedSelectionModel, root.GetProperty("model").GetString());
                if (expectedSelectionModel == "gpt-6-luna")
                    Assert.AreEqual("none", root.GetProperty("reasoning").GetProperty("effort").GetString());
                else
                    Assert.IsFalse(root.TryGetProperty("reasoning", out _));
                Assert.AreEqual(2, paragraphs.GetArrayLength());
                Assert.AreEqual(1, paragraphs[0].GetProperty("number").GetInt32());
                Assert.AreEqual(2, paragraphs[1].GetProperty("number").GetInt32());
                Assert.AreEqual(passage, paragraphs[0].GetProperty("text").GetString());
                Assert.AreEqual(secondParagraph, paragraphs[1].GetProperty("text").GetString());
                Assert.AreEqual("en-US", paragraphs[1].GetProperty("locale").GetString());
                Assert.AreEqual("Leo", message.RootElement.GetProperty("termsToKeep")[0].GetString());
                if (message.RootElement.TryGetProperty("customInstruction", out var custom))
                {
                    customSelectionRequests++;
                    Assert.AreEqual(customPrompt, custom.GetString());
                    Assert.Contains("Revise each paragraph according to customInstruction", systemInstruction!);
                    Assert.Contains("Preserve who does what", systemInstruction!);
                }
                if (systemInstruction!.StartsWith("Rephrase", StringComparison.Ordinal))
                {
                    Assert.Contains("alternative second", systemInstruction);
                    return Response("completed", "output_text", JsonSerializer.Serialize(new
                    {
                        paragraphs = new[] { new { number = 1, text = reworded }, new { number = 2, text = secondRewrite } },
                        alternative = new[] { new { number = 1, text = passage }, new { number = 2, text = secondRewrite } }
                    }), """{"paragraphs":[{"number":1,"text":"Mira will""", reportedSelectionModel);
                }
                bool frenchSelection = systemInstruction.StartsWith("Translate", StringComparison.Ordinal);
                bool shortening = systemInstruction.StartsWith("Shorten", StringComparison.Ordinal);
                return Response("completed", "output_text", JsonSerializer.Serialize(new
                {
                    paragraphs = new[]
                    {
                        new { number = 1, text = frenchSelection ? french : shortening ? passage : reworded },
                        new { number = 2, text = frenchSelection ? secondFrench : secondRewrite },
                    },
                }), """{"paragraphs":[{"number":1,"text":"Mira liv""", reportedSelectionModel);
            }
            if (message.RootElement.TryGetProperty("passage", out var submitted) && submitted.GetString() == proofreadingSource)
            {
                Assert.AreEqual(editModel, root.GetProperty("model").GetString());
                Assert.StartsWith(ParagraphRewrite.ProofreadInstruction, systemInstruction!);
                Assert.IsFalse(root.TryGetProperty("reasoning", out _));
                return Response("completed", "output_text", proofreadingResult);
            }
            bool translating = message.RootElement.TryGetProperty("targetLocale", out var targetLocale);
            bool improving = systemInstruction == ImproveWriting.Instruction;
            string[] rewriteInstructions = [ParagraphRewrite.Instruction(RewriteStyle.Rephrase, null),
                ParagraphRewrite.Instruction(RewriteStyle.Shorter, null), SelectionTone.Instruction(TonePreset.Friendly)];
            bool rewriting = message.RootElement.TryGetProperty("instruction", out var instruction) &&
                rewriteInstructions.Any(prefix => instruction.GetString()!.StartsWith(prefix, StringComparison.Ordinal));
            if (translating || improving || rewriting)
            {
                lunaRequests++;
                Assert.AreEqual(passage, message.RootElement.GetProperty("passage").GetString());
                Assert.AreEqual(currentLunaListed ? "gpt-6-luna" : "gpt-5.6-luna", root.GetProperty("model").GetString());
                Assert.AreEqual("none", root.GetProperty("reasoning").GetProperty("effort").GetString());
                if (translating)
                {
                    Assert.AreEqual("fr", targetLocale.GetString());
                    if (rejectLuna) return new(HttpStatusCode.NotFound);
                    return Response("completed", "output_text", french);
                }
                return Response("completed", "output_text", improving
                    ? JsonSerializer.Serialize(new { rewrite = reworded, explanation = "Uses a direct sentence." })
                    : reworded);
            }
            turns++;
            Assert.AreEqual(turns == 3 ? "fixture-chat" : "fixture-model", root.GetProperty("model").GetString());
            Assert.IsFalse(root.TryGetProperty("reasoning", out _));
            if (turns == 1) return Response("completed", "output_text", "We were ready.");
            StringAssert.Contains(root.GetProperty("instructions").GetString()!, "Answer the user's message");
            Assert.IsFalse(root.TryGetProperty("previous_response_id", out _));
            Assert.AreEqual(1, messages.GetArrayLength());
            Assert.AreEqual("user", messages[0].GetProperty("role").GetString());
            Assert.AreEqual("en-US", message.RootElement.GetProperty("locale").GetString());
            Assert.AreEqual(turns == 2 ? firstMessage : secondMessage, message.RootElement.GetProperty("message").GetString());
            Assert.AreEqual(turns == 2 ? passage : "", message.RootElement.GetProperty("passage").GetString());
            Assert.AreEqual(3, message.RootElement.EnumerateObject().Count());
            if (turns == 4) chatAccountIsCurrent = false;
            return Response("completed", "output_text", turns == 2 ? "Mira is delivering 30 units on Friday." : "Here’s this week’s progress.");
        }));
        try
        {
            var app = new ChatGptConnection(directory.FullName, provider, clock);
            Task? browserFlow = null;
            Assert.IsTrue(await app.SignIn(null, uri => browserFlow = Authorize(uri), stop.Token));
            await browserFlow!;
            Assert.IsTrue(host!.StartsWith("urn:uuid:", StringComparison.Ordinal));
            var restarted = new ChatGptConnection(directory.FullName, provider, clock);
            var accounts = await restarted.Accounts(stop.Token);
            Assert.AreEqual(id, accounts.Active);
            Assert.IsTrue(accounts.Accounts.Single().CanUsePlan);
            var encrypted = await File.ReadAllBytesAsync(Path.Combine(directory.FullName, "profiles.dpapi"), stop.Token);
            Assert.IsFalse(Encoding.UTF8.GetString(encrypted).Contains(initialRefresh, StringComparison.Ordinal));

            clock.Now = clock.Now.AddMinutes(2);
            var request = Request("Proofread only.", "correct");
            var policy = new InferenceContentPolicy(SensitiveData.None, CancellationToken.None, () => true);
            var protectedText = await restarted.Preview(id, request with { Passage = "My address is mira@example.com." },
                policy with { Redact = SensitiveData.Email }, stop.Token);
            Assert.AreEqual("sensitive_passage", protectedText.Failure);
            var corrected = await restarted.Preview(id, request, policy, stop.Token);
            Assert.AreEqual("We were ready.", corrected.Preview?.Alternatives.Single());

            var video = DraftWriting.Request(DraftAction.Start, DraftContext.Video,
                DraftWriting.VideoStarters()[0].Seed, null, "Unrelated page contents", "en-US", 3, true, 4096)!;
            var fragments = new List<string>();
            var generated = await restarted.Preview(id, video, policy, stop.Token, onDelta: fragments.Add);
            CollectionAssert.AreEqual(new[] { "At dawn," }, fragments);
            Assert.AreEqual(DraftWriting.VideoExample, generated.Preview?.Alternatives.Single());
            bool allowed = true;
            var revoked = await restarted.Preview(id, video, policy with { IsCurrent = () => allowed },
                stop.Token, onDelta: _ => allowed = false);
            Assert.IsNull(revoked.Preview);
            Assert.AreEqual("policy_changed", revoked.Failure);

            int catalogBeforeWarmup = catalogRequests;
            await Task.WhenAll(restarted.PrepareLunaModel(id, stop.Token), restarted.PrepareLunaModel(id, stop.Token));
            Assert.AreEqual(catalogBeforeWarmup + 1, catalogRequests);
            Assert.AreEqual(0, selectionRequests);
            Assert.AreEqual(1, turns);

            string selection = $"\t- {passage}\r\n\r\n  2. {secondParagraph}\n";
            var selectionOptions = new WritingRequest(RewriteStyle.Improve, null, "en-US", null, "");
            var drafts = new List<string>();
            var selectedImprove = await restarted.PreviewSelection(id, selection, 1, "en-US", ["Leo"], selectionOptions,
                policy, stop.Token, drafts.Add);
            CollectionAssert.AreEqual(new[] { "\t- Mira liv" }, drafts);
            Assert.AreEqual($"\t- {reworded}\r\n\r\n  2. {secondRewrite}\n", selectedImprove.WholeSelection);
            Assert.AreEqual("gpt-6-luna", selectedImprove.Model);
            var selectedRephrase = await restarted.PreviewSelection(id, selection, 1, "en-US", ["Leo"],
                selectionOptions with { Style = RewriteStyle.Rephrase }, policy, stop.Token);
            Assert.AreEqual(selectedImprove.WholeSelection, selectedRephrase.WholeSelection);
            Assert.AreEqual($"\t- {passage}\r\n\r\n  2. {secondRewrite}\n", selectedRephrase.AlternateSelection);
            Assert.IsNull(selectedImprove.AlternateSelection);
            var selectedTranslation = await restarted.PreviewSelection(id, selection, 1, "en-US", ["Leo"],
                selectionOptions with { TargetLocale = "fr" }, policy, stop.Token);
            Assert.AreEqual($"\t- {french}\r\n\r\n  2. {secondFrench}\n", selectedTranslation.WholeSelection);
            var customOptions = selectionOptions with { Style = RewriteStyle.Custom, Instruction = customPrompt };
            drafts.Clear();
            var selectedCustom = await restarted.PreviewSelection(id, selection, 1, "en-US", ["Leo"], customOptions, policy, stop.Token, drafts.Add);
            CollectionAssert.AreEqual(new[] { "\t- Mira liv" }, drafts);
            Assert.AreEqual(selectedImprove.WholeSelection, selectedCustom.WholeSelection);
            Assert.AreEqual(1, customSelectionRequests);
            Assert.AreEqual(4, selectionRequests);
            foreach (var action in new[] { SelectionAction.Shorten, SelectionAction.Tone })
            {
                Assert.IsTrue(SelectionTabs.StreamsPreview(action));
                var options = action == SelectionAction.Shorten ? selectionOptions with { Style = RewriteStyle.Shorter }
                    : selectionOptions with { Tone = TonePreset.Friendly };
                int before = selectionRequests;
                drafts.Clear();
                var result = await restarted.PreviewSelection(id, selection, 1, "en-US", ["Leo"], options,
                    policy, stop.Token, drafts.Add);
                Assert.AreEqual(before + 1, selectionRequests);
                Assert.AreEqual("gpt-6-luna", result.Model);
                CollectionAssert.AreEqual(new[] { "\t- Mira liv" }, drafts);
                Assert.AreEqual($"\t- {(action == SelectionAction.Shorten ? passage : reworded)}\r\n\r\n  2. {secondRewrite}\n", result.WholeSelection);
            }
            Assert.AreEqual(catalogBeforeWarmup + 1, catalogRequests);
            var revokedSelection = await restarted.PreviewSelection(id, selection, 1, "en-US", ["Leo"], selectionOptions,
                policy with { IsCurrent = () => false }, stop.Token);
            Assert.AreEqual("policy_changed", revokedSelection.Failure);
            var protectedSelection = await restarted.PreviewSelection(id, selection + "\nContact mira@example.com.", 1, "en-US",
                [], selectionOptions, policy with { Redact = SensitiveData.Email }, stop.Token);
            Assert.AreEqual("sensitive_passage", protectedSelection.Failure);
            var protectedPrompt = await restarted.PreviewSelection(id, selection, 1, "en-US",
                [], customOptions with { Instruction = "Mention mira@example.com." }, policy with { Redact = SensitiveData.Email }, stop.Token);
            Assert.AreEqual("sensitive_passage", protectedPrompt.Failure);
            var emptyPrompt = await restarted.PreviewSelection(id, selection, 1, "en-US",
                [], customOptions with { Instruction = "" }, policy, stop.Token);
            Assert.AreEqual("invalid_request", emptyPrompt.Failure);
            Assert.AreEqual(6, selectionRequests);

            Task<InferenceAttempt> SendRewrite(InferenceRequest input, CancellationToken token) =>
                restarted.Preview(id, input, policy, token, preferLuna: true);
            var improved = await ImproveWriting.Preview(passage, 1, "en-US", [], SendRewrite, stop.Token);
            Assert.AreEqual(reworded, improved.Paragraphs.Single().Alternatives.Single());
            var rephrase = new WritingRequest(RewriteStyle.Rephrase, null, "en-US", null, "");
            var rephrased = await MultilingualWriting.Preview(passage, 1, "en-US", [], rephrase, SendRewrite, stop.Token);
            Assert.AreEqual(reworded, rephrased.WholeSelection);
            foreach (var options in new[] { rephrase with { Style = RewriteStyle.Shorter },
                rephrase with { Style = RewriteStyle.Improve, Tone = TonePreset.Friendly } })
            {
                var result = await MultilingualWriting.Preview(passage, 1, "en-US", [], options, SendRewrite, stop.Token);
                Assert.AreEqual("gpt-6-luna", result.Model);
                Assert.AreEqual(reworded, result.WholeSelection);
            }

            var translation = Request("Translate into French.", "translate") with { Passage = passage, TargetLocale = "fr" };
            var translated = await restarted.Preview(id, translation, policy, stop.Token);
            Assert.AreEqual(french, translated.Preview?.Alternatives.Single());
            Assert.AreEqual(catalogBeforeWarmup + 1, catalogRequests);
            clock.Now = clock.Now.AddMinutes(6);
            currentLunaListed = false;
            var fallback = await restarted.Preview(id, translation, policy, stop.Token);
            Assert.AreEqual(french, fallback.Preview?.Alternatives.Single());
            Assert.AreEqual(catalogBeforeWarmup + 2, catalogRequests);
            olderLunaListed = false;
            var unavailable = await restarted.Preview(id, translation, policy, stop.Token);
            Assert.AreEqual("chatgpt_luna_unavailable", unavailable.Failure);
            var unavailableRewrite = await MultilingualWriting.Preview(passage, 1, "en-US", [], rephrase, SendRewrite, stop.Token);
            Assert.AreEqual("chatgpt_luna_unavailable", unavailableRewrite.Paragraphs.Single().Failure);
            Assert.AreEqual(6, lunaRequests);

            currentLunaListed = true;
            await restarted.PrepareLunaModel(id, stop.Token);
            int catalogBeforeRejection = catalogRequests;
            rejectLuna = true;
            var rejected = await restarted.Preview(id, translation, policy, stop.Token);
            Assert.AreEqual("chatgpt_unavailable", rejected.Failure);
            Assert.AreEqual(catalogBeforeRejection, catalogRequests);
            rejectLuna = false;
            currentLunaListed = false;
            olderLunaListed = true;
            var recovered = await restarted.Preview(id, translation, policy, stop.Token);
            Assert.AreEqual(french, recovered.Preview?.Alternatives.Single());
            Assert.AreEqual(catalogBeforeRejection + 1, catalogRequests);

            CollectionAssert.AreEqual(new[] { "fixture-model", "fixture-chat", editModel, "fixture-translation", "gpt-5.6-luna" },
                await restarted.AvailableModels(id, stop.Token));
            expectedSelectionModel = editModel;
            var improveDefault = await restarted.PreviewSelection(id, selection, 1, "en-US", ["Leo"], selectionOptions,
                policy, stop.Token, preferredModel: editModel);
            Assert.AreEqual(selectedImprove.WholeSelection, improveDefault.WholeSelection);
            Assert.AreEqual(editModel, improveDefault.Model);

            var proofreadDefault = await MultilingualWriting.Preview(proofreadingSource, 1, "en-US", [],
                new(RewriteStyle.Proofread, null, "en-US", null, ""),
                (input, token) => restarted.Preview(id, input, policy, token, preferredModel: editModel), stop.Token);
            Assert.AreEqual(proofreadingResult, proofreadDefault.WholeSelection);
            Assert.AreEqual(editModel, proofreadDefault.Model);

            reportedSelectionModel = "fixture-edit-version";
            foreach (var options in new[]
            {
                selectionOptions with { Style = RewriteStyle.Rephrase },
                selectionOptions with { Tone = TonePreset.Friendly },
                selectionOptions with { Style = RewriteStyle.Shorter },
            })
            {
                int before = selectionRequests;
                var preview = await restarted.PreviewSelection(id, selection, 1, "en-US", ["Leo"], options,
                    policy, stop.Token, preferredModel: editModel);
                Assert.AreEqual(before + 1, selectionRequests);
                Assert.IsNotNull(preview.WholeSelection);
                Assert.AreEqual(reportedSelectionModel, preview.Model);
            }
            var customDefault = await restarted.PreviewSelection(id, selection, 1, "en-US", ["Leo"], customOptions,
                policy, stop.Token, preferredModel: editModel);
            Assert.AreEqual(selectedImprove.WholeSelection, customDefault.WholeSelection);
            Assert.AreEqual("fixture-edit-version", customDefault.Model);
            expectedSelectionModel = "fixture-translation";
            reportedSelectionModel = null;
            var translationDefault = await restarted.PreviewSelection(id, selection, 1, "en-US", ["Leo"],
                selectionOptions with { TargetLocale = "fr" }, policy, stop.Token, preferredModel: "fixture-translation");
            Assert.AreEqual(selectedTranslation.WholeSelection, translationDefault.WholeSelection);
            Assert.AreEqual("fixture-translation", translationDefault.Model);
            var modelUnavailable = await restarted.PreviewSelection(id, selection, 1, "en-US", ["Leo"], customOptions,
                policy, stop.Token, preferredModel: "fixture-hidden");
            Assert.AreEqual("chatgpt_model_unavailable", modelUnavailable.Failure);
            Assert.IsNull(modelUnavailable.Model);
            Assert.AreEqual(12, selectionRequests);

            var chat = new DesktopChat();
            chat.Attach(new("Fixture editor", passage, 27));
            var attached = await chat.Send((input, token) => restarted.Preview(id, input, policy, token), "en-US", firstMessage, stop.Token);
            Assert.AreEqual("Mira is delivering 30 units on Friday.", attached.Preview?.Alternatives.Single());
            Assert.AreEqual(27UL, attached.Preview?.Revision);
            chat.RemoveAttachment();
            var withheld = await chat.Send((input, token) => restarted.Preview(id, input,
                policy with { IsCurrent = () => false }, token), "en-US", secondMessage, stop.Token);
            Assert.AreEqual("policy_changed", withheld.Failure);
            var promptOnly = await chat.Send((input, token) => restarted.Preview(id, input, policy, token, preferredModel: "fixture-chat"),
                "en-US", secondMessage, stop.Token);
            Assert.AreEqual("Here’s this week’s progress.", promptOnly.Preview?.Alternatives.Single());
            Assert.AreEqual("fixture-chat", promptOnly.Model);

            var stale = await chat.Send((input, token) => restarted.Preview(id, input,
                policy with { IsCurrent = () => chatAccountIsCurrent }, token), "en-US", secondMessage, stop.Token);
            Assert.IsNull(stale.Preview);
            Assert.AreEqual("policy_changed", stale.Failure);

            Assert.AreEqual(1, refreshes);
            Assert.IsTrue(await restarted.SignOut(id, stop.Token));
            Assert.AreEqual(1, revocations);
            var disconnected = await chat.Send((input, token) => restarted.Preview(id, input, policy, token), "en-US", secondMessage, stop.Token);
            Assert.AreEqual("chatgpt_sign_in", disconnected.Failure);
            Assert.AreEqual(4, turns);
            Assert.IsFalse((await restarted.Accounts(stop.Token)).Accounts.Single().SignedIn);
        }
        finally { directory.Delete(recursive: true); }

        async Task Authorize(Uri uri)
        {
            Assert.AreEqual("https://auth.openai.com/api/accounts/authorize", uri.GetLeftPart(UriPartial.Path));
            var query = HttpUtility.ParseQueryString(uri.Query);
            Assert.AreEqual("dynamic_agent_client", query["client_id"]);
            Assert.AreEqual("S256", query["code_challenge_method"]);
            Assert.AreEqual(scope, query["scope"]);
            nonce = query["nonce"];
            pkce = query["code_challenge"];
            redirect = query["redirect_uri"];
            host = query["ext_agent_host_id"];
            StringAssert.StartsWith(redirect!, "http://127.0.0.1:");
            StringAssert.EndsWith(redirect!, "/auth/callback");
            using var unrelated = await browser.GetAsync(redirect + "?state=unrelated", stop.Token);
            Assert.AreEqual(HttpStatusCode.BadRequest, unrelated.StatusCode);
            using var callback = await browser.GetAsync(redirect + $"?state={query["state"]}&client_id={id}&code=fixture-authorization-code",
                stop.Token);
            Assert.AreEqual(HttpStatusCode.OK, callback.StatusCode);
        }
    }

    [TestMethod]
    public void ChatGptIdentityRejectsWrongNonceAudienceAndSignature()
    {
        using var rsa = RSA.Create(2048);
        using var other = RSA.Create(2048);
        var now = DateTimeOffset.UtcNow;
        var parameters = rsa.ExportParameters(false);
        using var jwks = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            keys = new[] { new { kid = "fixture", kty = "RSA", n = Base64Url.EncodeToString(parameters.Modulus!),
                e = Base64Url.EncodeToString(parameters.Exponent!) } },
        }));
        string token = IdentityToken(rsa, "oaiapp_fixture", "nonce", now.AddMinutes(1));
        Assert.AreEqual("fixture-user", ChatGptOAuth.ValidateIdentity(token, jwks.RootElement, "oaiapp_fixture", "nonce", now).Subject);
        Assert.ThrowsExactly<ChatGptException>(() => ChatGptOAuth.ValidateIdentity(token, jwks.RootElement, "oaiapp_fixture", "other", now));
        Assert.ThrowsExactly<ChatGptException>(() => ChatGptOAuth.ValidateIdentity(token, jwks.RootElement, "oaiapp_other", "nonce", now));
        Assert.ThrowsExactly<ChatGptException>(() => ChatGptOAuth.ValidateIdentity(token, jwks.RootElement, "oaiapp_fixture", "nonce", now.AddMinutes(2)));
        string unsignedByIssuer = IdentityToken(other, "oaiapp_fixture", "nonce", now.AddMinutes(1));
        Assert.ThrowsExactly<ChatGptException>(() => ChatGptOAuth.ValidateIdentity(unsignedByIssuer, jwks.RootElement, "oaiapp_fixture", "nonce", now));
    }

    private static string IdentityToken(RSA rsa, string clientId, string nonce, DateTimeOffset expiration)
    {
        string header = Base64Url.EncodeToString("{\"alg\":\"RS256\",\"kid\":\"fixture\"}"u8);
        string body = Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(new
        {
            iss = "https://auth.openai.com", aud = clientId, sub = "fixture-user", email = "fixture@example.com", nonce,
            exp = expiration.ToUnixTimeSeconds(),
        }));
        string signed = header + "." + body;
        return signed + "." + Base64Url.EncodeToString(rsa.SignData(Encoding.ASCII.GetBytes(signed), HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1));
    }

    private sealed class TestClockForChatGpt : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
