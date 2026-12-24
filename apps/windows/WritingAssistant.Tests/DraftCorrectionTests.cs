using Microsoft.VisualStudio.TestTools.UnitTesting;
using WritingAssistant.Engine;

namespace WritingAssistant.Tests;

[TestClass]
public sealed class DraftCorrectionTests
{
    [TestMethod]
    [DataRow("We was ready. Use teh the box at teh present time.", "We were ready. Use the box now.")]
    [DataRow("One two three", "One new two three!")]
    [DataRow("\U0001F600 Hello, hello again.", "\U0001F600 Hello again.")]
    [DataRow("A", "")]
    [DataRow("", "B")]
    public void TrackedEditsReconstructBothSides(string original, string corrected)
    {
        var spans = DraftCorrection.Track(original, corrected).ToArray();
        Assert.AreEqual(original, string.Concat(spans.Select(s => s.Removed + s.Common)));
        Assert.AreEqual(corrected, string.Concat(spans.Select(s => s.Added + s.Common)));
    }

    [TestMethod]
    public void ComparesRepeatedWordsInContextAndKeepsTheRestOfTheDraft()
    {
        const string original = "This is an test. The files is ready.";
        const string corrected = "This is a test. The files are ready.";
        var proposal = DraftCorrection.Create(8, original, [corrected], false).Single();

        Assert.AreEqual(original, string.Concat(proposal.Before.Select(span => span.Text)));
        Assert.AreEqual(corrected, string.Concat(proposal.After.Select(span => span.Text)));
        CollectionAssert.AreEqual(new[] { "an", "is" }, proposal.Before.Where(span => span.Changed).Select(span => span.Text).ToArray());
        CollectionAssert.AreEqual(new[] { "a", "are" }, proposal.After.Where(span => span.Changed).Select(span => span.Text).ToArray());
    }

    [TestMethod]
    public void KeepsMultilineTextAndWholeEmojiAndIgnoresLineEndingOnlyChanges()
    {
        const string original = "👩🏽‍💻 The files is ready.\r\nCafe\u0301 stays.\r\nKeep this line.";
        const string corrected = "👩🏼‍💻 The files are ready.\nCafe\u0301 stays.\nKeep this line.";
        var proposal = DraftCorrection.Create(7, original, [original.ReplaceLineEndings("\n"), corrected, corrected], false).Single();

        Assert.AreEqual(corrected.ReplaceLineEndings("\r\n"), proposal.Replacement);
        CollectionAssert.AreEqual(new[] { "👩🏽‍💻", "is" }, proposal.Before.Where(span => span.Changed).Select(span => span.Text).ToArray());
        CollectionAssert.AreEqual(new[] { "👩🏼‍💻", "are" }, proposal.After.Where(span => span.Changed).Select(span => span.Text).ToArray());
    }

    [TestMethod]
    public void PreviewSkipsBrokenAlternativesWithoutDiscardingValidUnicode()
    {
        var proposals = DraftCorrection.Create(1, "Hello", ["hi\0", "\ud800", "\udc00", "Hi 👋"], false);
        Assert.AreEqual("Hi 👋", proposals.Single().Replacement);
    }

    [TestMethod]
    public void RejectsStaleAndRedactedReplacementEvenIfRevisionOrDraftAloneMatches()
    {
        const string original = "The files is ready.";
        const string corrected = "The files are ready.";
        var preview = DraftCorrection.Create(5, original, [corrected], false).Single();
        var redacted = DraftCorrection.Create(5, original, [corrected], true).Single();

        Assert.IsTrue(preview.CanApply(5, original));
        Assert.IsFalse(preview.CanApply(6, original));
        Assert.IsFalse(preview.CanApply(5, original + " Changed."));
        Assert.IsTrue(redacted.Matches(5, original));
        Assert.IsFalse(redacted.CanApply(5, original));
    }

    [TestMethod]
    public void ShowsInsertionsDeletionsAndCompleteTextInTheBoundedComparison()
    {
        var insertion = DraftCorrection.Create(1, "We agreed.", ["We both agreed."], false).Single();
        var deletion = DraftCorrection.Create(1, "We both agreed.", ["We agreed."], false).Single();
        Assert.AreEqual("both ", insertion.After.Single(span => span.Changed).Text);
        Assert.AreEqual("both ", deletion.Before.Single(span => span.Changed).Text);

        const string start = "Start. ";
        const string end = " End.";
        string original = start + string.Concat(Enumerable.Repeat("cat, ", 620)) + end;
        string corrected = start + string.Concat(Enumerable.Repeat("dog! ", 620)) + end;
        var large = DraftCorrection.Create(2, original, [corrected], false).Single();
        Assert.AreEqual(start, large.Before[0].Text);
        Assert.IsFalse(large.Before[0].Changed);
        Assert.AreEqual(original, string.Concat(large.Before.Select(span => span.Text)));
        Assert.AreEqual(corrected, string.Concat(large.After.Select(span => span.Text)));
    }
}
