using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TypeOn.Inference;
using TypeOn.Preferences;
using WritingAssistant.Engine;

namespace WritingAssistant.Tests;

public sealed partial class InferenceTests
{
    private sealed record LanguageCase(string Id, string Operation, string Source, string? Target,
        string Input, string Expected);

    private static readonly LanguageCase[] LanguageCases = File.ReadAllLines(
        Path.Combine(AppContext.BaseDirectory, "multilingual-writing.jsonl"))
        .Select(line => JsonSerializer.Deserialize<LanguageCase>(line, PreferenceFiles.Json)!).ToArray();

    [TestMethod]
    public async Task MultilingualRewriteLanguageFixturesPreserveProtectedDetails()
    {
        var cases = LanguageCases.Where(row => row.Operation == "rewrite").ToArray();
        CollectionAssert.AreEquivalent(new[] { "en", "de", "es", "fr", "it", "pt", "uk" },
            cases.Select(row => WritingLanguages.Base(row.Source)).ToArray());
        await VerifyLanguageCases(cases);
    }

    [TestMethod]
    public async Task TranslationLanguagePairFixturesExerciseEverySourceAndTargetOption()
    {
        var cases = LanguageCases.Where(row => row.Operation == "translate").ToArray();
        string[] locales = WritingLanguages.Translation.Select(row => row.Tag).ToArray();
        CollectionAssert.AreEquivalent(locales, cases.Select(row => row.Source).Distinct().ToArray());
        CollectionAssert.AreEquivalent(locales, cases.Select(row => row.Target!).Distinct().ToArray());
        // Each test account can hold at most 24 contexts, including recently revoked ones.
        foreach (var batch in cases.Chunk(40))
            await VerifyLanguageCases(batch);
    }

    [TestMethod]
    public async Task SelectionTranslationRoutesEveryExplicitSourceAndDestination()
    {
        var labels = WritingLanguages.Translation.Select(entry => entry.Label).ToArray();
        CollectionAssert.AllItemsAreUnique(labels);
        CollectionAssert.AreEqual(labels.Order(StringComparer.Ordinal).ToArray(), labels);
        Assert.IsTrue(WritingLanguages.RewriteSources.All(entry => WritingLanguages.CanRewrite(entry.Tag)));
        foreach (var row in LanguageCases.Where(row => row.Operation == "translate"))
        {
            var result = await SelectionWriting.Preview(row.Input, 1, "en-US", ["Atlas Pro", "Mira"],
                new(RewriteStyle.Improve, null, row.Source, row.Target, ""), (prompt, content, _, _) =>
                {
                    Assert.Contains($"{WritingLanguages.Label(row.Target!)} ({row.Target})", prompt);
                    using var payload = JsonDocument.Parse(content);
                    Assert.AreEqual(row.Source, payload.RootElement.GetProperty("paragraphs")[0].GetProperty("locale").GetString());
                    var response = JsonSerializer.Serialize(new { paragraphs = new[] { new { number = 1, text = row.Expected } } });
                    return Task.FromResult<(string?, string?)>((response, null));
                }, CancellationToken.None);
            Assert.AreEqual(row.Expected, result.WholeSelection, $"{row.Id} {result.Failure}");
        }
    }

