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
    private sealed class EditorClock : TimeProvider
    {
        public long Milliseconds;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Milliseconds;
    }

    [TestMethod]
    public void ExistingBrowserSelectionDoesNotNeedAnEditorRangeWriter()
    {
        var span = (3, 13);
        int preparations = 0;
        bool Check((int, int)? actual, Func<bool> active) =>
            ComposerEdit.ConfirmRange(span, span, active, () => actual,
                () => { preparations++; return null; }, _ => Assert.Fail());
        Assert.IsTrue(Check(span, () => true));
        Assert.IsFalse(Check((4, 14), () => true));
        Assert.IsFalse(Check(null, () => true));
        int calls = 0;
        Assert.IsFalse(Check(span, () => ++calls == 1));
        Assert.AreEqual(0, preparations);
    }

    [TestMethod]
    public void SlowAutomationReadsStopPollingWithoutResending()
    {
        var clock = new EditorClock();
        int reads = 0, selections = 0, sends = 0;
        bool confirmed = ComposerEdit.ConfirmRange(null, (0, 3), () => true,
            () => { reads++; clock.Milliseconds += 500; return (0, 0); },
            () => new(() => selections++, () => false), _ => { }, clock);
        Assert.IsFalse(confirmed);
        Assert.AreEqual(1, selections);
        Assert.AreEqual(2, reads);
        reads = 0;
        ComposerEdit.DispatchOnce(4, () => { sends++; return 4; }, _ => { },
            value => Assert.AreEqual(0u, value), 7, "teh", (0, 3), "the",
            () => { reads++; clock.Milliseconds += 500; return "teh"; }, _ => { }, clock);
        Assert.AreEqual(1, sends);
        Assert.AreEqual(2, reads);
    }

    [TestMethod]
    public void FastAutomationReadsStillAllowDelayedBrowserConfirmation()
    {
        var clock = new EditorClock();
        int sends = 0, reads = 0;
        uint restore = 0;
        ComposerEdit.DispatchOnce(4, () => { sends++; return 4; }, _ => { },
            value => restore = value, 7, "teh", (0, 3), "the",
            () => { reads++; return clock.Milliseconds >= 750 ? "the" : "teh"; },
            ms => clock.Milliseconds += ms, clock);
        Assert.AreEqual(1, sends);
        Assert.AreEqual(7u, restore);
        Assert.IsTrue(reads <= 24 && clock.Milliseconds < 1000);
    }

    [TestMethod]
    public void DelayedWakeDoesNotStartAnotherAutomationRead()
    {
        var clock = new EditorClock();
        int reads = 0;
        ComposerEdit.DispatchOnce(4, () => 4, _ => { }, value => Assert.AreEqual(0u, value),
            7, "teh", (0, 3), "the", () => { reads++; return "the"; },
            _ => clock.Milliseconds += 1000, clock);
        Assert.AreEqual(0, reads);
    }

    private static readonly WritingPreferences English = new("en-US", new(true, true, true, []), "en");
    private static FocusedParagraph Composer(string text) => new(new(new(11, 23), "composer"), 5, text)
        { UsesComposerPaste = true };

    [TestMethod]
    [DataRow(0, "rejected", false, true, 0)]
    [DataRow(2, "partial", true, false, 0)]
    [DataRow(4, "late", true, true, 14)]
    [DataRow(4, "timeout", true, false, 24)]
    [DataRow(4, "wrong", true, false, 1)]
    [DataRow(4, "lost", true, false, 1)]
    public void InlineAlternativeDispatchIsNeverRepeated(int sent, string scenario,
        bool expectedDispatch, bool expectedRestore, int expectedReads)
    {
        const string draft = "She sings beautifull. He sings beautifull.";
        const uint sequence = 42;
        int sends = 0, reads = 0;
        bool dispatched = false;
        uint restore = sequence;
        string? confirmation = ComposerEdit.DispatchOnce(4, () =>
        {
            Assert.AreEqual(0u, restore);
            sends++;
            return (uint)sent;
        }, value => dispatched = value, value => restore = value, sequence, draft, (31, 41), "beautifully",
        () =>
        {
            reads++;
            return scenario switch
            {
                "late" when reads >= 14 => "She sings beautifull. He sings beautifully.",
                "wrong" => "She sings beautifully. He sings beautifull.",
                "lost" => null,
                _ => draft
            };
        }, _ => { });
        Assert.AreEqual(1, sends);
        Assert.AreEqual(expectedReads, reads);
        Assert.AreEqual(expectedDispatch, dispatched);
        Assert.AreEqual(expectedRestore ? sequence : 0u, restore);
        Assert.AreEqual(scenario == "late" ? "She sings beautifull. He sings beautifully." : null, confirmation);
    }

    [TestMethod]
    public void BlankComposerReturnsTheExactAcknowledgementUsedForClipboardRestore()
    {
        int reads = 0;
        uint restore = 0;
        string? confirmation = ComposerEdit.DispatchOnce(4, () => 4, _ => { }, sequence => restore = sequence,
            42, "\uFFFC", (0, 0), "First\nSecond", () => ++reads == 1 ? "First\r\nSecond" : null, _ => { });
        Assert.AreEqual(42u, restore);
        Assert.AreEqual("First\r\nSecond", confirmation);
        Assert.AreEqual(1, reads);
    }

    [TestMethod]
    public void InlineRangeAllowsSlowAcknowledgementWithFastReads()
    {
        var clock = new EditorClock();
        int requests = 0, reads = 0;
        bool confirmed = ComposerEdit.ConfirmRange(null, (4, 14), () => true,
            () => { reads++; return clock.Milliseconds >= 750 ? (4, 14) : (20, 20); },
            () => new(() => requests++, () => true), ms => clock.Milliseconds += ms, clock);
        Assert.IsTrue(confirmed);
        Assert.AreEqual(1, requests);
        Assert.IsTrue(reads <= 24 && clock.Milliseconds < 1000);
    }

    [TestMethod]
    public void ExpiredPreparationNeverMovesTheCaret()
    {
        var clock = new EditorClock();
        int requests = 0;
        bool confirmed = ComposerEdit.ConfirmRange(null, (4, 14), () => true, () => (4, 14),
            () => { clock.Milliseconds += 1050; return new(() => requests++, () => true); },
            _ => { }, clock);
        Assert.AreEqual(0, requests);
        Assert.IsFalse(confirmed);
    }

    [TestMethod]
    [DataRow("select")]
    [DataRow("read")]
    [DataRow("confirm")]
    public void ExpiredSelectionCannotAuthorizePaste(string stage)
    {
        var clock = new EditorClock();
        int requests = 0;
        void Delay(string step)
        {
            if (step == stage) clock.Milliseconds += 1050;
        }
        bool confirmed = ComposerEdit.ConfirmRange(null, (4, 14), () => true,
            () => { Delay("read"); return (4, 14); },
            () => new(() => { requests++; Delay("select"); }, () => { Delay("confirm"); return true; }),
            ms => clock.Milliseconds += ms, clock);
        Assert.AreEqual(1, requests);
        Assert.IsFalse(confirmed);
    }

    [TestMethod]
    public void InlineCorrectionWaitsForPendingSelectionWithoutReselecting()
    {
        int requests = 0, ticks = 0;
        bool success = ComposerEdit.ConfirmRange(null, (8, 11), () => true,
            () => ticks < 2 ? (15, 15) : (8, 11),
            () => new(() => requests++, () => ticks >= 2), _ => ticks++);
        Assert.IsTrue(success);
        Assert.AreEqual(1, requests);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void DelayedInlineAlternativeRequiresUninterruptedSelection(bool moved)
    {
        int requests = 0, ticks = 0;
        bool confirmed = ComposerEdit.ConfirmRange(null, (4, 14), () => true,
            () => ticks >= 12 ? (4, 14) : moved && ticks >= 5 ? (1, 2) : (20, 20),
            () => new(() => requests++, () => ticks >= 12), _ => ticks++);
        Assert.AreEqual(!moved, confirmed);
        Assert.AreEqual(1, requests);
    }

    [TestMethod]
    public void ComposerRestoredCaretAllowsOneFreshRangeRequest()
    {
        int requests = 0;
        bool success = ComposerEdit.ConfirmRange((5, 5), (0, 12), () => true,
            () => requests == 2 ? (0, 12) : (5, 5),
            () => new(() => requests++, () => requests == 2), _ => { });
        Assert.IsTrue(success);
        Assert.AreEqual(2, requests);
    }

    [TestMethod]
    public void ComposerDoesNotClaimASelectionChangedDuringPreparation()
    {
        foreach (var original in new[] { (5, 5), (2, 7) })
        {
            int requests = 0;
            bool prepared = false;
            bool success = ComposerEdit.ConfirmRange(original, (0, 12), () => true,
                () => requests > 0 ? (0, 12) : prepared ? (9, 9) : original,
                () => { prepared = true; return new(() => requests++, () => true); }, _ => { });
            Assert.IsFalse(success);
            Assert.AreEqual(0, requests);
        }
    }

    [TestMethod]
    public void ComposerRejectsDelayedTargetAfterAnUnrelatedSelection()
    {
        int requests = 0, ticks = 0;
        bool success = ComposerEdit.ConfirmRange((5, 5), (0, 12), () => true,
            () => requests == 0 ? (5, 5) : ticks == 0 ? (8, 10) : (0, 12),
            () => new(() => requests++, () => true), _ => ticks++);
        Assert.IsFalse(success);
        Assert.AreEqual(1, requests);
    }

    [TestMethod]
    public void ComposerCannotResumeAfterTransientLossOfAccessAtConfirmation()
    {
        bool inactive = false;
        int checks = 0;
        bool success = ComposerEdit.ConfirmRange(null, (0, 12),
            () => !inactive, () => (0, 12),
            () => new(() => { }, () => { inactive = ++checks == 1; return true; }),
            _ => inactive = false);
        Assert.IsFalse(success);
        Assert.AreEqual(1, checks);
    }

    [TestMethod]
    public void ComposerDoesNotReclaimTheOriginalCaretAfterSeeingTheTarget()
    {
        int requests = 0, ticks = 0;
        bool success = ComposerEdit.ConfirmRange((5, 5), (0, 12), () => true,
            () => requests == 0 || ticks == 1 ? (5, 5) : (0, 12),
            () => new(() => requests++, () => ticks >= 2), _ => ticks++);
        Assert.IsFalse(success);
        Assert.AreEqual(1, requests);
    }

    [TestMethod]
    public void ComposerNeverReselectsAfterFocusTextOrCaretChanges()
    {
        foreach (string change in new[] { "focus", "text", "caret", "selection", "unknown", "revoked", "timeout" })
        {
            int requests = 0;
            (int, int)? original = change switch { "selection" => (2, 7), "unknown" => null, _ => (5, 5) };
            bool success = ComposerEdit.ConfirmRange(original, (0, 12),
                () => requests == 0 || change != "focus",
                () => requests == 0 ? original : change switch { "caret" => (4, 4), "revoked" => null, _ => original },
                () => requests > 0 && change == "text" ? null : new(() => requests++, () => false),
                _ => { });
            Assert.IsFalse(success, change);
            Assert.AreEqual(change == "timeout" ? 2 : 1, requests, change);
        }
    }

    [TestMethod]
    public void CompactFixCountDoesNotDoubleCountOverlappingPasses()
    {
        var result = LocalWriting.Preview("We was ready. Use teh box at teh present time.", 5, English, SelectionAction.Improve);
        Assert.AreEqual("We were ready. Use the box now.", result.WholeSelection);
        Assert.AreEqual(3, result.LocalFixCount);
        Assert.AreEqual(3, DraftCorrection.Track(result.Paragraphs.Single().Original, result.WholeSelection!)
            .Count(span => span.Removed.Length > 0 || span.Added.Length > 0));
    }

    [TestMethod]
    [DataRow(SelectionAction.Improve, "We were ready. Use the box to go.")]
    [DataRow(SelectionAction.Proofread, "We were ready. Use the box in order to go.")]
    [DataRow(SelectionAction.Shorten, "We was ready. Use teh box to go.")]
    public void LocalPreviewRespectsTheRequestedOperation(SelectionAction action, string expected)
    {
        const string text = "We was ready. Use teh box in order to go.";
        var result = LocalWriting.Preview(text, 5, English, action);
        if (action == SelectionAction.Improve)
        {
            StringAssert.StartsWith(result.LocalFixSummary!, "3 fixes");
            foreach (var category in new[] { "grammar", "spelling", "clarity" })
                StringAssert.Contains(result.LocalFixSummary!, category);
        }
        Assert.AreEqual(expected, result.WholeSelection);
        Assert.AreEqual(text, result.Paragraphs.Single().Original);
        Assert.AreEqual("Local Rust engine", result.Model);
    }

    [TestMethod]
    [DataRow(SelectionAction.Improve, "👩🏽‍💻 Please use the template to save time.")]
    [DataRow(SelectionAction.Shorten, "👩🏽‍💻 Please utilize the template to save time.")]
    [DataRow(SelectionAction.Proofread, null)]
    public void LocalPreviewKeepsIndependentVocabularyAndClarityEditsInScope(SelectionAction action, string? expected)
    {
        const string text = "👩🏽‍💻 Please utilize the template in order to save time.";
        var result = LocalWriting.Preview(text, 1, English, action);
        Assert.AreEqual(expected, result.WholeSelection);
        Assert.AreEqual(text, result.Paragraphs.Single().Original);
    }

    [TestMethod]
    public void LocalPreviewComposesCountNounChangesAndRespectsTheGrammarPreference()
    {
        const string input = "😀 Most of the feature are working. One of the buttons are missing. Use teh menu.";
        const string expected = "😀 Most of the features are working. One of the buttons is missing. Use the menu.";
        Assert.AreEqual(expected, LocalWriting.Preview(input, 1, English, SelectionAction.Improve).WholeSelection);
        var disabled = English with { Options = English.Options with { Grammar = false } };
        Assert.AreEqual(input.Replace("teh", "the"), LocalWriting.Preview(input, 2, disabled, SelectionAction.Proofread).WholeSelection);
    }

    [TestMethod]
    [DataRow(SelectionAction.Improve, "Use teh the box.", "Use the box.")]
    [DataRow(SelectionAction.Improve, "😀 We left due to the the the fact that it was late.", "😀 We left because it was late.")]
    [DataRow(SelectionAction.Proofread, "We left due to the the fact that it was late.", "We left due to the fact that it was late.")]
    [DataRow(SelectionAction.Improve, "Use a a a apple.\r\nUse teh teh the box.", "Use an apple.\r\nUse the box.")]
    [DataRow(SelectionAction.Proofread, "Use the teh box.", "Use the box.")]
    [DataRow(SelectionAction.Improve, "We left due to teh fact that it was late.", "We left because it was late.")]
    [DataRow(SelectionAction.Proofread, "We left due to teh fact that it was late.", "We left due to the fact that it was late.")]
    [DataRow(SelectionAction.Improve, "😀 We was ready.\r\nUse teh the box at teh present time.", "😀 We were ready.\r\nUse the box now.")]
    public void LocalFixesResolveIssuesExposedBySpelling(SelectionAction action, string text, string expected)
    {
        var result = LocalWriting.Preview(text, 1, English, action);
        Assert.AreEqual(expected, result.WholeSelection);
        Assert.AreEqual(text, result.Paragraphs.Single().Original);
        Assert.IsNull(LocalWriting.Preview(expected, 2, English, action).WholeSelection);
    }

    [TestMethod]
    [DataRow(SelectionAction.Improve, "😀 We left because it was late.\r\nUse the box now.", "7 fixes")]
    [DataRow(SelectionAction.Proofread, "😀 We left due to the fact that it was late.\r\nUse the box at the present time.", "5 fixes")]
    public void FixAllHandlesSpellingThenRepetitionThenClarity(SelectionAction action, string expected, string count)
    {
        const string input = "😀 We left due to teh the fact that it was late.\r\nUse teh box at the teh present time.";
        var preview = LocalWriting.Preview(input, 7, English, action);
        Assert.AreEqual(expected, preview.WholeSelection);
        StringAssert.StartsWith(preview.LocalFixSummary!, count);
        Assert.AreEqual(input, preview.Paragraphs.Single().Original);
        Assert.IsNull(LocalWriting.Preview(expected, 8, English, action).WholeSelection);
    }

    [TestMethod]
    public void FollowUpRespectsGrammarPreferenceAndCountsEachFixOnce()
    {
        const string input = "Use teh teh box.";
        var disabled = English with { Options = English.Options with { Grammar = false } };
        foreach (var action in new[] { SelectionAction.Proofread, SelectionAction.Improve })
        {
            var preview = LocalWriting.Preview(input, 1, English, action);
            Assert.AreEqual("Use the box.", preview.WholeSelection);
            Assert.AreEqual("3 fixes · spelling, grammar", preview.LocalFixSummary);
            var spellingOnly = LocalWriting.Preview(input, 2, disabled, action);
            Assert.AreEqual("Use the the box.", spellingOnly.WholeSelection);
            Assert.AreEqual("2 fixes · spelling", spellingOnly.LocalFixSummary);
        }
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
    public void RichTextReplacementRequiresSingleLineTextWithoutEmbeddedObjects()
    {
        foreach (var blocked in new[] { "", "one\r\ntwo", "one\ntwo", "a\u2028b", "a\u2029b", "a\tb",
            "a\0b", "a\ufffcb", "a\u0001b", "https://example.test", "WWW.example.test" })
            Assert.IsFalse(RichEditRuns.SimpleText(blocked));
        Assert.IsTrue(RichEditRuns.SimpleText("😀 We were ready."));
        Assert.IsTrue(RichEditRuns.SimpleText("résumé"));
    }

    [TestMethod]
    public void CopyOnlySuggestionsCannotBeAppliedFromASelectionPreview()
    {
        var source = Composer("We was ready.") with { CopyOnly = true };
        var preview = RewriteSelection.CreateCopySelection(source, source.Text, false);
        Assert.IsFalse(preview.CanReplace("We were ready."));
        Assert.IsTrue(preview.Replacement("We were ready.").RequiresCopy);
        Assert.IsTrue(ReviewEdit.NeedsCopy(source, 3, 6, "were"));
        Assert.IsFalse(ReviewEdit.NeedsCopy(Composer(source.Text), 3, 6, "were"));
    }

    [TestMethod]
    public void LongNativeParagraphRechecksTheEntireParagraphAndTheLiveCaret()
    {
        string line = string.Concat(Enumerable.Repeat("😀 The draft is ready. ", 270)) + "We was ready.";
        const string earlier = "First line.\r\n";
        string draft = earlier + line + "\r\nNext line.";
        int point = line.Length - 5;
        var part = TextExcerpt.Around(line, (point, point))!;
        var snapshot = new FocusedParagraph(new(new(11, 23), "native"), 3, part.Text)
            { NativeParagraphStart = earlier.Length, Excerpt = part };
        int caret = earlier.Length + point;
        Assert.IsTrue(NativeEditHost.ParagraphMatches(snapshot, draft, (caret, caret)));
        Assert.IsFalse(NativeEditHost.ParagraphMatches(snapshot, draft, (earlier.Length, earlier.Length)));
        Assert.IsFalse(NativeEditHost.ParagraphMatches(snapshot, draft, (caret, caret + 1)));
        Assert.IsFalse(NativeEditHost.ParagraphMatches(snapshot, draft.Remove(earlier.Length, 2).Insert(earlier.Length, "Hi"), (caret, caret)));
        Assert.IsFalse(NativeEditHost.ParagraphMatches(snapshot with { Text = "We was ready." }, draft, (caret, caret)));
        Assert.IsFalse(NativeEditHost.ParagraphMatches(snapshot, earlier + line + " More.", (caret, caret)));
    }

    [TestMethod]
    public void ExplicitNativeSelectionUsesDocumentOffsetsExactlyOnce()
    {
        string paragraph = new string('a', 4400) + " We was ready.";
        var part = TextExcerpt.Around(paragraph, (paragraph.Length, paragraph.Length))!;
        const string lead = "Lead.\r\n";
        string draft = lead + paragraph;
        var snapshot = new FocusedParagraph(new(new(11, 23), "native"), 3, part.Text)
            { NativeParagraphStart = lead.Length, Excerpt = part };
        int offset = draft.LastIndexOf("We", StringComparison.Ordinal);
        var selection = RewriteSelection.CreateMultiline(snapshot, draft, (offset, draft.Length), "We was ready.");
        Assert.IsNotNull(selection);
        Assert.IsTrue(selection.CanApply && selection.IsMultiline);
        Assert.AreEqual(offset, selection.Start);
        Assert.AreEqual(part.Text, selection.FocusText);
        Assert.IsNull(selection.Snapshot.Excerpt);
        Assert.IsNull(selection.Snapshot.NativeParagraphStart);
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
        var excerpt = TextExcerpt.Around(draft, (offset + 4, offset + 4));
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
    public void LongComposerChecksBothEndsOfASelectedPassageWithoutClippingBoundaryWords()
    {
        string padding = string.Concat(Enumerable.Repeat("Ready. ", 500));
        string selected = "We was ready. " + string.Concat(Enumerable.Repeat("A sentence. ", 300)) + "Use teh box.";
        string draft = padding + selected + " " + padding;
        var range = (padding.Length + 1, padding.Length + selected.Length - 2);
        var excerpt = TextExcerpt.Around(draft, range);
        Assert.IsNotNull(excerpt);
        Assert.Contains(selected, excerpt.Text);
        Assert.IsLessThanOrEqualTo(NativeEditHost.MaxLength, excerpt.Text.Length);
        var source = RewriteSelection.ForComposerRange(Composer(excerpt.Text) with { Excerpt = excerpt }, range);
        Assert.IsNotNull(source);
        Assert.AreEqual(selected[1..^2], source.Passage);
        Assert.AreEqual(range, source.EditorSelection);
    }

    [TestMethod]
    public void LongComposerBoundsRespectWordsAndUtf16()
    {
        string draft = string.Concat(Enumerable.Repeat("😀 An ordinary sentence. ", 320)) + "Use teh box.";
        foreach (int point in new[] { 0, draft.IndexOf("ordinary", 4700, StringComparison.Ordinal), draft.Length })
        {
            var excerpt = TextExcerpt.Around(draft, (point, point));
            Assert.IsNotNull(excerpt);
            int end = excerpt.Start + excerpt.Text.Length;
            Assert.IsTrue(excerpt.Text.Length <= 4096 && excerpt.Start <= point && point <= end);
            Assert.IsTrue(excerpt.Start == 0 || char.IsWhiteSpace(draft[excerpt.Start - 1]));
            Assert.IsTrue(end == draft.Length || char.IsWhiteSpace(draft[end]));
            Assert.AreEqual(draft[excerpt.Start..end], excerpt.Text);
        }
        Assert.IsNull(TextExcerpt.Around(draft, (1, 1)));
        Assert.IsNull(TextExcerpt.Around(draft, (0, draft.Length + 1)));
        Assert.IsNull(TextExcerpt.Around(draft, (9, 7)));
        Assert.IsNull(TextExcerpt.Around(new string('x', NativeEditHost.MaxDocumentLength + 1), (0, 1)));
        Assert.AreEqual("", TextExcerpt.Around(new string('x', 5000), (4500, 4500))!.Text);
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
        var hover = UnderlineLayout.HoverAreas(marks, geometry, viewport, [viewport]);
        Assert.AreEqual(span, UnderlineLayout.Hit(hover, new(15, 14))?.Span);
        Assert.IsNull(UnderlineLayout.Hit(hover, new(9, 14)));
        Assert.IsNull(UnderlineLayout.Hit(hover, new(15, 7)));
        Assert.IsNull(UnderlineLayout.Hit([.. hover, new(new(4, 7, "was"), new(14, 10, 20, 10))], new(15, 14)));
    }
}
