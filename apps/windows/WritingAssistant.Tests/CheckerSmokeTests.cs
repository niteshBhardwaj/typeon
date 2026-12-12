using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TypeOn.Preferences;
using WritingAssistant.Engine;

[assembly: Parallelize(Scope = ExecutionScope.MethodLevel)]

namespace WritingAssistant.Tests;

[TestClass]
public sealed class CheckerSmokeTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public void AppLocalRustDllRoundTripsTheSharedFixture()
    {
        string output = AppContext.BaseDirectory;
        string path = Path.Combine(output, "writing_engine.dll");
        nint library = NativeLibrary.Load(path);
        try
        {
            foreach (string name in new[] { "checker_abi_version", "checker_create", "checker_analyze", "checker_bytes_free", "checker_destroy" })
                Assert.AreNotEqual(nint.Zero, NativeLibrary.GetExport(library, name));

            Assert.AreEqual(Architecture.X64, RuntimeInformation.ProcessArchitecture);
            Assert.AreEqual(1u, CheckerClient.AbiVersion);

            var fixture = JsonSerializer.Deserialize<Fixture>(
                File.ReadAllBytes(Path.Combine(output, "agreement.json")), JsonSerializerOptions.Web)!;
            using var checker = new CheckerClient();
            AnalysisResult result = checker.Analyze(fixture.Request);

            Assert.AreEqual(1u, result.SchemaVersion);
            Assert.AreEqual(fixture.Request.EditorId, result.EditorId);
            Assert.AreEqual(fixture.Request.ParagraphId, result.ParagraphId);
            Assert.AreEqual(fixture.Request.Revision, result.Revision);
            Assert.AreEqual(fixture.Request.PreferencesVersion, result.PreferencesVersion);
            Suggestion item = result.Suggestions.Single();
            Expected expected = fixture.Expected;
            Assert.AreEqual(expected.RuleId, item.RuleId);
            Assert.AreEqual(expected.Start, item.Start);
            Assert.AreEqual(expected.End, item.End);
            Assert.AreEqual(expected.Original, item.Original);
            Assert.AreEqual(expected.Original, fixture.Request.Text[item.Start..item.End]);
            CollectionAssert.AreEqual(new[] { expected.Replacement }, item.Replacements);
            Assert.IsEmpty(checker.Analyze(fixture.Request with { Text = "I was ready." }).Suggestions);
            TestContext.WriteLine($"{path} (x64), ABI {CheckerClient.AbiVersion}: " +
                $"‘{fixture.Request.Text}’ → {item.Original} → {item.Replacements[0]} [{item.Start}, {item.End}).");
        }
        finally
        {
            NativeLibrary.Free(library);
        }
    }

    private sealed record Fixture(AnalysisRequest Request, Expected Expected);
    private sealed record Expected(string RuleId, int Start, int End, string Original, string Replacement);

    [TestMethod]
    public void ManagedReaderRejectsAmbiguousOrIncompleteResultsBeforeReview()
    {
        var request = new AnalysisRequest(1, "editor", "p", 1, "en-US", "We was. We was.", 1);
        var first = new Suggestion("first", "rule", "grammar", "local", 3, 6, "was", ["were"], "Agreement");
        var last = first with { OccurrenceId = "last", Start = 11, End = 14 };
        var result = new AnalysisResult(1, "editor", "p", 1, 1, [first, last]);
        AnalysisResult Read(AnalysisResult value) =>
            AnalysisResult.Read(request, JsonSerializer.SerializeToUtf8Bytes(value, JsonSerializerOptions.Web));
        Assert.HasCount(2, Read(result).Suggestions);
        foreach (var invalid in new[] {
            result with { Suggestions = [first, last with { OccurrenceId = "first" }] },
            result with { Suggestions = [first, first with { OccurrenceId = "other" }] },
            result with { Suggestions = [last, first] },
            result with { Suggestions = [first with { Category = null! }] },
            result with { Tones = [null!] },
            result with { Guide = new("team", "group", 1, null) },
        })
            Assert.ThrowsExactly<InvalidDataException>(() => Read(invalid));
    }

    [TestMethod]
    public void LocalEngineReturnsOrderedAlternativesAcrossCategories()
    {
        using var checker = new CheckerClient();
        const string text = "😀 Use teh other box. He have a spare,please ask him.";
        var request = new AnalysisRequest(1, "editor", "draft", 21, "en-US", text, 1);
        AnalysisResult result = checker.Analyze(request);

        CollectionAssert.AreEqual(new[] { "spelling", "grammar", "punctuation" },
            result.Suggestions.Select(item => item.Category).ToArray());
        Suggestion spelling = result.Suggestions[0];
        Assert.AreEqual("the", spelling.Replacements[0]);
        Assert.IsGreaterThan(1, spelling.Replacements.Length);
        foreach (Suggestion item in result.Suggestions)
            Assert.AreEqual(item.Original, text[item.Start..item.End]);
    }

    [TestMethod]
    public void DetectsMixedPassagesAndMaintainsUtf16OffsetsAcrossTheNativeInterface()
    {
        const string text = "😀 We was ready. Nous somme prêts. Ellos tambien llegarán. 資料をを確認します。我们应该再接再历。";
        using var checker = new CheckerClient();
        var request = new AnalysisRequest(1, "editor", "draft", 29, "en-GB", text, 7, LanguageMode: "auto");
        AnalysisResult result = checker.Analyze(request);
        Assert.AreEqual("mixed", result.Language);
        Assert.AreEqual(29UL, result.Revision);
        Assert.AreEqual(7UL, result.PreferencesVersion);
        CollectionAssert.AreEqual(new[] { "were", "sommes", "también", "を", "再接再厉" },
            result.Suggestions.Select(item => item.Replacements[0]).ToArray());
        foreach (Suggestion item in result.Suggestions)
            Assert.AreEqual(item.Original, text[item.Start..item.End]);
    }

    [TestMethod]
    public void LanguageOverrideChecksShortTextAndJapaneseClarityWaitsForThePeriod()
    {
        using var checker = new CheckerClient();
        var request = new AnalysisRequest(1, "editor", "draft", 30, "en-GB", "parmis", 8, LanguageMode: "auto");
        Assert.AreEqual("und", checker.Analyze(request).Language);
        var french = checker.Analyze(request with { LanguageMode = "fr" });
        Assert.AreEqual("fr", french.Language);
        Assert.AreEqual("parmi", french.Suggestions.Single().Replacements[0]);

        const string draft = "6月15日まで、葵さんは資料を確認することができます";
        var unfinished = checker.Analyze(request with { Text = draft });
        Assert.AreEqual("ja", unfinished.Language);
        Assert.IsEmpty(unfinished.Suggestions);
        var finished = checker.Analyze(request with { Text = draft + "。" });
        var item = finished.Suggestions.Single();
        Assert.AreEqual("clarity", item.Category);
        Assert.AreEqual("6月15日まで、葵さんは資料を確認できます。", item.Replacements[0]);
    }

    [TestMethod]
    [DataRow("de", "vieleicht", "vielleicht")]
    [DataRow("hi", "कृप्या", "कृपया")]
    [DataRow("ko", "됬습니다", "됐습니다")]
    [DataRow("nb", "alikevel", "allikevel")]
    [DataRow("uk", "будьласка", "будь ласка")]
    public void StoredLanguageOverrideUsesTheNativePack(string tag, string original, string replacement)
    {
        var preferences = PreferenceState.Empty().Set(Guid.NewGuid().ToString("N"), "language", tag).Read();
        string text = "😀 " + original;
        using var checker = new CheckerClient();
        var request = new AnalysisRequest(1, "editor", "draft", 31, preferences.Locale, text, 9,
            preferences.Options, preferences.LanguageMode);
        var result = checker.Analyze(request);
        Assert.AreEqual(tag, result.Language);
        var item = result.Suggestions.Single();
        Assert.AreEqual(3, item.Start);
        Assert.AreEqual(original, text[item.Start..item.End]);
        Assert.AreEqual(replacement, item.Replacements[0]);
    }
}
