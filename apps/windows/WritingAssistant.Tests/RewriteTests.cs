using Microsoft.VisualStudio.TestTools.UnitTesting;
using TypeOn.Inference;
using TypeOn.Preferences;
using WritingAssistant.Engine;
using WritingAssistant.Focus;

namespace WritingAssistant.Tests;

[TestClass]
public sealed class RewriteTests
{
    [TestMethod]
    [DataRow("Please send it before Monday.", "It would be helpful if you could send it before Monday.", true)]
    [DataRow("Please send it before Monday.", "It would be helpful if you could send it after Monday.", false)]
    [DataRow("Please send it.", "It would be helpful if you could send it if approved.", false)]
    [DataRow("Send it if approved.", "It would be helpful if you could send it if approved.", true)]
    [DataRow("Send it if approved.", "It would be helpful if you could send it.", false)]
    [DataRow("Please send it.", "It would be helpful if approval arrived.", false)]
    [DataRow("Please send it.", "Please send it only if you could verify it.", false)]
    public void PoliteRequestsStillProtectRealConditions(string source, string draft, bool expected) =>
        Assert.AreEqual(expected, SelectionTone.PreservesEnglishConstraints(source, draft));

    [TestMethod]
    [DataRow("We need the report.", "I would like to request it.", "We would like to request it.")]
    [DataRow("I need the report.", "We would like to request it.", "I would like to request it.")]
    [DataRow("We agreed I should write.", "I would like to request it.", "I would like to request it.")]
    [DataRow("We agreed.", "I will send it.", "I will send it.")]
    [DataRow("We agreed.", "“I would like to request it.”", "“I would like to request it.”")]
    public void AlignsOnlyUnambiguousFormalRequestSpeakers(string source, string draft, string expected) =>
        Assert.AreEqual(expected, SelectionTone.AlignRequestSpeaker(source, draft));

    [TestMethod]
    [DataRow("\r\n")]
    [DataRow("\n")]
    [DataRow("\u2029")]
    public void SelectedBrowserParagraphBoundaryStaysOutsideThePaste(string boundary)
    {
        string draft = "We was ready." + boundary + "Next.";
        var snapshot = new FocusedParagraph(new(new(11, 22), "composer"), 1, draft) { UsesComposerPaste = true };
        var span = (0, draft.Length - 5);
        var source = RewriteSelection.ForComposerRange(snapshot, span)!;
        var edit = source.Replacement("We were ready.");
        Assert.AreEqual("We was ready.", edit.Original);
        var editor = new Editor(draft, span);
        Assert.AreEqual(EditOutcome.Applied, edit.Apply(editor));
        Assert.AreEqual("We were ready." + boundary + "Next.", editor.Text);
    }

    [TestMethod]
    [DataRow("", " ")]
    [DataRow("  ", "  ")]
    [DataRow("\u00a0", "\t")]
    public void BrowserFixReusesTheUsersPaddedSelection(string before, string after)
    {
        const string prefix = "😀 Keep.";
        const string suffix = "Next.";
        string selected = before + "We was ready." + after;
        string draft = prefix + selected + suffix;
        var snapshot = new FocusedParagraph(new(new(11, 22), "composer"), 1, draft) { UsesComposerPaste = true };
        var span = (prefix.Length, prefix.Length + selected.Length);
        var source = RewriteSelection.ForComposerRange(snapshot, span)!;
        Assert.AreEqual("We was ready.", source.Passage);
        var edit = source.Replacement("We were ready.");
        Assert.AreEqual(selected, edit.Original);
        Assert.AreEqual(before + "We were ready." + after, edit.Replacement);
        var editor = new Editor(draft, span);
        Assert.AreEqual(EditOutcome.Applied, edit.Apply(editor));
        Assert.AreEqual(prefix + before + "We were ready." + after + suffix, editor.Text);
        Assert.AreEqual(1, editor.Writes);
        var moved = new Editor(draft, (span.Item1, span.Item2 - 1));
        Assert.AreEqual(EditOutcome.Stale, source.Replacement("We were ready.").Apply(moved));
        Assert.AreEqual(0, moved.Writes);
    }

