using Microsoft.VisualStudio.TestTools.UnitTesting;
using WritingAssistant.Engine;

namespace WritingAssistant.Tests;

[TestClass]
public class DraftReviewTests
{
    private static Suggestion Word(int at) => new($"typo:{at}", "typo", "spelling", "local",
        at, at + 4, "alot", ["a lot"], "Use two words.");

    [TestMethod]
    public void BatchValidatesOriginalSnapshotAndRemapsOnlyUntouchedDismissals()
    {
        var draft = new DraftReview();
        const string text = "📝 alot alot alot";
        draft.Dismiss(Word(8));
        Assert.IsNull(draft.Apply(text, [Word(3), Word(12)]));
        Assert.IsNull(draft.Apply(text, [Word(3), Word(3)]));
        Assert.IsFalse(draft.Includes(Word(8), "all"));
        Assert.AreEqual("📝 a lot alot a lot", draft.Apply(text, [Word(13), Word(3)]));
        Assert.IsFalse(draft.Includes(Word(9), "spelling"));
        Assert.IsTrue(draft.Includes(Word(9) with { RuleId = "another" }, "all"));
        draft.Clear();
        Assert.IsTrue(draft.Includes(Word(9), "all"));
    }

    [TestMethod]
    public void BatchKeepsEachChoiceWhenNavigatingRestoringAndShiftingOffsets()
    {
        var draft = new DraftReview();
        var a = Word(0) with { Replacements = ["a lot", "many"] };
        var b = Word(5) with { Replacements = ["a lot", "plenty"] };
        var c = Word(10) with { Replacements = ["a lot", "often"] };
        draft.Choose(a, "many");
        draft.Choose(b, "plenty");
        draft.Choose(c, "often");
        draft.Dismiss(b);
        Assert.IsNull(draft.Apply("alot alot alot", [a, b]));
        draft.RestoreDismissed();
        Assert.IsFalse(draft.HasDismissals);
        Assert.AreEqual("many plenty alot", draft.Apply("alot alot alot", [b, a]));
        var shifted = c with { Start = 12, End = 16 };
        Assert.AreEqual(1, draft.SelectedIndex(shifted));
        Assert.AreEqual(0, draft.SelectedIndex(shifted with { Replacements = ["often", "a lot"] }));
        Assert.AreEqual("many plenty often", draft.Apply("many plenty alot", [shifted]));
        Assert.AreEqual(0, draft.SelectedIndex(shifted));
        draft.Choose(a, "many");
        draft.Clear();
        Assert.AreEqual(0, draft.SelectedIndex(a));
    }

    [TestMethod]
    public void UndoDismissalReturnsTheLatestRemainingOccurrenceAfterAnEdit()
    {
        var review = new DraftReview();
        var second = Word(8) with { Replacements = ["a lot", "many"] };
        var third = Word(13);
        review.Dismiss(third);
        review.Choose(second, "many");
        review.Dismiss(second);
        review.Dismiss(third);
        Assert.AreEqual(2, review.DismissalCount);
        Assert.AreEqual("😀 a lot alot alot", review.Apply("😀 alot alot alot", [Word(3)]));

        var moved = Word(9) with { Replacements = ["many", "a lot"] };
        var last = Word(14);
        Suggestion[] fresh = [moved, last];
        review.Reconcile(fresh);
        Assert.AreSame(moved, review.UndoDismissal(fresh));
        Assert.AreEqual("many", review.SelectedWording(moved));
        Assert.IsTrue(review.Includes(moved, "spelling"));
        Assert.IsFalse(review.Includes(last, "all"));
        Assert.AreSame(last, review.UndoDismissal(fresh));
        Assert.IsNull(review.UndoDismissal(fresh));
        Assert.IsFalse(review.HasDismissals);
    }

