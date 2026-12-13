using System.Drawing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TypeOn.Preferences;
using WritingAssistant.Badge;
using WritingAssistant.Engine;
using WritingAssistant.Focus;

namespace WritingAssistant.Tests;

[TestClass]
public sealed class ExternalWritingTests
{
    private static readonly WritingPreferences English = new("en-US", new(true, true, true, []), "en");
    private static FocusedParagraph Composer(string text) => new(new(new(11, 23), "composer"), 5, text)
        { UsesComposerPaste = true };

    [TestMethod]
    [DataRow(SelectionAction.Improve, "We were ready. Use the box to go.")]
    [DataRow(SelectionAction.Proofread, "We were ready. Use the box in order to go.")]
    [DataRow(SelectionAction.Shorten, "We was ready. Use teh box to go.")]
    public void LocalPreviewRespectsTheRequestedOperation(SelectionAction action, string expected)
    {
        const string text = "We was ready. Use teh box in order to go.";
        var result = LocalWriting.Preview(text, 5, English, action);
        Assert.AreEqual(expected, result.WholeSelection);
        Assert.AreEqual(text, result.Paragraphs.Single().Original);
        Assert.AreEqual("Local Rust engine", result.Model);
    }

    [TestMethod]
    public void LocalPreviewPreservesLineBreaksAndUnicode()
    {
        const string text = "😀 We was ready.\r\n\r\nUse teh box in order to go.";
        Assert.AreEqual("😀 We were ready.\r\n\r\nUse the box to go.",
            LocalWriting.Preview(text, 7, English, SelectionAction.Improve).WholeSelection);
    }

    [TestMethod]
    public void LocalPreviewDoesNotInventRewritesOrTruncate()
    {
        var clean = LocalWriting.Preview("We were ready.", 3, English, SelectionAction.Improve);
        Assert.IsNull(clean.WholeSelection);
        Assert.AreEqual("no_improvement", clean.Paragraphs.Single().Failure);
        Assert.AreEqual("invalid_request", LocalWriting.Preview("We was ready.", 3, English, SelectionAction.Translate).Failure);
        Assert.AreEqual("local_passage_too_long", LocalWriting.Preview(new string('a', LocalWriting.PassageLimit + 1),
            3, English, SelectionAction.Improve).Failure);
        Assert.AreEqual("invalid_request", LocalWriting.Preview("teh\0box", 3, English, SelectionAction.Improve).Failure);
        Assert.AreEqual("invalid_request", LocalWriting.Preview("teh\ud800", 3, English, SelectionAction.Improve).Failure);
    }

    [TestMethod]
    public void LocalPreviewUsesTheEnabledChecksAndPersonalDictionary()
    {
        const string text = "We was ready. Use teh box.";
        var disabled = English with { Options = English.Options with { Spelling = false } };
        var custom = English with { Options = English.Options with { PersonalWords = ["teh"] } };
        foreach (var preferences in new[] { disabled, custom })
            Assert.AreEqual("We were ready. Use teh box.",
                LocalWriting.Preview(text, 4, preferences, SelectionAction.Proofread).WholeSelection);
    }

    [TestMethod]
    public void NativeParagraphOffsetsCannotEditAnotherLineOrATruncatedPrefix()
    {
        const string draft = "We was ready.\r\nWe was ready.\r\nEnd.";
        var snapshot = new FocusedParagraph(new(new(11, 23), "native"), 3, "We was ready.") { NativeParagraphStart = 15 };
        Assert.IsTrue(NativeEditHost.ParagraphMatches(snapshot, draft, (19, 19)));
        Assert.IsTrue(NativeEditHost.ParagraphMatches(snapshot with { Text = snapshot.Text + "\r\n" }, draft, (19, 19)));
        Assert.IsFalse(NativeEditHost.ParagraphMatches(snapshot, draft, (4, 4)));
        Assert.IsFalse(NativeEditHost.ParagraphMatches(snapshot, draft, (19, 21)));
        Assert.IsFalse(NativeEditHost.ParagraphMatches(snapshot, draft, (29, 29)));
        Assert.IsFalse(NativeEditHost.ParagraphMatches(snapshot with { Text = "We was" }, draft, (19, 19)));
        Assert.IsFalse(NativeEditHost.ParagraphMatches(snapshot, draft.Replace("ready", "happy"), (19, 19)));
        Assert.IsTrue(NativeEditHost.ParagraphMatches(snapshot, draft + new string('x', 4096), (19, 19)));
        Assert.IsFalse(NativeEditHost.ParagraphMatches(snapshot, draft + new string('x', NativeEditHost.MaxDocumentLength), (19, 19)));
    }

