using Microsoft.VisualStudio.TestTools.UnitTesting;
using WritingAssistant.Engine;
using WritingAssistant.Focus;

namespace WritingAssistant.Tests;

[TestClass]
public sealed class DocumentReviewTests
{
    [TestMethod]
    public void ReviewsAcrossParagraphsAndKeepsRepeatedOccurrencesAtTheirDocumentOffsets()
    {
        const string document = "This is an test.\r\n\r\n😀 We was ready.\rKeep this sentence unchanged.\nWe was ready.";
        using var checker = new CheckerClient();
        var result = checker.Analyze(new(CheckerClient.SupportedSchemaVersion, "notepad", "document", 1, "en-US", document, 1));
        var review = DocumentReview.Locate(document, result.Suggestions);

        Assert.AreEqual(4, review.ParagraphCount);
        CollectionAssert.AreEqual(new[] { 1, 2, 4 }, review.Findings.Select(item => item.Paragraph).ToArray());
        CollectionAssert.AreEqual(new[] { document.IndexOf("an test", StringComparison.Ordinal),
            document.IndexOf("was", StringComparison.Ordinal), document.LastIndexOf("was", StringComparison.Ordinal) },
            review.Findings.Select(item => item.Suggestion.Start).ToArray());
        Assert.AreNotEqual(review.Findings[1].Suggestion.OccurrenceId, review.Findings[2].Suggestion.OccurrenceId);
    }

    [TestMethod]
    public void RejectsAStaleOrCrossParagraphSpanWhenMappingTheDocumentList()
    {
        const string document = "Original.\r\nNext line.";
        var valid = new Suggestion("id:11", "rule", "grammar", "local", 11, 15, "Next", ["Later"], "Example.");
        var crossParagraph = valid with { Start = 0, End = 15, Original = document[..15] };
        var stale = valid with { Original = "Else" };
        var review = DocumentReview.Locate(document, [crossParagraph, stale, valid]);

        Assert.AreEqual(2, review.ParagraphCount);
        Assert.AreEqual(new DocumentFinding(2, valid), review.Findings.Single());
    }

    [TestMethod]
    public void InvalidUnicodeCannotAppearInTheListOrReachTheDocumentPlan()
    {
        const string text = "😀 We was ready.";
        var valid = new Suggestion("id", "rule", "grammar", "local", 6, 9, "was", ["were"], "Example.");
        foreach (var invalid in new[] {
            valid with { Start = 0, End = 1, Original = text[..1] },
            valid with { Start = 1, End = 2, Original = text[1..2] },
            valid with { Replacements = ["\ud800"] },
            valid with { Replacements = ["were\0"] },
        })
        {
            Assert.IsEmpty(DocumentReview.Locate(text, [invalid]).Findings);
            Assert.IsNull(DocumentReview.PlanReplacement(text, [invalid]));
        }
        Assert.AreEqual("were", DocumentReview.PlanReplacement(text, [valid])?.Text);
    }

    [TestMethod]
    public void DismissalIdentifiesOneRepeatedOccurrenceInOneDocumentSnapshot()
    {
        const string text = "We was ready.\rWe was ready.";
        var field = new FieldIdentity(new HostWindow(1, 2), "notepad-test");
        var snapshot = new FocusedParagraph(field, 1, text);
        var dismissed = new DismissedOccurrences();

        dismissed.Add(snapshot, "grammar:17");
        var sameDocument = dismissed.Get(snapshot with { Revision = 2 });
        Assert.IsNotNull(sameDocument);
        Assert.Contains("grammar:17", sameDocument);
        Assert.DoesNotContain("grammar:3", sameDocument);
        Assert.IsNull(dismissed.Get(snapshot with { Text = text + " Edited." }));
    }