    [TestMethod]
    [DataRow("Send it by 5 pm.", "Send it by 5 am.", false)]
    [DataRow("Send it by 5:30 p.m.", "Send it by 5:30 a.m.", false)]
    [DataRow("Send it by 5 pm.", "Send it by 5 p.m.", true)]
    [DataRow("We don’t accept returns.", "We accept returns.", false)]
    [DataRow("We do not accept returns.", "We don't accept returns.", true)]
    [DataRow("We must not proceed.", "We must proceed.", false)]
    [DataRow("We can’t proceed.", "We cannot proceed.", true)]
    public void EnglishRewritesProtectClockTimesAndNegation(string source, string candidate, bool expected) =>
        Assert.AreEqual(expected, SelectionTone.PreservesEnglishConstraints(source, candidate));

    [TestMethod]
    [DataRow("𐐀Atlas Atlas𐐀 Atlas", "Atlas", 1)]
    [DataRow("𝟙Atlas Atlas𝟙", "Atlas", 0)]
    [DataRow("Atlas\U000E0100", "Atlas", 0)]
    [DataRow("🎬Atlas🎬 Atlas_Pro Atlas2 atlas", "Atlas", 1)]
    [DataRow("Atlas\u0301 Atlas", "Atlas", 1)]
    [DataRow("A+B, A+B. A+B_s", "A+B", 2)]
    [DataRow("x... ...", "..", 2)]
    [DataRow("Atlas", "", 0)]
    public void ProtectedTermsRespectUnicodeWordBoundaries(string text, string term, int count) =>
        Assert.AreEqual(count, ParagraphRewrite.TermCount(text, term));

    [TestMethod]
    public void KoreanParticleHandlingIsLimitedToTranslationOutput()
    {
        const string text = "Mira에게서, Mira는 Mira_2 Mira에게2 Mira에게서도움 Mira에게\u0301";
        Assert.AreEqual(0, ParagraphRewrite.TermCount(text, "Mira"));
        Assert.AreEqual(2, ParagraphRewrite.TermCount(text, "Mira", koreanTranslation: true));
        Assert.AreEqual(0, ParagraphRewrite.TermCount("Mira에게𐐀", "Mira", koreanTranslation: true));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MixedLanguageShorteningKeepsTermsInTheirOriginalParagraph(bool moveTerm)
    {
        const string first = "Please review the atlaspro report before the meeting and send your comments to the team by tomorrow morning.";
        const string second = "Merci de lire le rapport avant la réunion et de transmettre vos commentaires à toute notre équipe demain matin.";
        string english = "Please review the " + (moveTerm ? "" : "atlaspro ") + "report before the meeting and send comments to the team by tomorrow morning.";
        string french = "Merci de lire le rapport " + (moveTerm ? "atlaspro " : "") + "avant la réunion et de transmettre vos commentaires à notre équipe demain matin.";
        var result = await SelectionWriting.Preview(first + "\r\n\r\n" + second, 1, "en-US",
            ["atlaspro", "privateword", "atlaspro"], new(RewriteStyle.Shorter, null, null, null, ""),
            (_, content, _, _) =>
            {
                using var request = System.Text.Json.JsonDocument.Parse(content);
                var parts = request.RootElement.GetProperty("paragraphs");
                Assert.AreEqual("en-US", parts[0].GetProperty("locale").GetString());
                Assert.AreEqual("fr", parts[1].GetProperty("locale").GetString());
                var terms = request.RootElement.GetProperty("termsToKeep");
                Assert.AreEqual(1, terms.GetArrayLength());
                Assert.AreEqual("atlaspro", terms[0].GetString());
                var response = System.Text.Json.JsonSerializer.Serialize(new { paragraphs = new[] {
                    new { number = 1, text = english }, new { number = 2, text = french }
                }});
                return Task.FromResult<(string?, string?)>((response, null));
            }, CancellationToken.None);
        Assert.AreEqual(moveTerm ? "details_changed" : null, result.Failure);
        Assert.AreEqual(moveTerm ? null : english + "\r\n\r\n" + french, result.WholeSelection);
    }

    [TestMethod]
    [DataRow("Please review it by tomorrow morning.", false)]
    [DataRow("Review it after the meeting by tomorrow morning.", false)]
    [DataRow("Review it before the meeting by tomorrow evening.", false)]
    [DataRow("Review it before the meeting by tomorrow morning.", true)]
    public void ToneAndShorteningKeepMeetingAndTimeOfDay(string candidate, bool valid) =>
        Assert.AreEqual(valid, SelectionTone.PreservesEnglishConstraints(
            "Please review it before the meeting by tomorrow morning.", candidate));

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task CancelDuringDictionaryScanStopsBeforeProviderDispatch(bool streaming)
    {
        using var stop = new CancellationTokenSource();
        IEnumerable<string> Terms()
        {
            yield return "Atlas";
            stop.Cancel();
            yield return "Pro";
        }
        int sends = 0;
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => streaming ?
            SelectionWriting.Preview("Atlas Pro is ready.", 1, "en-US", Terms(),
                new(RewriteStyle.Improve, null, "en-US", null, ""), (_, _, _, _) =>
                {
                    sends++;
                    return Task.FromResult<(string?, string?)>((null, "unexpected"));
                }, stop.Token) :
            MultilingualWriting.Preview("Atlas Pro is ready.", 1, "en-US", Terms(),
                new(RewriteStyle.Improve, null, "en-US", null, ""), (_, _) =>
                {
                    sends++;
                    return Task.FromResult(new InferenceAttempt(null, "unexpected"));
                }, stop.Token));
        Assert.AreEqual(0, sends);
    }