    [TestMethod]
    public void RecheckDropsChangedOrWithdrawnSuggestionsWithoutRevivingOldDecisions()
    {
        var review = new DraftReview();
        var first = Word(0) with { Replacements = ["a lot", "lots"] };
        var second = Word(5);
        var third = Word(10);
        review.Dismiss(first);
        review.Dismiss(second);
        review.Dismiss(third);
        var changed = first with { Replacements = ["lots"] };
        var differentSource = second with { Source = "organization" };
        review.Reconcile([changed, differentSource]);
        Assert.IsFalse(review.HasDismissals);
        Assert.IsTrue(review.Includes(changed, "all"));
        Assert.IsTrue(review.Includes(differentSource, "all"));
        review.Reconcile([first, second, third]);
        Assert.IsNull(review.UndoDismissal([first, second, third]));
        Assert.IsTrue(review.Includes(third, "all"));
    }

    [TestMethod]
    public void RestoringAllAfterUndoPreservesRemovalAndReorderedDefaultChoices()
    {
        var review = new DraftReview();
        var first = Word(0) with { Replacements = ["", "many"] };
        var second = Word(5);
        review.Dismiss(first);
        review.Dismiss(second);
        var reordered = first with { Replacements = ["many", ""] };
        review.Reconcile([reordered, second]);
        Assert.AreSame(second, review.UndoDismissal([reordered, second]));
        Assert.AreEqual(1, review.DismissalCount);
        review.RestoreDismissed();
        Assert.IsFalse(review.HasDismissals);
        Assert.AreEqual("", review.SelectedWording(reordered));
        Assert.AreEqual("!", review.Apply("alot!", [reordered]));
    }

    [TestMethod]
    public void DisplayLabelsNeverBecomeReplacementText()
    {
        var review = new DraftReview();
        var item = Word(0) with { Replacements = ["many", ""] };
        var choices = new[] { item }.Select(review.SelectedWording).ToArray();
        review.Choose(item, "");
        Assert.AreNotEqual(choices[0], review.SelectedWording(item));
        Assert.AreEqual("", review.SelectedWording(item));
        Assert.AreEqual("!", review.Apply("alot!", [item]));
    }

    [TestMethod]
    public void BatchRejectsPartialEmojiAndKeepsTheRestOfTheDraft()
    {
        var draft = new DraftReview();
        const string text = "🌱 alot";
        var partial = Word(0) with { Original = text[..1], End = 1 };
        Assert.IsNull(draft.Apply(text, [partial, Word(3)]));
        Assert.AreEqual("🌱 a lot", draft.Apply(text, [Word(3)]));
    }

    [TestMethod]
    public void InvalidOrUnchangedBatchKeepsChoicesAndDismissals()
    {
        var review = new DraftReview();
        var first = Word(0) with { Original = "a", End = 1, Replacements = ["x", "ab"] };
        var second = Word(1) with { Original = "b", End = 2, Replacements = [""] };
        var dismissed = Word(3);
        review.Choose(first, "ab");
        review.Dismiss(dismissed);
        Assert.IsNull(review.Apply("ab alot", [first, second]));
        foreach (var invalid in new[] { "\ud800", "\udc00", "a\0b", "\ud800x" })
            Assert.IsNull(review.Apply("ab alot", [first, second with { Replacements = [invalid] }]));
        Assert.AreEqual("ab", review.SelectedWording(first));
        Assert.IsFalse(review.Includes(dismissed, "all"));
        Assert.AreEqual("ab😀 alot", review.Apply("ab alot", [first, second with { Replacements = ["😀"] }]));
        Assert.IsFalse(review.Includes(Word(5), "all"));
    }

    [TestMethod]
    public void StyleFilterIncludesRewritesAndExcludesCorrectness()
    {
        var review = new DraftReview();
        foreach (string category in new[] { "clarity", "delivery", "vocabulary", "fluency" })
            Assert.IsTrue(review.Includes(Word(0) with { Category = category }, "style"));
        Assert.IsFalse(review.Includes(Word(0), "style"));
    }

    [TestMethod]
    public void NativeContextCheckPreservesOffsetsAndOrder()
    {
        using var engine = new CheckerClient();
        const string text = "📝 Please advice us. I dont agree.";
        var result = engine.Analyze(new(1, "test", "draft", 4, "en-US", text, 9));
        Assert.AreEqual("📝 Please advise us. I don't agree.", new DraftReview().Apply(text, result.Suggestions));
    }
}