    [TestMethod]
    public void CategoryFiltersKeepRepeatedSuggestionsAtTheirOriginalOffsets()
    {
        const string document = "We was ready.\r\n\r\nWe will recieve the revised plans.\r\n\r\n" +
            "If you need help,ask at the desk.\r\n\r\nWe will recieve the revised plans tomorrow.";
        using var checker = new CheckerClient();
        var result = checker.Analyze(new(CheckerClient.SupportedSchemaVersion, "notepad", "document", 1, "en-US", document, 1));
        var review = DocumentReview.Locate(document, result.Suggestions);
        var all = review.Findings.Select(finding => finding.Suggestion).ToArray();

        CollectionAssert.AreEqual(new[] { "grammar", "spelling", "punctuation", "spelling" }, all.Select(item => item.Category).ToArray());
        CollectionAssert.AreEqual(new[] { all[1], all[3] }, DocumentReview.Filter(all, DocumentSuggestionFilter.Spelling));
        CollectionAssert.AreEqual(new[] { all[0] }, DocumentReview.Filter(all, DocumentSuggestionFilter.Grammar));
        CollectionAssert.AreEqual(new[] { all[2] }, DocumentReview.Filter(all, DocumentSuggestionFilter.Punctuation));
        Assert.AreEqual(document.LastIndexOf("recieve", StringComparison.Ordinal), all[3].Start);
        Assert.AreNotEqual(all[1].OccurrenceId, all[3].OccurrenceId);

        var remaining = all.Where(item => item.OccurrenceId != all[2].OccurrenceId).ToArray();
        Assert.IsEmpty(DocumentReview.Filter(remaining, DocumentSuggestionFilter.Punctuation));
        CollectionAssert.AreEqual(new[] { all[0], all[1], all[3] }, DocumentReview.Filter(remaining, DocumentSuggestionFilter.All));
        var style = all[0] with { Category = "clarity", OccurrenceId = "clarity:1" };
        CollectionAssert.AreEqual(new[] { style }, DocumentReview.Filter([style], DocumentSuggestionFilter.All));
        Assert.IsEmpty(DocumentReview.Filter([style], DocumentSuggestionFilter.Grammar));
    }

    [TestMethod]
    public void BatchPlanPreservesUnfilteredAndDismissedTextBetweenVisibleSuggestions()
    {
        const string draft = "We will recieve the plans.\r\n\r\n😀 We was ready.\r\n\r\nWe will recieve the parcel.\r\n\r\n" +
            "If you need help,ask at the desk.\r\n\r\nWe will recieve the letter.\r\nStay here.";
        using var checker = new CheckerClient();
        var result = checker.Analyze(new(CheckerClient.SupportedSchemaVersion, "notepad", "document", 1, "en-US", draft, 1));
        var findings = DocumentReview.Locate(draft, result.Suggestions).Findings;
        var remaining = findings.Where(finding => finding.Paragraph != 3 || finding.Suggestion.Category != "spelling")
            .Select(finding => finding.Suggestion).ToArray();
        var spelling = DocumentReview.Filter(remaining, DocumentSuggestionFilter.Spelling);
        Assert.HasCount(2, spelling);
        var plan = DocumentReview.PlanReplacement(draft, spelling.Reverse().ToArray()) ??
            throw new AssertFailedException("The two visible suggestions can be applied together.");
        Assert.AreEqual(draft.IndexOf("recieve", StringComparison.Ordinal), plan.Start);
        Assert.AreEqual(draft.LastIndexOf("recieve", StringComparison.Ordinal) + "recieve".Length, plan.End);
        Assert.AreEqual(draft[plan.Start..plan.End], plan.Original);
        Assert.AreEqual(draft.Replace("recieve the plans", "receive the plans").Replace("recieve the letter", "receive the letter"),
            draft[..plan.Start] + plan.Text + draft[plan.End..]);
    }

    [TestMethod]
    public void BatchPlanRefusesOverlapsAndInvalidRangesBeforeAnyEdit()
    {
        const string draft = "We was ready.";
        var agreement = new Suggestion("1", "agreement", "grammar", "local", 3, 6, "was", ["were"], "Example.");
        var overlap = agreement with { OccurrenceId = "2", Start = 0, Original = "We was", Replacements = ["We were"] };
        Assert.IsNull(DocumentReview.PlanReplacement(draft, [agreement, overlap]));
        Assert.IsNull(DocumentReview.PlanReplacement(draft, [agreement with { Original = "has" }]));
        Assert.IsNull(DocumentReview.PlanReplacement(draft, [agreement with { Replacements = ["were\0"] }]));
        Assert.IsNull(DocumentReview.PlanReplacement(draft, []));
        var remove = agreement with { Start = 0, End = 1, Original = "a", Replacements = [""] };
        var repeat = agreement with { Start = 1, End = 2, Original = "a", Replacements = ["aa"] };
        Assert.IsNull(DocumentReview.PlanReplacement("aa", [remove, repeat]));
    }