    [TestMethod]
    [DataRow("Could you check this for me?", "Friendly")]
    [DataRow("Thanks so much!", "Appreciative")]
    [DataRow("I really appreciate your help.", "Appreciative")]
    [DataRow("I would like to request an update.", "Professional")]
    [DataRow("Happy to help with the report.", "Friendly")]
    [DataRow("This is urgent and cannot wait.", "Urgent")]
    [DataRow("Deliver the report before Friday.", "Direct")]
    [DataRow("The meeting starts tomorrow.", "Neutral")]
    [DataRow("The updated report", null)]
    public void SelectionToneShowsOrdinaryLanguageAndAbstainsOnFragments(string text, string? label)
    {
        var prefs = new WritingPreferences("en-US", new(true, true, true, []));
        var result = SelectionTone.Analyze(text, 9, prefs);
        Assert.AreEqual(label, result.Findings.SingleOrDefault()?.Label);
    }

    [TestMethod]
    [DataRow("We are still awaiting the revised report. Please send it with all 12 charts by Friday. Do not include customer names.", "Professional")]
    [DataRow("We’re still waiting for the revised report. Please send it with all 12 charts by Friday, and don’t include customer names.", "Friendly")]
    [DataRow("The revised report is still outstanding. Please send it with all 12 charts by Friday. Do not include customer names.", "Direct")]
    [DataRow("We’re still awaiting the revised report. Please send it with all 12 charts by Friday. Do not include customer names.", "Professional")]
    [DataRow("Would it be possible to review the draft together?", "Diplomatic")]
    [DataRow("Please check the attached file.", "Neutral")]
    [DataRow("The revised report remains outstanding. Submit it with all 12 charts by Friday. Do not include customer names.", "Direct")]
    [DataRow("We’re still waiting for the revised report. Could you send it with all 12 charts by Friday? Please don’t include customer names.", "Friendly")]
    [DataRow("Send the revised report with all 12 charts by Friday; it is still outstanding. Do not include customer names.", "Direct")]
    [DataRow("Could you send the revised report with all 12 charts by Friday? We are still waiting for it, and please do not include customer names.", "Friendly")]
    [DataRow("Would you be able to send the agenda by Monday?", "Diplomatic")]
    [DataRow("We would like to request the final agenda by Monday.", "Professional")]
    public void EvaluatesWordingIndependentlyOfRequestedTone(string text, string expected)
    {
        var prefs = new WritingPreferences("en-US", new(true, true, true, []));
        var analysis = SelectionTone.Analyze(text, 9, prefs);
        Assert.AreEqual(expected, analysis.Findings.Single().Label);
        Assert.AreEqual($"Diplomatic preview · Detected: {expected}",
            SelectionTone.PreviewLabel(TonePreset.Diplomatic, analysis));
    }

