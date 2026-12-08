using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TypeOn.Guides;
using TypeOn.Preferences;
using WritingAssistant.Engine;

namespace WritingAssistant.Tests;

[TestClass]
public sealed class OrganizationGuideTests
{
    private static readonly Fixture Sample =
        PreferenceFiles.Read<Fixture>(Path.Combine(AppContext.BaseDirectory, "organization-guides.json"))!;

    [TestMethod]
    [DoNotParallelize]
    public async Task IsolatedOrganizationsPublishPreviewAndRollbackTheNextNativeCheck()
    {
        string directory = Directory.CreateTempSubdirectory("typeon-guide-tests-").FullName;
        using var http = new HttpClient();
        using var checker = new CheckerClient();
        try
        {
            await using var service = await Start(directory);
            var uri = new Uri(service.Urls.Single());
            var client = new GuideClient();
            var alpha = PreferenceAccount.Create(uri.AbsoluteUri, "alpha");
            var beta = PreferenceAccount.Create(uri.AbsoluteUri, "beta");
            var reader = PreferenceAccount.Create(uri.AbsoluteUri, "reader");
            async Task<OrganizationGuide?> Read(PreferenceAccount account) => await client.Read(account, Key(account.Id));
            async Task<AnalysisResult> Check(PreferenceAccount account) => CheckText(checker, Sample.Draft, await Read(account));

            Assert.IsNull(await Read(alpha));
            var preview = await Post(http, uri, "alpha", "preview", Sample.Alpha, HttpStatusCode.OK);
            Assert.AreEqual(1L, preview!.RootElement.GetProperty("version").GetInt64());
            preview.Dispose();
            Assert.IsNull(await Read(alpha));
            await SuccessfulPost("alpha", "publish", new GuidePublication(0, Sample.Alpha));
            await SuccessfulPost("beta", "publish", new GuidePublication(0, Sample.Beta));
            await RejectedPost("reader", "publish", new GuidePublication(1, Sample.Beta), HttpStatusCode.Forbidden);
            await RejectedPost("alpha", "publish", new GuidePublication(0, Sample.AlphaNext), HttpStatusCode.Conflict);
            await RejectedPost("alpha", "rollback", new GuideRollback(1, 444), HttpStatusCode.NotFound);
            using (var crossTenant = await Post(http, uri, "alpha", "publish", new GuidePublication(1, Sample.Beta),
                HttpStatusCode.Unauthorized, Key("beta"))) { }

            var alphaFirst = await Check(alpha);
            var betaFirst = await Check(beta);
            AssertGuide(alphaFirst, "northwind", "welcome kit", "aligned", 1);
            AssertGuide(betaFirst, "harbour", "starter pack", "discouraged", 1);
            Assert.AreEqual("northwind", (await Read(reader))?.Organization);
            Assert.IsNull((await client.Read(PreferenceAccount.Create(uri.AbsoluteUri, "unassigned"), Key("unassigned"))));
            Assert.IsTrue(alphaFirst.Suggestions.Any(item => item.Source == "organization" && item.Original == "color"));
            Assert.IsFalse(betaFirst.Suggestions.Any(item => item.Source == "organization" && item.Original == "color"));

            await SuccessfulPost("alpha", "publish", new GuidePublication(1, Sample.AlphaNext));
            AssertGuide(await Check(alpha), "northwind", "welcome folder", "aligned", 2);
            await SuccessfulPost("alpha", "rollback", new GuideRollback(2, 1));
            var restored = await Check(alpha);
            AssertGuide(restored, "northwind", "welcome kit", "aligned", 3);
            AssertGuide(await Check(beta), "harbour", "starter pack", "discouraged", 1);
            Assert.AreNotEqual(alphaFirst.Suggestions.First(item => item.Source == "organization").OccurrenceId,
                restored.Suggestions.First(item => item.Source == "organization").OccurrenceId);

            async Task SuccessfulPost<T>(string account, string action, T body)
            {
                using var result = await Post(http, uri, account, action, body, HttpStatusCode.OK);
            }
            async Task RejectedPost<T>(string account, string action, T body, HttpStatusCode status)
            {
                using var result = await Post(http, uri, account, action, body, status);
            }
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [TestMethod]
    public void BrandFeedbackCalibratesAgainstObservedToneAndHonorsThePreference()
    {
        using var checker = new CheckerClient();
        var alpha = new OrganizationGuide("northwind", "editing", 1, Sample.Alpha);
        var beta = new OrganizationGuide("harbour", "editing", 1, Sample.Beta);
        Assert.AreEqual("aligned", CheckText(checker, Sample.Draft, alpha).Guide?.BrandTone?.Outcome);
        Assert.AreEqual("discouraged", CheckText(checker, Sample.Draft, beta).Guide?.BrandTone?.Outcome);
        Assert.AreEqual("aligned", CheckText(checker, Sample.Appreciation, beta).Guide?.BrandTone?.Outcome);
        Assert.AreEqual("uncertain", CheckText(checker, Sample.Appreciation, alpha).Guide?.BrandTone?.Outcome);
        Assert.AreEqual("uncertain", CheckText(checker, Sample.Neutral, beta).Guide?.BrandTone?.Outcome);
        Assert.AreEqual("uncertain", CheckText(checker, "Send the report by Friday.", beta).Guide?.BrandTone?.Outcome);
        Assert.IsNull(CheckText(checker, Sample.Draft, beta, tone: false).Guide?.BrandTone);
        Assert.IsNull(CheckText(checker, "Bonjour. Nous sommes prêts pour la prochaine réunion.", beta, mode: "fr").Guide?.BrandTone);
    }

    [TestMethod]
    public void PrioritiesCaseBoundariesLocaleAndUtf16OffsetsUseThePublishedRules()
    {
        using var checker = new CheckerClient();
        var pack = Sample.Alpha with { Rules = [.. Sample.Alpha.Rules,
            new("mark", "Maya", "Maya Chen", "en", true, 80, "Use the full name.")] };
        var guide = new OrganizationGuide("northwind", "editing", 1, pack);
        const string text = "😀 Maya and maya saw the ONBOARDING PACKAGE, packages, and color.";
        var us = CheckText(checker, text, guide);
        var matches = us.Suggestions.Where(item => item.Source == "organization").ToArray();
        CollectionAssert.AreEqual(new[] { "Maya", "ONBOARDING PACKAGE", "color" }, matches.Select(item => item.Original).ToArray());
        Assert.AreEqual(3, matches[0].Start);
        foreach (var item in matches)
            Assert.AreEqual(item.Original, text[item.Start..item.End]);
        Assert.AreEqual("welcome kit", matches[1].Replacements.Single());
        var gb = checker.Analyze(Request(text) with { Locale = "en-GB", OrganizationGuide = guide });
        Assert.IsFalse(gb.Suggestions.Any(item => item.Source == "organization" && item.Original == "color"));
        var spellingConflict = pack with { Rules = [new("bespoke", "thier", "their own", "en", false, 100, "Use the team wording.")] };
        var conflict = checker.Analyze(Request("They brought thier gear.") with
        {
            OrganizationGuide = guide with { Pack = spellingConflict },
            Preferences = new(true, true, true, ["thier"]),
        });
        Assert.AreEqual("their own", conflict.Suggestions.Single(suggestion => suggestion.Original == "thier").Replacements.Single());
    }

    private static void AssertGuide(AnalysisResult result, string organization, string replacement, string tone, long version)
    {
        Assert.AreEqual(organization, result.Guide?.Organization);
        Assert.AreEqual(version, result.Guide?.Version);
        Assert.AreEqual(tone, result.Guide?.BrandTone?.Outcome);
        Assert.AreEqual(replacement, result.Suggestions.Single(item => item.Source == "organization" &&
            item.Original == "onboarding package").Replacements.Single());
        string other = organization == "northwind" ? "Harbour" : "Northwind";
        Assert.IsFalse(result.Suggestions.Any(item => item.Source == "organization" && item.Explanation.Contains(other)));
    }

    private static AnalysisResult CheckText(CheckerClient checker, string text, OrganizationGuide? guide, bool tone = true, string mode = "en")
        => checker.Analyze(Request(text) with { OrganizationGuide = guide, LanguageMode = mode, Preferences = new(true, true, true, [], tone) });

    private static AnalysisRequest Request(string text) => new(1, "fixture", "draft", 1, "en-US", text, 1, new(true, true, true, []), "en");

    private static string Key(string account) => account.PadRight(43, 's');

    private static async Task<WebApplication> Start(string directory)
    {
        string[] accounts = ["alpha", "beta", "reader", "unassigned"];
        var settings = new List<string>() { "--urls=http://127.0.0.1:0", "--DataDirectory=" + directory, "--Logging:LogLevel:Default=Warning" };
        foreach (string account in accounts)
            settings.Add("--AccountKeys:" + account + "=" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Key(account)))));
        foreach (var (account, organization, role) in new[] { ("alpha", "northwind", "publisher"), ("beta", "harbour", "publisher"), ("reader", "northwind", "reader") })
        {
            settings.Add($"--StyleGuides:Accounts:{account}:Organization={organization}");
            settings.Add($"--StyleGuides:Accounts:{account}:Group=editing");
            settings.Add($"--StyleGuides:Accounts:{account}:Role={role}");
        }
        var service = SyncService.Build([.. settings]);
        await service.StartAsync();
        return service;
    }

    private static async Task<JsonDocument?> Post<T>(HttpClient http, Uri uri, string account, string action, T payload,
        HttpStatusCode expected, string? key = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(uri, $"v1/style-guides/{account}/{action}"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key ?? Key(account));
        request.Content = JsonContent.Create(payload, options: PreferenceFiles.Json);
        using var response = await http.SendAsync(request);
        Assert.AreEqual(expected, response.StatusCode);
        Assert.AreEqual("no-store", response.Headers.CacheControl?.ToString());
        return expected == HttpStatusCode.OK ? JsonDocument.Parse(await response.Content.ReadAsStringAsync()) : null;
    }

    private sealed record Fixture(string Draft, string Appreciation, string Neutral, GuidePack Alpha, GuidePack AlphaNext, GuidePack Beta);
}
