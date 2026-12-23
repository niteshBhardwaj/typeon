using Microsoft.VisualStudio.TestTools.UnitTesting;
using WritingAssistant.Engine;
using WritingAssistant.Focus;

namespace WritingAssistant.Tests;

[TestClass]
public sealed class ReviewEditTests
{
    private static readonly FocusedParagraph Draft = new(new(new(11, 22), "draft-a"), 7, "😀 We was ready. I was ready.");

    [TestMethod]
    [DataRow(1, 0, "To begin, open the project folder.")]
    [DataRow(2, 0, "If Mira approves, send 12 kits by Friday to meet the deadline and include the delivery address, the order number, and the name of the person who will sign for the shipment.")]
    [DataRow(2, 1, "If Mira approves, send 12 kits by Friday in order to meet the deadline and include the delivery address, the order number, and the name of the person who will sign for the shipment.")]
    [DataRow(3, 0, "To begin, open the project folder.")]
    [DataRow(4, 0, "We was in teh hall to help.")]
    public void NotepadClarityReplacesOnlyTheChosenWording(int paragraph, int alternative, string corrected)
    {
        const string separator = "\r\r";
        string document = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "inline-clarity-review.txt"))
            .ReplaceLineEndings("\r").TrimEnd('\r');
        using var checker = new CheckerClient();
        var result = checker.Analyze(new(CheckerClient.SupportedSchemaVersion, "notepad", "document", 1, "en-US", document, 1));
        var review = DocumentReview.Locate(document, result.Suggestions);
        var clarity = review.Findings.Where(finding => finding.Suggestion.Category == "clarity").ToArray();
        CollectionAssert.AreEqual(new[] { 1, 2, 3, 4 }, clarity.Select(finding => finding.Paragraph).ToArray());

        var suggestion = clarity.Single(finding => finding.Paragraph == paragraph).Suggestion;
        var snapshot = Draft with { Text = document };
        var edit = new ReviewEdit(snapshot, suggestion.Start, suggestion.End, suggestion.Original,
            suggestion.Replacements[alternative]) { WholeNotepadDocument = true };
        var editor = new Editor(document);
        string[] expected = document.Split(separator);
        expected[paragraph - 1] = corrected;

        Assert.AreEqual(EditOutcome.Applied, edit.Apply(editor));
        Assert.AreEqual(string.Join(separator, expected), editor.Text);
        Assert.AreEqual(1, editor.Replacements);
    }

    [TestMethod]
    public async Task RepeatedAcceptAppliesTheFirstOccurrenceOnceAtItsUtf16Offset()
    {
        var edit = FirstOccurrence();
        var host = new Editor(Draft.Text);
        EditOutcome[] outcomes = await Task.WhenAll(Task.Run(() => edit.Apply(host)), Task.Run(() => edit.Apply(host)));

        CollectionAssert.AreEquivalent(new[] { EditOutcome.Applied, EditOutcome.AlreadyUsed }, outcomes);
        Assert.AreEqual("😀 We were ready. I was ready.", host.Text);
        Assert.AreEqual(1, host.Replacements);
    }

    [TestMethod]
    public void CopyOnlyReviewNeverReadsOrReplacesThroughAnEditHost()
    {
        var snapshot = Draft with { CopyOnly = true };
        var edit = new ReviewEdit(snapshot, 6, 9, "was", "were");
        var host = new Editor(snapshot.Text);

        Assert.IsFalse(NativeEditHost.Supports(snapshot));
        Assert.AreEqual(EditOutcome.Unavailable, edit.Apply());
        Assert.AreEqual(EditOutcome.Unavailable, edit.Apply(host));
        Assert.AreEqual(0, host.Reads);
        Assert.AreEqual(0, host.Replacements);
    }

    [TestMethod]
    public void SwitchingDraftsRejectsIdenticalTextBeforeReadingOrSelecting()
    {
        var host = new Editor(Draft.Text) { IsCurrent = false };

        Assert.AreEqual(EditOutcome.Stale, FirstOccurrence().Apply(host));
        Assert.AreEqual(Draft.Text, host.Text);
        Assert.AreEqual(0, host.Reads);
        Assert.AreEqual(0, host.Replacements);
    }

    [TestMethod]
    public void ChangedContextOrRevokedRevisionPreventsReplacement()
    {
        var host = new Editor(Draft.Text) { AfterSelect = editor => editor.Text += " Extra." };
        Assert.AreEqual(EditOutcome.Stale, FirstOccurrence().Apply(host));
        Assert.AreEqual(0, host.Replacements);

        var edit = FirstOccurrence();
        host = new Editor(Draft.Text) { AfterSelect = _ => edit.Revoke() };
        Assert.AreEqual(EditOutcome.Stale, edit.Apply(host));
        Assert.AreEqual(0, host.Replacements);
    }

    [TestMethod]
    public void LosingPermissionDuringSelectionStopsBeforeReadingOrChangingTheDraftAgain()
    {
        bool allowed = true;
        var host = new Editor(Draft.Text) { AfterSelect = _ => allowed = false };
        var edit = FirstOccurrence();
        Assert.AreEqual(EditOutcome.Stale, edit.Apply(host, () => allowed));
        Assert.AreEqual(1, host.Reads);
        Assert.AreEqual(0, host.Replacements);
        Assert.AreEqual(Draft.Text, host.Text);
        allowed = true;
        Assert.AreEqual(EditOutcome.AlreadyUsed, edit.Apply(host, () => allowed));
    }

    [TestMethod]
    public void LosingPermissionWhileReadingPreventsSelection()
    {
        bool selected = false;
        var host = new Editor(Draft.Text) { AfterSelect = _ => selected = true };
        Assert.AreEqual(EditOutcome.Stale, FirstOccurrence().Apply(host, () => host.Reads == 0));
        Assert.IsFalse(selected);
        Assert.AreEqual(0, host.Replacements);
    }

    [TestMethod]
    public void LosingPermissionAfterDispatchSkipsReadbackAndNeverRetries()
    {
        var host = new Editor(Draft.Text);
        var edit = FirstOccurrence();
        Assert.AreEqual(EditOutcome.Unconfirmed, edit.Apply(host, () => host.Replacements == 0));
        Assert.AreEqual(2, host.Reads);
        Assert.AreEqual(EditOutcome.AlreadyUsed, edit.Apply(host));
        Assert.AreEqual(1, host.Replacements);
    }

    [TestMethod]
    public void NotepadRewriteChangesOnlyTheSelectedOccurrenceAndKeepsSelectedSpaces()
    {
        const string paragraph = "😀 The same wording. The same wording. End.";
        const string selected = " The same wording. ";
        const string before = "Header\r\n😀 The same wording.";
        const string after = "End.\r\nFooter";
        string draft = before + selected + after;
        var snapshot = Draft with { Text = paragraph };
        var range = new UnderlineSpan(before.Length, before.Length + selected.Length, selected);
        var source = RewriteSelection.CreateNotepadSelection(snapshot, draft, range)!;
        Assert.AreEqual(paragraph, source.FocusText);
        Assert.AreEqual("The same wording.", source.Passage);
        var editor = new Editor(draft);
        editor.Select(range.Start, range.End);

        Assert.AreEqual(EditOutcome.Applied, source.Replacement("Clearer wording.").Apply(editor));
        Assert.AreEqual(before + " Clearer wording. " + after, editor.Text);
        Assert.AreEqual(1, editor.Replacements);
    }

    [TestMethod]
    public void NotepadRewriteRejectsMovingTheSelectionToIdenticalText()
    {
        const string text = "😀 The same wording. The same wording.";
        const string selected = "The same wording.";
        int second = text.LastIndexOf(selected, StringComparison.Ordinal);
        var source = RewriteSelection.CreateNotepadSelection(Draft with { Text = text }, text,
            new(second, second + selected.Length, selected))!;
        var editor = new Editor(text);
        const int first = 3;
        editor.Select(first, first + selected.Length);

        Assert.AreEqual(EditOutcome.Stale, source.Replacement("Clearer wording.").Apply(editor));
        Assert.AreEqual(text, editor.Text);
        Assert.AreEqual(0, editor.Replacements);
    }

    [TestMethod]
    [DataRow("\r")]
    [DataRow("\r\n")]
    public void NotepadRewritePreservesTheNativeSelectionTerminator(string lineBreak)
    {
        const string sentence = "In order to meet the deadline.";
        string selected = sentence + lineBreak;
        string draft = selected + "Next paragraph stays intact.";
        var source = RewriteSelection.CreateNotepadSelection(Draft with { Text = sentence }, draft,
            new(0, selected.Length, selected))!;
        var editor = new Editor(draft);
        editor.Select(0, selected.Length);
        Assert.AreEqual(sentence, source.Passage);
        Assert.AreEqual(EditOutcome.Applied, source.Replacement("To meet the deadline.").Apply(editor));
        Assert.AreEqual("To meet the deadline." + lineBreak + "Next paragraph stays intact.", editor.Text);
        Assert.AreEqual(1, editor.Replacements);
    }

    [TestMethod]
    [DataRow("\r")]
    [DataRow("\r\n")]
    public void NotepadRewriteAppliesTheMultiParagraphSelectionAsOneEdit(string lineBreak)
    {
        const string before = "😀 Prefix. ";
        const string after = " Suffix.";
        string blank = lineBreak + lineBreak;
        string passage = "In order to meet the cutoff, send the kits." + blank + "Please confirm at your earliest convenience.";
        string improved = "To meet the cutoff, send the kits." + blank + "Please confirm as soon as you can.";
        string draft = before + passage + after;
        var snapshot = Draft with { Text = "Please confirm at your earliest convenience. Suffix." };
        var source = RewriteSelection.CreateNotepadSelection(snapshot, draft,
            new(before.Length, before.Length + passage.Length, passage))!;
        var editor = new Editor(draft);
        editor.Select(before.Length, before.Length + passage.Length);

        Assert.AreEqual(passage, source.Passage);
        Assert.AreEqual(EditOutcome.Applied, source.Replacement(improved).Apply(editor));
        Assert.AreEqual(before + improved + after, editor.Text);
        Assert.AreEqual(1, editor.Replacements);
    }

    [TestMethod]
    public void MultiParagraphNotepadRewriteRejectsAnEditOrADifferentDraftWithTheSameSelection()
    {
        const string passage = "Please send the kits.\r\rPlease confirm receipt.";
        const string text = "Draft A\r" + passage;
        int start = text.IndexOf(passage, StringComparison.Ordinal);
        var source = RewriteSelection.CreateNotepadSelection(Draft with { Text = "Please confirm receipt." }, text,
            new(start, text.Length, passage))!;
        const string rewritten = "Please send the kits.\r\rPlease confirm when they arrive.";
        foreach (var current in new[] { text + " Typed more.", "Draft B\r" + passage })
        {
            var editor = new Editor(current);
            editor.Select(start, text.Length);
            Assert.AreEqual(EditOutcome.Stale, source.Replacement(rewritten).Apply(editor));
            Assert.AreEqual(current, editor.Text);
            Assert.AreEqual(0, editor.Replacements);
        }
    }

    [TestMethod]
    public void UnconfirmedNativeWriteCannotBeRetried()
    {
        var host = new Editor(Draft.Text) { ChangeConfirmed = false };
        var edit = FirstOccurrence();

        Assert.AreEqual(EditOutcome.Unconfirmed, edit.Apply(host));
        Assert.AreEqual(EditOutcome.AlreadyUsed, edit.Apply(host));
        Assert.AreEqual(1, host.Replacements);
        Assert.AreEqual(Draft.Text, host.Text);
    }

    [TestMethod]
    public void DismissalSurvivesRefocusForOnlyThatOccurrenceUntilTextChanges()
    {
        var dismissed = new DismissedOccurrences();
        dismissed.Add(Draft, "demo:6");

        Assert.IsTrue(dismissed.Get(Draft with { Revision = 8 })?.Contains("demo:6"));
        Assert.IsFalse(dismissed.Get(Draft)?.Contains("demo:19"));
        Assert.IsNull(dismissed.Get(Draft with { Field = Draft.Field with { RuntimeId = "draft-b" } }));
        Assert.IsNull(dismissed.Get(Draft with { Text = Draft.Text + " Changed." }));
        Assert.IsNull(dismissed.Get(Draft));
    }

    private static ReviewEdit FirstOccurrence() => new(Draft, 6, 9, "was", "were");

    [TestMethod]
    public void LongComposerEditsOnlyTheMeasuredOccurrenceAndRejectsOffscreenChanges()
    {
        string prefix = string.Concat(Enumerable.Repeat("😀 We was ready.\r\n", 300));
        string full = prefix + "We was ready.";
        var excerpt = TextExcerpt.Around(full, (full.Length, full.Length))!;
        var snapshot = Draft with { Text = excerpt.Text, Excerpt = excerpt, UsesComposerPaste = true };
        ReviewEdit Fix() => new(snapshot, 3, 6, "was", "were");

        var editor = new Editor(full);
        Assert.AreEqual(EditOutcome.Applied, Fix().Apply(editor));
        Assert.AreEqual(prefix + "We were ready.", editor.Text);
        Assert.AreEqual(1, editor.Replacements);

        var changed = new Editor("Hi" + full[2..]);
        Assert.AreEqual(EditOutcome.Stale, Fix().Apply(changed));
        Assert.AreEqual(0, changed.Replacements);
        var racing = new Editor(full) { AfterSelect = item => item.Text = "Hi" + full[2..] };
        Assert.AreEqual(EditOutcome.Stale, Fix().Apply(racing));
        Assert.AreEqual(0, racing.Replacements);
    }

    [TestMethod]
    [DataRow(true, EditOutcome.Applied)]
    [DataRow(false, EditOutcome.Unconfirmed)]
    public void OnlyBrowserReviewAcceptsConvertedNewlines(bool composer, EditOutcome outcome)
    {
        var snapshot = Draft with { UsesComposerPaste = composer };
        var edit = new ReviewEdit(snapshot, 6, 9, "was", "are\nnow") { AllowMultiline = true };
        var editor = new Editor(snapshot.Text) { WindowsNewlines = true };
        Assert.AreEqual(outcome, edit.Apply(editor));
        Assert.AreEqual("😀 We are\r\nnow ready. I was ready.", editor.Text);
        Assert.AreEqual(EditOutcome.AlreadyUsed, edit.Apply(editor));
        Assert.AreEqual(1, editor.Replacements);
    }

    private sealed class Editor(string text) : IReviewHost
    {
        private (int Start, int End) selection;
        public bool IsCurrent { get; init; } = true;
        public bool ChangeConfirmed { get; init; } = true;
        public bool WindowsNewlines { get; init; }
        public Action<Editor>? AfterSelect { get; init; }
        public string Text { get; set; } = text;
        public int Reads { get; private set; }
        public int Replacements { get; private set; }

        public string Read()
        {
            Reads++;
            return Text;
        }

        public bool Select(int start, int end)
        {
            selection = (start, end);
            AfterSelect?.Invoke(this);
            return true;
        }

        public bool HasSelection(int start, int end) => selection == (start, end);

        public void Replace(string replacement)
        {
            Replacements++;
            if (WindowsNewlines) replacement = replacement.ReplaceLineEndings("\r\n");
            if (ChangeConfirmed)
                Text = Text[..selection.Start] + replacement + Text[selection.End..];
        }
    }
}