    [TestMethod]
    public void SelectedToneUsesTheRustFixOnlyForTheCompleteRequest()
    {
        const string passage = "Send the 12 revised invoices by 3 p.m. today!";
        var prefs = new WritingPreferences("en-US", new(true, true, true, []));
        var detected = SelectionTone.Analyze("  " + passage + "  ", 7, prefs);
        CollectionAssert.AreEqual(new[] { "Direct", "Urgent" }, detected.Findings.Select(tone => tone.Label).ToArray());
        Assert.AreEqual("  Please send the 12 revised invoices by 3 p.m. today.  ", detected.DiplomaticRewrite);

        var multiple = SelectionTone.Analyze(passage + " Do not miss this deadline.", 8, prefs with { LanguageMode = "en" });
        Assert.HasCount(2, multiple.Findings);
        Assert.IsNull(multiple.DiplomaticRewrite);
    }

    [TestMethod]
    public void GuardRejectsChangedCompoundNamesAmountsDuplicatesAndAddedNumbers()
    {
        const string source = "Élodie Martin told Ana-María to send 2 of ID-42 and 2 of ID-43 at 09:30 for €420,50.";
        const string good = "Élodie Martin asked Ana-María to send 2 of ID-42 and 2 of ID-43 at 09:30 for €420,50.";
        string[] alternates = [
            good,
            good.Replace("Élodie Martin", "Élodie, Martin"),
            good.Replace("Ana-María", "Ana-Maria"),
            good.Replace("2 of ID-43", "1 of ID-43"),
            good.Replace("09:30", "09:35"),
            good.Replace("€420,50", "£420,50"),
            good + " Reference 8.",
            good,
            source,
        ];
        CollectionAssert.AreEqual(new[] { good }, ParagraphRewrite.Filter(source, alternates));
    }

    [TestMethod]
    public void RewriteCanChangeATemporalOpenerButMustKeepTheScheduledDay()
    {
        const string source = "After we got the numbers, we decided to move the review to Friday.";
        const string rewrite = "Once we received the numbers, we decided to move the review to Friday.";

        CollectionAssert.AreEqual(new[] { rewrite }, ParagraphRewrite.Filter(source,
            [rewrite, rewrite.Replace("Friday", "Thursday", StringComparison.Ordinal)]));
    }

    [TestMethod]
    public void GuardAllowsPronounExpansionAndStillProtectsApostrophesInNames()
    {
        const string source = "I’ll send O’Connor the proof before 09:30. We’ve checked the captions.";
        const string expanded = "I will send O’Connor the proof before 09:30. We have checked the captions.";
        CollectionAssert.AreEqual(new[] { expanded }, ParagraphRewrite.Filter(source, [
            expanded, expanded.Replace("O’Connor", "O’Connell"), expanded.Replace("09:30", "09:35"),
        ]));
        CollectionAssert.AreEqual(new[] { source }, ParagraphRewrite.Filter(expanded, [source]));
    }