    private static async Task VerifyLanguageCases(LanguageCase[] cases)
    {
        await using var fixture = await Fixture.Start((_, request) =>
        {
            var row = cases.Single(caseRow => caseRow.Operation == request.Operation && caseRow.Source == request.Locale &&
                caseRow.Target == request.TargetLocale && caseRow.Input == request.Passage);
            return Task.FromResult(Response(request, row.Expected.Replace("Atlas Pro", "Atlas Professional", StringComparison.Ordinal),
                row.Expected.Replace("17:00", "18:00", StringComparison.Ordinal), row.Expected));
        }, perMinute: 150, generationDaily: 150);
        var client = new MultilingualWriting(new InferenceClient());
        for (int i = 0; i < cases.Length; i++)
        {
            // Each account has a bounded number of recently revoked contexts.
            string account = i < 20 ? "writer" : "other";
            var row = cases[i];
            var preview = await client.Preview(fixture.Account(account), fixture.Key(account), row.Input, 17, "en-US",
                [], new(RewriteStyle.Improve, null, row.Source, row.Target, "Mira\nAtlas Pro\nUnrelated glossary text"),
                CancellationToken.None);
            Assert.IsNull(preview.Failure, row.Id);
            var paragraph = preview.Paragraphs.Single();
            Assert.IsNull(paragraph.Failure, $"{row.Id} · {paragraph.Failure}");
            CollectionAssert.AreEqual(new[] { row.Expected }, paragraph.Alternatives, row.Id);
            Assert.AreEqual(row.Expected, preview.WholeSelection, row.Id);
            var dispatch = fixture.Calls.Last().Request;
            Assert.AreEqual(row.Operation, dispatch.Operation, row.Id);
            Assert.AreEqual(row.Source, dispatch.Locale, row.Id);
            Assert.AreEqual(row.Target, dispatch.TargetLocale, row.Id);
            if (row.Target is { } destination)
                Assert.Contains($"{WritingLanguages.Label(destination)} ({destination})", dispatch.Instruction);
            Assert.Contains("Atlas Pro", dispatch.Instruction);
            Assert.DoesNotContain("Unrelated glossary text", dispatch.Instruction);
            Console.WriteLine($"{row.Id} · {dispatch.Operation} · {row.Source} → {row.Target ?? row.Source} · passed");
        }
        Assert.HasCount(cases.Length, fixture.Calls);
    }

    [TestMethod]
    public async Task SourceOverrideResolvesShortTextAndRejectsInvalidOrIdenticalPairsBeforeDispatch()
    {
        await using var fixture = await Fixture.Start((_, request) => Task.FromResult(Response(request, "Thank you.")));
        var client = new MultilingualWriting(new InferenceClient());
        var options = new WritingRequest(RewriteStyle.Improve, null, null, "en-US", "");
        Task<WritingPreview> Run(string text, WritingRequest request) =>
            client.Preview(fixture.Account("writer"), fixture.Key("writer"), text, 3, "en-US", [], request, CancellationToken.None);

        Assert.AreEqual("source_uncertain", (await Run("Merci.", options)).Paragraphs.Single().Failure);
        Assert.AreEqual("unsupported_language", (await Run("Merci.", options with { SourceLocale = "zz" })).Failure);
        Assert.AreEqual("same_language", (await Run("Merci.", options with { SourceLocale = "fr", TargetLocale = "fr" })).Paragraphs.Single().Failure);
        Assert.AreEqual("unsupported_rewrite_language", (await Run("この資料を確認してください。",
            options with { SourceLocale = "ja", TargetLocale = null })).Paragraphs.Single().Failure);
        Assert.IsEmpty(fixture.Calls);

        var result = await Run("Merci.", options with { SourceLocale = "fr" });
        Assert.AreEqual("Thank you.", result.WholeSelection);
        Assert.AreEqual("fr", fixture.Calls.Single().Request.Locale);
    }

    [TestMethod]
    public async Task AutomaticLanguageAndGlossaryChecksRejectWrongLanguageChangedLinksAndTermCounts()
    {
        const string original = "We will send 12 Atlas Pro guides to Mira by 17:00. See https://example.test/atlas";
        const string candidate = "Nous enverrons 12 guides Atlas Pro à Mira avant 17:00. Consultez https://example.test/atlas";
        await using var fixture = await Fixture.Start((_, request) => Task.FromResult(request.Instruction.StartsWith("Translate",
            StringComparison.Ordinal) ? Response(request,
                "We will send 12 Atlas Pro guides to Mira by 17:00. Please see https://example.test/atlas",
                candidate.Replace("/atlas", "/other", StringComparison.Ordinal), candidate + " Atlas Pro.") : Response(request, candidate)));
        var writer = new MultilingualWriting(new InferenceClient());
        var result = await writer.Preview(fixture.Account("writer"), fixture.Key("writer"), original, 4, "en-US",
            ["Atlas Pro"], new(RewriteStyle.Improve, null, null, "fr", "Mira"), CancellationToken.None);
        Assert.AreEqual("details_changed", result.Paragraphs.Single().Failure);
        Assert.IsNull(result.WholeSelection);
        var dispatch = fixture.Calls.Single().Request;
        Assert.AreEqual("en-US", dispatch.Locale);
        Assert.AreEqual("fr", dispatch.TargetLocale);
        Assert.Contains("Atlas Pro", dispatch.Instruction);
    }