    [TestMethod]
    public void AComposerCaretSelectsOnlyItsParagraphAndPreservesPadding()
    {
        var draft = Composer("Earlier.\r\n  We was ready.  ");
        var caret = (draft.Text.Length, draft.Text.Length);
        var source = RewriteSelection.ForComposerRange(draft, caret);
        Assert.IsNotNull(source);
        Assert.IsFalse(source.IsSelection);
        Assert.AreEqual("We was ready.", source.Passage);
        Assert.AreEqual(caret, source.EditorSelection);
        Assert.AreEqual("Earlier.\r\n  ", draft.Text[..source.Start]);
        Assert.AreEqual("  ", draft.Text[source.End..]);
        Assert.IsTrue(source.Replacement("We were ready.").Snapshot.UsesComposerPaste);
    }

    [TestMethod]
    public void ExplicitMultilineSelectionRetainsItsOriginalOffsets()
    {
        var draft = Composer("😀 Hello.\r\nWe was ready.\nTail");
        var source = RewriteSelection.ForComposerRange(draft, (2, draft.Text.IndexOf("Tail", StringComparison.Ordinal)));
        Assert.IsNotNull(source);
        Assert.IsTrue(source.IsSelection && source.CanApply);
        Assert.AreEqual("Hello.\r\nWe was ready.", source.Passage);
        Assert.AreEqual(2, source.EditorSelection?.Start);
        Assert.AreEqual(draft.Text.Length - 4, source.EditorSelection?.End);
    }

    [TestMethod]
    public void ComposerRejectsAmbiguousOrUnwritableOffsets()
    {
        var draft = Composer("😀\r\nWe");
        foreach (var range in new[] { (-1, 2), (1, 2), (3, 6), (0, 3), (5, 4), (0, 7) })
            Assert.IsNull(RewriteSelection.ForComposerRange(draft, range));
        Assert.IsNull(RewriteSelection.ForComposerRange(draft with { CopyOnly = true }, (0, 2)));
        Assert.IsNull(RewriteSelection.ForComposerRange(draft with { UsesComposerPaste = false }, (0, 2)));
        Assert.IsNull(RewriteSelection.ForComposerRange(Composer(new string('x', NativeEditHost.MaxDocumentLength + 1)), (0, 2)));
        Assert.IsTrue(ComposerEdit.IsHost("T3 Code (Beta)"));
        Assert.IsTrue(ComposerEdit.IsHost("T3 Code"));
        Assert.IsFalse(ComposerEdit.IsHost("T3 Code Helper"));
        Assert.IsFalse(ComposerEdit.IsHost("chrome"));
    }

    [TestMethod]
    public void LongLocalPreviewPreservesUnchangedParagraphs()
    {
        string middle = string.Concat(Enumerable.Repeat("😀 We were ready.\r\n", 300));
        string input = "We was ready.\n" + middle + "Use teh box in order to go.";
        var preview = LocalWriting.Preview(input, 7, English, SelectionAction.Improve);
        Assert.AreEqual("We were ready.\n" + middle + "Use the box to go.", preview.WholeSelection);
    }