    [TestMethod]
    public void SelectedRewriteTouchesOnlyItsSpanAndRejectsChangedTextSelectionOrField()
    {
        const string passage = "Maya Chen plans to file 2 invoices.";
        const string replacement = "Maya Chen will file 2 invoices.";
        var draft = new FocusedParagraph(new(new(11, 23), "draft"), 29, $"😀 Prefix. {passage} Suffix.");
        int start = draft.Text.IndexOf(passage, StringComparison.Ordinal);
        var selection = (start, start + passage.Length);
        var target = RewriteSelection.Create(draft, selection.start, selection.Item2, true, true)!
            with { EditorSelection = selection };
        Assert.AreEqual(passage, target.Passage);
        var editor = new Editor(draft.Text, selection);
        var edit = target.Replacement(replacement);
        Assert.AreEqual(EditOutcome.Applied, edit.Apply(editor));
        Assert.AreEqual($"😀 Prefix. {replacement} Suffix.", editor.Text);
        Assert.AreEqual(EditOutcome.AlreadyUsed, edit.Apply(editor));
        Assert.AreEqual(1, editor.Writes);

        Editor[] changed = [
            new(draft.Text.Replace("2 invoices", "4 invoices"), selection),
            new(draft.Text, (0, 0)),
            new(draft.Text, selection) { IsCurrent = false },
        ];
        foreach (var other in changed)
        {
            Assert.AreEqual(EditOutcome.Stale, target.Replacement(replacement).Apply(other));
            Assert.AreEqual(0, other.Writes);
        }
    }

    [TestMethod]
    public void RewriteTargetsOneParagraphAndKeepsOuterWhitespaceAndSurrogatePairsOutsideTheEdit()
    {
        var draft = new FocusedParagraph(new(new(11, 23), "draft"), 29, "  😀 Note.  ");
        var whole = RewriteSelection.Create(draft, 0, draft.Text.Length, true, false);
        Assert.AreEqual("😀 Note.", whole!.Passage);
        Assert.IsNull(RewriteSelection.Create(draft, 3, draft.Text.Length, true, true));
        Assert.IsNull(RewriteSelection.Create(draft with { Text = "Note.\nOther paragraph." }, 0, 22, true, false));
        var copy = whole with { CanApply = false };
        var editor = new Editor(draft.Text, (0, 0));
        Assert.AreEqual(EditOutcome.Unavailable, copy.Replacement("New note.").Apply(editor));
        Assert.AreEqual(0, editor.Writes);
    }

    [TestMethod]
    public async Task NotepadSingleLineCorrectionPreviewDropsTheProviderCarriageReturn()
    {
        const string source = "This is an test.";
        const string corrected = "This is a test.";
        var draft = new FocusedParagraph(new(new(11, 23), "draft"), 29, source + "\r");
        var selection = RewriteSelection.CreateCopySelection(draft, source + "\r", isNotepadEditor: true);

        var result = await MultilingualWriting.Preview(selection.Passage, (ulong)draft.Revision, "en-US", [],
            new(RewriteStyle.Proofread, null, "en-US", null, ""), (request, _) =>
            {
                Assert.AreEqual(source, request.Passage);
                return Task.FromResult(new InferenceAttempt(new InferencePreview(request.SchemaVersion,
                    request.ContextId, request.RequestId, request.Revision, [corrected]), null));
            }, CancellationToken.None);

        Assert.IsFalse(selection.CanApply);
        CollectionAssert.AreEqual(new[] { corrected }, result.Paragraphs.Single().Alternatives);
        Assert.AreEqual(corrected, result.WholeSelection);
    }

    [TestMethod]
    [DataRow(true, "First.\rSecond.\r", "First.\r\nSecond.")]
    [DataRow(true, "First.\r\rSecond.\r", "First.\r\n\r\nSecond.")]
    [DataRow(true, "First.\r\n", "First.\r\n")]
    [DataRow(true, "First.\r\n\r\nSecond.\nThird.\r", "First.\r\n\r\nSecond.\nThird.")]
    [DataRow(false, "First.\rSecond.\r", "First.\rSecond.\r")]
    public void CopySelectionsNormalizeOnlyNotepadProviderCarriageReturns(bool notepad, string text, string expected)
    {
        var draft = new FocusedParagraph(new(new(11, 23), "draft"), 29, text);
        var selection = RewriteSelection.CreateCopySelection(draft, text, notepad);
        Assert.AreEqual(expected, selection.Passage);
    }