    [TestMethod]
    public async Task LongSelectionsPreserveParagraphsAndListLabelsAndReportPartialFailure()
    {
        const string first = "We are ready. ";
        const string next = "We will send the notes. ";
        string paragraph = first + new string('x', 2750);
        string second = next + new string('y', 2550);
        string selection = $"  1. {paragraph}\r\n\r\n  • {second}  ";
        await using var fixture = await Fixture.Start((_, request) => Task.FromResult(Response(request,
            request.Passage.Replace(first, "Nous sommes prêts. ", StringComparison.Ordinal)
                .Replace(next, "Nous enverrons les notes. ", StringComparison.Ordinal))));
        var writer = new MultilingualWriting(new InferenceClient());
        var options = new WritingRequest(RewriteStyle.Improve, null, "en-US", "fr", "");
        Task<WritingPreview> Run(string text) => writer.Preview(fixture.Account("writer"), fixture.Key("writer"),
            text, 5, "en-US", [], options, CancellationToken.None);

        var full = await Run(selection);
        Assert.HasCount(2, full.Paragraphs);
        Assert.AreEqual($"  1. Nous sommes prêts. {new string('x', 2750)}\r\n\r\n  • Nous enverrons les notes. {new string('y', 2550)}  ",
            full.WholeSelection);
        CollectionAssert.AreEqual(new[] { paragraph, second }, fixture.Calls.Select(call => call.Request.Passage).ToArray());

        var partial = await Run(first + new string('x', MultilingualWriting.ParagraphLimit + 1) + "\n\n" + second);
        Assert.IsNull(partial.WholeSelection);
        Assert.AreEqual("paragraph_too_long", partial.Paragraphs[0].Failure);
        Assert.IsNull(partial.Paragraphs[1].Failure);
        Assert.HasCount(3, fixture.Calls);
        Assert.AreEqual("selection_too_long", (await Run(new string('q', MultilingualWriting.SelectionLimit + 1))).Failure);
        Assert.AreEqual("too_many_paragraphs", (await Run(string.Join('\n', Enumerable.Repeat(second[..40], 17)))).Failure);
        Assert.HasCount(3, fixture.Calls);

        string atLimit = first + new string('x', MultilingualWriting.ParagraphLimit - first.Length);
        Assert.IsNotNull((await Run("- " + atLimit)).WholeSelection);
        Assert.AreEqual(atLimit, fixture.Calls.Last().Request.Passage);
    }