    [TestMethod]
    public void DismissingVisibleSpellingKeepsOtherCategoriesAndAnIdenticalSecondTab()
    {
        const string text = "We will recieve the letter.\r\n\r\nWe was ready.\r\n\r\nWe will recieve the parcel.";
        var draft = new FocusedParagraph(new(new(1, 2), "tab-a"), 1, text);
        using var checker = new CheckerClient();
        var result = checker.Analyze(new(CheckerClient.SupportedSchemaVersion, "notepad", "document", 1, "en-US", text, 1));
        var suggestions = DocumentReview.Locate(text, result.Suggestions).Findings.Select(finding => finding.Suggestion).ToArray();
        var spelling = DocumentReview.Filter(suggestions, DocumentSuggestionFilter.Spelling);
        Assert.HasCount(2, spelling);

        var dismissed = new DismissedOccurrences();
        dismissed.AddMany(draft, spelling.Select(item => item.OccurrenceId).ToArray());
        var hidden = dismissed.Get(draft with { Revision = 2 });
        Assert.IsNotNull(hidden);
        var remaining = suggestions.Where(item => !hidden.Contains(item.OccurrenceId)).ToArray();
        Assert.AreEqual("grammar", remaining.Single().Category);
        Assert.IsNull(dismissed.Get(draft with { Field = draft.Field with { RuntimeId = "tab-b" } }));
        Assert.IsNull(dismissed.Get(draft with { Text = text + " Keep writing." }));
    }

    [TestMethod]
    public void UndoingABatchLeavesAnEarlierBatchAndSingleDismissalInPlace()
    {
        var draft = new FocusedParagraph(new(new(1, 2), "tab-a"), 1, "Notepad fixture.");
        var dismissed = new DismissedOccurrences();
        dismissed.Add(draft, "spelling:3");
        dismissed.AddMany(draft, ["spelling:1", "spelling:5"], rememberBatch: true);
        dismissed.AddMany(draft, ["grammar:2", "punctuation:4"], rememberBatch: true);

        var reopened = draft with { Revision = 2 };
        CollectionAssert.AreEquivalent(new[] { "grammar:2", "punctuation:4" }, dismissed.LastBatch(reopened).ToArray());
        dismissed.RestoreLastBatch(reopened);
        Assert.IsEmpty(dismissed.LastBatch(reopened));
        dismissed.RestoreLastBatch(reopened);

        var remaining = dismissed.Get(draft);
        Assert.IsNotNull(remaining);
        CollectionAssert.AreEquivalent(new[] { "spelling:1", "spelling:3", "spelling:5" }, remaining.ToArray());
    }

    [TestMethod]
    public void RestorationFromAnOldSnapshotCannotChangeNewerOrOtherTabDismissals()
    {
        var old = new FocusedParagraph(new(new(1, 2), "tab-a"), 1, "Notepad fixture.");
        var updated = old with { Revision = 2, Text = old.Text + " Edited." };
        var other = old with { Field = old.Field with { RuntimeId = "tab-b" } };
        var dismissed = new DismissedOccurrences();
        dismissed.AddMany(updated, ["grammar:2", "punctuation:4"], rememberBatch: true);
        dismissed.AddMany(other, ["grammar:2"], rememberBatch: true);

        dismissed.RestoreLastBatch(old);

        var updatedDismissals = dismissed.Get(updated);
        var otherDismissals = dismissed.Get(other);
        Assert.IsNotNull(updatedDismissals);
        Assert.IsNotNull(otherDismissals);
        Assert.HasCount(2, updatedDismissals);
        Assert.HasCount(1, otherDismissals);
    }

    [TestMethod]
    public void ReopenedIdenticalTabsKeepIndividualBatchesUntilTheirOwnUndoOrTextChange()
    {
        var draft = new FocusedParagraph(new(new(1, 2), "tab-a"), 1, "Identical Notepad fixtures.");
        var other = draft with { Field = draft.Field with { RuntimeId = "tab-b" } };
        var dismissed = new DismissedOccurrences();
        dismissed.AddMany(draft, ["grammar:2", "punctuation:4"], rememberBatch: true);
        dismissed.AddMany(other, ["spelling:1", "spelling:3"], rememberBatch: true);

        dismissed.RestoreLastBatch(draft with { Revision = 10 });

        Assert.IsNull(dismissed.Get(draft));
        CollectionAssert.AreEquivalent(new[] { "spelling:1", "spelling:3" }, dismissed.LastBatch(other with { Revision = 11 }).ToArray());
        Assert.IsEmpty(dismissed.LastBatch(other with { Text = other.Text + " Edited." }));
        Assert.IsNull(dismissed.Get(other));
    }
}