    [TestMethod]
    public async Task NotepadWholeSelectionCorrectionKeepsBlankLineWithoutAddingATerminalBreak()
    {
        const string raw = "This is an test.\r\rWe was ready.\r";
        var draft = new FocusedParagraph(new(new(11, 23), "draft"), 29, raw);
        var selection = RewriteSelection.CreateCopySelection(draft, raw, isNotepadEditor: true);

        var result = await MultilingualWriting.Preview(selection.Passage, (ulong)draft.Revision, "en-US", [],
            new(RewriteStyle.Proofread, null, "en-US", null, ""), (request, _) =>
            {
                string correction = request.Passage switch
                {
                    "This is an test." => "This is a test.",
                    "We was ready." => "We were ready.",
                    _ => throw new InvalidOperationException("The correction request included unexpected text."),
                };
                return Task.FromResult(new InferenceAttempt(new InferencePreview(request.SchemaVersion,
                    request.ContextId, request.RequestId, request.Revision, [correction]), null));
            }, CancellationToken.None);

        Assert.HasCount(2, result.Paragraphs);
        Assert.AreEqual("This is a test.\r\n\r\nWe were ready.", result.WholeSelection);
    }

    [TestMethod]
    public async Task NativeMultilineProofreadingReplacesOnlyTheVerifiedSelectionInOneEdit()
    {
        const string before = "Keep thsi prefix. ";
        const string after = " Keep thsi suffix.";
        const string raw = "This is an test.\r\n\r\nWe was ready.";
        var snapshot = new FocusedParagraph(new(new(11, 23), "draft"), 29, before + "This is an test.\r\n");
        string draft = before + raw + after;
        var range = (before.Length, before.Length + raw.Length);
        var selection = RewriteSelection.CreateMultiline(snapshot, draft, range, raw)!;
        var preview = await MultilingualWriting.Preview(selection.Passage, (ulong)snapshot.Revision, "en-US", [],
            new(RewriteStyle.Proofread, null, "en-US", null, ""), (request, _) =>
            {
                string correction = request.Passage switch
                {
                    "This is an test." => "This is a test.",
                    "We was ready." => "We were ready.",
                    _ => throw new InvalidOperationException("The correction request included unexpected text."),
                };
                return Task.FromResult(new InferenceAttempt(new InferencePreview(request.SchemaVersion,
                    request.ContextId, request.RequestId, request.Revision, [correction]), null));
            }, CancellationToken.None);

        Assert.IsTrue(selection.CanApply);
        Assert.AreEqual(snapshot.Text, selection.FocusText);
        Assert.AreEqual(draft, selection.Snapshot.Text);
        const string corrected = "This is a test.\r\n\r\nWe were ready.";
        Assert.AreEqual(corrected, preview.WholeSelection);

        var changedDraft = new Editor(draft + "!", range);
        var changedSelection = new Editor(draft, (range.Item1 + 1, range.Item2));
        foreach (var changed in new[] { changedDraft, changedSelection })
        {
            Assert.AreEqual(EditOutcome.Stale, selection.Replacement(corrected).Apply(changed));
            Assert.AreEqual(0, changed.Writes);
        }

        var editor = new Editor(draft, range);
        var action = selection.Replacement(corrected);
        Assert.AreEqual(EditOutcome.Applied, action.Apply(editor));
        Assert.AreEqual(EditOutcome.AlreadyUsed, action.Apply(editor));
        Assert.AreEqual(before + corrected + after, editor.Text);
        Assert.AreEqual(1, editor.Writes);
    }