    [TestMethod]
    public async Task TranslationCancellationStopsTheRemainingParagraphs()
    {
        var started = Signal();
        await using var fixture = await Fixture.Start(async (http, request) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, http.RequestAborted);
            return Response(request, "Nous sommes prêts.");
        });
        using var stop = new CancellationTokenSource();
        var run = new MultilingualWriting(new InferenceClient()).Preview(fixture.Account("writer"), fixture.Key("writer"),
            "We are ready.\n\nWe will send the notes.", 6, "en-US", [], new(RewriteStyle.Improve, null, "en-US", "fr", ""), stop.Token);
        await started.Task.WaitAsync(AwaitLimit);
        stop.Cancel();
        try { await run.WaitAsync(AwaitLimit); Assert.Fail("Expected cancellation."); }
        catch (OperationCanceledException) { }
        Assert.HasCount(1, fixture.Calls);
    }

    [TestMethod]
    public async Task LongSameLanguageRewriteReportsProviderFailureWithoutCombiningIncompleteOutput()
    {
        string first = "Mira a l’intention de préparer 12 dossiers. " + new string('x', 2300);
        string second = "Mira a l’intention de vérifier 15 dossiers. " + new string('y', 2200);
        string selection = first + "\n\n" + second;
        await using var fixture = await Fixture.Start((_, request) => Task.FromResult(request.Passage == first
            ? Response(request, first.Replace("a l’intention de", "prévoit de", StringComparison.Ordinal)) : Results.StatusCode(503)));
        var result = await new MultilingualWriting(new InferenceClient()).Preview(fixture.Account("writer"), fixture.Key("writer"),
            selection, 7, "en-US", [], new(RewriteStyle.Shorter, null, "fr", null, "Mira"), CancellationToken.None);

        Assert.HasCount(2, result.Paragraphs);
        Assert.IsNull(result.Paragraphs[0].Failure);
        Assert.Contains("Mira prévoit de préparer 12 dossiers.", result.Paragraphs[0].Alternatives.Single());
        Assert.AreEqual("provider_unavailable", result.Paragraphs[1].Failure);
        Assert.IsEmpty(result.Paragraphs[1].Alternatives);
        Assert.IsNull(result.WholeSelection);
        CollectionAssert.AreEqual(new[] { first, second }, fixture.Calls.Select(call => call.Request.Passage).ToArray());
        Assert.IsTrue(fixture.Calls.All(call => call.Request.Operation == "rewrite" && call.Request.Locale == "fr" &&
            call.Request.TargetLocale is null && call.Request.Instruction.Contains("Make it shorter", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task TranslationRetainsExactDatePriceAndLink()
    {
        const string source = "Mira will send the Atlas Pro guide on 2026-12-03. The price is $420.50. See https://example.test/atlas";
        const string french = "Mira enverra le guide Atlas Pro le 2026-12-03. Le prix est de $420.50. Consultez https://example.test/atlas";
        await using var fixture = await Fixture.Start((_, request) => Task.FromResult(Response(request,
            french.Replace("2026-12-03", "2026-12-04", StringComparison.Ordinal),
            french.Replace("$420.50", "$420.05", StringComparison.Ordinal), french)));
        var result = await new MultilingualWriting(new InferenceClient()).Preview(fixture.Account("writer"), fixture.Key("writer"),
            source, 8, "en-US", [], new(RewriteStyle.Improve, null, "en-US", "fr", "Mira\nAtlas Pro"), CancellationToken.None);
        Assert.AreEqual(french, result.WholeSelection);
        CollectionAssert.AreEqual(new[] { french }, result.Paragraphs.Single().Alternatives);
    }

    [TestMethod]
    public async Task TonePreviewRejectsChangedConditionsAndDeadlines()
    {
        const string source = "If Mira approves, send 12 invoices by 3 p.m. today!";
        const string rewrite = "If Mira approves, please send 12 invoices by 3 p.m. today.";
        await using var fixture = await Fixture.Start((_, request) => Task.FromResult(Response(request,
            "Please send 12 invoices by 3 p.m. today.",
            rewrite.Replace("by 3 p.m.", "after 3 p.m."), rewrite)));
        var result = await new MultilingualWriting(new InferenceClient()).Preview(fixture.Account("writer"), fixture.Key("writer"),
            source, 9, "en-US", [], new(RewriteStyle.Improve, null, "en-US", null, "") { Tone = TonePreset.Diplomatic },
            CancellationToken.None);

        Assert.AreEqual(rewrite, result.WholeSelection);
        CollectionAssert.AreEqual(new[] { rewrite }, result.Paragraphs.Single().Alternatives);
        StringAssert.Contains(fixture.Calls.Single().Request.Instruction, "Use tactful, respectful wording");
    }

    [TestMethod]
    public async Task RewriteUsesTheSavedEnglishDialectAndRegionalTranslationNeedsAnExplicitSource()
    {
        const string source = "We plan to send the file with the colour chart.";
        const string revised = "We intend to send the file with the colour chart.";
        await using var fixture = await Fixture.Start((_, request) => Task.FromResult(Response(request, revised)));
        var writer = new MultilingualWriting(new InferenceClient());
        var options = new WritingRequest(RewriteStyle.Rephrase, null, null, null, "");
        Task<WritingPreview> Run(WritingRequest request) => writer.Preview(fixture.Account("writer"), fixture.Key("writer"),
            source, 10, "en-AU", [], request, CancellationToken.None);

        Assert.AreEqual("source_region_required", (await Run(options with { TargetLocale = "en-GB" })).Paragraphs.Single().Failure);
        Assert.IsEmpty(fixture.Calls);
        Assert.AreEqual(revised, (await Run(options)).WholeSelection);
        Assert.AreEqual("en-AU", fixture.Calls.Single().Request.Locale);
    }

    private static IResult Response(InferenceRequest request, params string[] alternatives) =>
        Results.Ok(new InferencePreview(request.SchemaVersion, request.ContextId, request.RequestId, request.Revision, alternatives));
}
