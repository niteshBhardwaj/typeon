using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WritingAssistant.Engine;

namespace WritingAssistant.Tests;

public sealed partial class InferenceTests
{
    private const string Launch = "We need to make a decision about the launch date by Friday so we can let the team know.";
    private const string Direct = "We need to choose a launch date by Friday so we can update the team.";
    private const string Reordered = "To keep the team informed, we need to set a launch date by Friday.";

    private static async Task<WritingPreview> TwoVersions(string original, string[] first, string[] other,
        RewriteStyle style = RewriteStyle.Rephrase, bool retry = false)
    {
        int calls = 0;
        var response = JsonSerializer.Serialize(new
        {
            paragraphs = first.Select((text, i) => new { number = i + 1, text }),
            alternative = other.Select((text, i) => new { number = i + 1, text })
        });
        var result = await SelectionWriting.Preview(original, 1, "en-US", [],
            new WritingRequest(style, null, "en-US", null, "") { Retry = retry },
            (prompt, _, _, _) =>
            {
                calls++;
                Assert.AreEqual(style == RewriteStyle.Rephrase, prompt.Contains("alternative second"));
                Assert.AreEqual(retry, prompt.Contains("Try a different sentence structure"));
                return Task.FromResult<(string?, string?)>((response, null));
            }, CancellationToken.None);
        Assert.AreEqual(1, calls);
        return result;
    }

    [TestMethod]
    public async Task RephraseOffersTwoValidatedVersionsInOneRequest()
    {
        var result = await TwoVersions(Launch, [Direct], [Reordered], retry: true);
        Assert.IsNull(result.Failure);
        Assert.AreEqual(Direct, result.WholeSelection);
        Assert.AreEqual(Reordered, result.AlternateSelection);
    }

    [TestMethod]
    [DataRow(Direct)]
    [DataRow(Launch)]
    [DataRow("We must decide on the launch date by Monday and notify the team.")]
    public async Task RephraseOmitsDuplicateUnchangedOrUnsafeAlternative(string other)
    {
        var result = await TwoVersions(Launch, [Direct], [other]);
        Assert.AreEqual(Direct, result.WholeSelection);
        Assert.IsNull(result.AlternateSelection);
    }

    [TestMethod]
    public async Task RephraseCanRecoverWithOnlyTheSecondVersion()
    {
        var result = await TwoVersions(Launch, ["Send 40 charts by Thursday."], [Reordered]);
        Assert.AreEqual(Reordered, result.WholeSelection);
        Assert.IsNull(result.AlternateSelection);
    }

    [TestMethod]
    public async Task RephrasePreservesParagraphBoundariesWithoutCombiningVersions()
    {
        const string gap = "\r\n\r\n  ";
        var result = await TwoVersions(Launch + gap + Launch, [Direct, Reordered], [Reordered, Direct]);
        Assert.AreEqual(Direct + gap + Reordered, result.WholeSelection);
        Assert.AreEqual(Reordered + gap + Direct, result.AlternateSelection);
        var incomplete = await TwoVersions(Launch + gap + Launch, [Direct, Launch], [Reordered]);
        Assert.AreEqual(Direct + gap + Launch, incomplete.WholeSelection);
        Assert.IsNull(incomplete.AlternateSelection);
    }

    [TestMethod]
    public async Task UnpairedSurrogateInOneVersionCannotDiscardTheOther()
    {
        string valid = JsonSerializer.Serialize(new[] { new { number = 1, text = Direct } });
        const string broken = """[{"number":1,"text":"\uD800"}]""";
        foreach (var (first, other) in new[] { (valid, broken), (broken, valid) })
        {
            string response = $$"""{"paragraphs":{{first}},"alternative":{{other}}}""";
            var result = await SelectionWriting.Preview(Launch, 1, "en-US", [],
                new WritingRequest(RewriteStyle.Rephrase, null, "en-US", null, ""),
                (_, _, _, _) => Task.FromResult<(string?, string?)>((response, null)), CancellationToken.None);
            Assert.AreEqual(Direct, result.WholeSelection);
            Assert.IsNull(result.AlternateSelection);
        }
    }

    [TestMethod]
    public async Task ImproveRejectsUnexpectedAdditionalResults()
    {
        var result = await TwoVersions(Launch, [Direct], [Reordered], RewriteStyle.Improve);
        Assert.AreEqual("invalid_response", result.Failure);
        Assert.IsNull(result.WholeSelection);
        Assert.IsNull(result.AlternateSelection);
    }
}