    [TestMethod]
    public void SelectionWithinOneLineOfAMultilineFieldCanReplaceOnlyThatText()
    {
        const string draft = "Keep the first line.\r\nWe was ready.\r\nKeep the last line.";
        var snapshot = new FocusedParagraph(new(new(11, 23), "draft"), 29, "We was ready.");
        int start = draft.IndexOf("was", StringComparison.Ordinal);
        var range = (start, start + 3);
        var selection = RewriteSelection.CreateMultiline(snapshot, draft, range, "was");

        Assert.IsNotNull(selection);
        Assert.IsTrue(selection.CanApply);
        var editor = new Editor(draft, range);
        Assert.AreEqual(EditOutcome.Applied, selection.Replacement("were").Apply(editor));
        Assert.AreEqual("Keep the first line.\r\nWe were ready.\r\nKeep the last line.", editor.Text);
        Assert.AreEqual(1, editor.Writes);
    }

    [TestMethod]
    public void NativeMultilineSelectionRejectsDifferentProviderTextAndSplitBoundaries()
    {
        const string draft = "😀 First.\r\nSecond.\r\nThird.";
        var snapshot = new FocusedParagraph(new(new(11, 23), "draft"), 29, "😀 First.\r\n");
        Assert.IsNull(RewriteSelection.CreateMultiline(snapshot, draft, (0, draft.Length), draft.Replace("Second", "Changed")));
        Assert.IsNull(RewriteSelection.CreateMultiline(snapshot, draft, (1, draft.Length), draft[1..]));
        int split = draft.IndexOf('\n');
        Assert.IsNull(RewriteSelection.CreateMultiline(snapshot, draft, (0, split), draft[..split]));
        Assert.IsNull(RewriteSelection.CreateMultiline(snapshot, draft, (split, draft.Length), draft[split..]));
    }

    [TestMethod]
    public void LongRewriteIsRejectedAfterSwitchingDraftsWithIdenticalText()
    {
        const string greeting = "Hi Maya Chen. ";
        const string signature = " Signed by Ana Silva.";
        string original = "We plan to deliver 12 crates by 09:30. " +
            string.Concat(Enumerable.Repeat("The depot crew will check the shipment before storing it in the receiving bay. ", 25)).TrimEnd();
        string revision = original.Replace("plan to deliver", "will deliver", StringComparison.Ordinal)
            .Replace("check the shipment", "inspect the shipment", StringComparison.Ordinal);
        var draft = new FocusedParagraph(new(new(11, 23), "draft-a"), 29, greeting + original + signature);
        var selected = (greeting.Length, greeting.Length + original.Length);
        var rewrite = RewriteSelection.Create(draft, selected.Item1, selected.Item2, true, true)!
            with { EditorSelection = selected };
        Assert.IsGreaterThan(1800, rewrite.Passage.Length);
        CollectionAssert.AreEqual(new[] { revision }, ParagraphRewrite.Filter(original, [revision, revision.Replace("12", "13")]));

        var secondDraft = new Editor(draft.Text, selected) { IsCurrent = false };
        Assert.AreEqual(EditOutcome.Stale, rewrite.Replacement(revision).Apply(secondDraft));
        Assert.AreEqual(draft.Text, secondDraft.Text);
        Assert.AreEqual(0, secondDraft.Writes);

        var originalDraft = new Editor(draft.Text, selected);
        var edit = rewrite.Replacement(revision);
        Assert.AreEqual(EditOutcome.Applied, edit.Apply(originalDraft));
        Assert.AreEqual(EditOutcome.AlreadyUsed, edit.Apply(originalDraft));
        Assert.AreEqual(greeting + revision + signature, originalDraft.Text);
        Assert.AreEqual(1, originalDraft.Writes);
    }

    private sealed class Editor(string text, (int, int) selection) : IReviewHost
    {
        public bool IsCurrent { get; init; } = true;
        public string Text { get; private set; } = text;
        public int Writes { get; private set; }

        public string Read() => Text;
        public bool Select(int start, int end) { selection = (start, end); return true; }
        public bool HasSelection(int start, int end) => selection == (start, end);
        public void Replace(string replacement)
        {
            Writes++;
            Text = Text[..selection.Item1] + replacement + Text[selection.Item2..];
        }
    }
}