    [TestMethod]
    public void LongComposerRebasesGeometryAndCaretButKeepsOriginalSelectionForReview()
    {
        string prefix = string.Concat(Enumerable.Repeat("😀 A line.\r\n", 460));
        const string line = "We was ready.";
        string draft = prefix + line + "\r\nNext line.";
        int offset = prefix.Length;
        var excerpt = ComposerExcerpt.Around(draft, (offset + 4, offset + 4));
        Assert.IsNotNull(excerpt);
        Assert.AreEqual(line, excerpt.Text);
        var snapshot = Composer(excerpt.Text) with { Excerpt = excerpt };
        var span = new UnderlineSpan(3, 6, "was", "grammar");
        Rectangle bounds = new(50, 90, 35, 16);
        var source = excerpt.Bind(new(() => draft, (text, spans) =>
        {
            Assert.AreEqual(draft, text);
            Assert.AreEqual(span with { Start = offset + 3, End = offset + 6 }, spans.Single());
            return [new(spans[0], bounds)];
        }, LocateCaret: text => text == draft ? offset + 4 : null));
        Assert.AreEqual(4, source.LocateCaret!(line));
        Assert.AreEqual(new UnderlineRectangle(span, bounds), source.Measure!(line, [span]).Single());
        var caret = RewriteSelection.ForComposerRange(snapshot, (offset + 4, offset + 4));
        Assert.IsNotNull(caret);
        Assert.AreEqual(line, caret.Passage);
        Assert.AreEqual(offset, caret.Start);
        Assert.AreEqual(line, caret.FocusText);
        var selection = RewriteSelection.ForComposerRange(snapshot, (offset, draft.Length));
        Assert.IsNotNull(selection);
        Assert.AreEqual(line + "\r\nNext line.", selection.Passage);
        Assert.AreEqual(draft, selection.Replacement("We were ready.").Snapshot.Text);
        Assert.AreEqual((offset, draft.Length), selection.EditorSelection);
        Assert.IsFalse(selection.IsMultiline);
    }

    [TestMethod]
    public void LongComposerBoundsRespectWordsAndUtf16()
    {
        string draft = string.Concat(Enumerable.Repeat("😀 An ordinary sentence. ", 320)) + "Use teh box.";
        foreach (int point in new[] { 0, draft.IndexOf("ordinary", 4700, StringComparison.Ordinal), draft.Length })
        {
            var excerpt = ComposerExcerpt.Around(draft, (point, point));
            Assert.IsNotNull(excerpt);
            int end = excerpt.Start + excerpt.Text.Length;
            Assert.IsTrue(excerpt.Text.Length <= 4096 && excerpt.Start <= point && point <= end);
            Assert.IsTrue(excerpt.Start == 0 || char.IsWhiteSpace(draft[excerpt.Start - 1]));
            Assert.IsTrue(end == draft.Length || char.IsWhiteSpace(draft[end]));
            Assert.AreEqual(draft[excerpt.Start..end], excerpt.Text);
        }
        Assert.IsNull(ComposerExcerpt.Around(draft, (1, 1)));
        Assert.IsNull(ComposerExcerpt.Around(draft, (0, draft.Length + 1)));
        Assert.IsNull(ComposerExcerpt.Around(draft, (9, 7)));
        Assert.IsNull(ComposerExcerpt.Around(new string('x', NativeEditHost.MaxDocumentLength + 1), (0, 1)));
        Assert.AreEqual("", ComposerExcerpt.Around(new string('x', 5000), (4500, 4500))!.Text);
    }

    [TestMethod]
    public async Task RevokedOrBlockedPreviewsCannotPaste()
    {
        var draft = Composer("teh");
        var edit = new ReviewEdit(draft, 0, 3, "teh", "the");
        Assert.AreEqual(EditOutcome.Stale, await edit.ApplyFromReviewAsync(() => false));
        edit.Revoke();
        Assert.AreEqual(EditOutcome.Unavailable, await edit.ApplyFromReviewAsync());
    }

    [TestMethod]
    public void HoverCoversVisibleLettersAndRejectsAmbiguousHits()
    {
        var span = new UnderlineSpan(0, 3, "teh", "spelling");
        Rectangle viewport = new(10, 8, 180, 45);
        var geometry = new UnderlineGeometry(Composer("teh").Field, 1, viewport, [new(span, new(3, 5, 32, 22))]);
        var marks = UnderlineLayout.Clip(geometry.TextRects, viewport, viewport, [viewport]);
        var hover = UnderlineLayout.HoverAreas(marks, geometry);
        Assert.AreEqual(span, UnderlineLayout.Hit(hover, new(15, 14))?.Span);
        Assert.IsNull(UnderlineLayout.Hit(hover, new(9, 14)));
        Assert.IsNull(UnderlineLayout.Hit(hover, new(15, 7)));
        Assert.IsNull(UnderlineLayout.Hit([.. hover, new(new(4, 7, "was"), new(14, 10, 20, 10))], new(15, 14)));
    }
}
