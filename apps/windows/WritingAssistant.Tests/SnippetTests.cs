using System.Globalization;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TypeOn.Preferences;
using TypeOn.Snippets;
using WritingAssistant.Engine;
using WritingAssistant.Focus;

namespace WritingAssistant.Tests;

[TestClass]
public sealed class SnippetTests
{
    private static readonly DateOnly Date = new(2026, 11, 27);

    [TestMethod]
    public void SnippetKeywordConflictsIdentifyTheEntryEvenWhenFull()
    {
        var saved = Enumerable.Range(0, 100)
            .Select(i => new Snippet(Guid.NewGuid(), $"Greeting {i}", $"hello{i}", "Hi", 1)).ToArray();
        var item = new Snippet(Guid.NewGuid(), "Another", "HELLO99", "Hello", 0);
        Assert.IsNull(SnippetLibrary.Conflict(saved[..99], item));
        Assert.AreEqual("Keyword 'HELLO99' is already used by 'Greeting 99'. Choose another keyword.",
            SnippetLibrary.Conflict(saved, item));
        Assert.IsNull(SnippetLibrary.Conflict(saved, saved[99] with { Keyword = "HELLO99" }));
        Assert.AreEqual("This collection already contains 100 snippets. Remove one before adding another.",
            SnippetLibrary.Conflict(saved, item with { Keyword = "new" }));
    }

    [TestMethod]
    public void SharedCatalogRejectsAmbiguousOrMissingEntriesWithinEachGroup()
    {
        var item = new Snippet(Guid.NewGuid(), "Greeting", "hello", "Hi", 1);
        var group = new SnippetGroup("team", true, [item]);
        var valid = new SnippetCatalog("writer", [group, group with { Id = "other" }]);
        Assert.AreSame(valid, SnippetLibrary.ValidateCatalog("writer", valid));
        foreach (var groups in new SnippetGroup[][]
        {
            [null!], [group, group with { CanEdit = false }],
            [group with { Snippets = [null!] }],
            [group with { Snippets = [item, item with { Keyword = "another" }] }],
            [group with { Snippets = [item, item with { Id = Guid.NewGuid(), Keyword = "HELLO" }] }],
        })
            Assert.ThrowsExactly<InvalidDataException>(() =>
                SnippetLibrary.ValidateCatalog("writer", valid with { Groups = groups }));
    }

    [TestMethod]
    public void SharedSaveConfirmsOnlyTheSubmittedContentAndNextVersion()
    {
        var draft = new Snippet(Guid.NewGuid(), "Greeting", "hello", "Hi", 4);
        var saved = draft with { Version = 5 };
        Assert.AreSame(saved, SnippetLibrary.ConfirmPublication(draft, saved));
        foreach (var invalid in new[] { draft, saved with { Version = 6 }, saved with { Id = Guid.NewGuid() },
            saved with { Template = "Other text" }, saved with { Keyword = "other" } })
            Assert.ThrowsExactly<InvalidDataException>(() => SnippetLibrary.ConfirmPublication(draft, invalid));
    }

    [TestMethod]
    public void TemplateKeepsEscapesAndFormatsDateForTheSelectedLocale()
    {
        var template = SnippetTemplate.Parse(@"Hi {{name}} ({{name}}), use \{{literal}} or C:\notes on {{date}}. {{response|Yes\|maybe|No}} \\");
        CollectionAssert.AreEqual(new[] { "name", "response" }, template.Fields.Select(field => field.Name).ToArray());
        CollectionAssert.AreEqual(new[] { "Yes|maybe", "No" }, template.Fields[1].Choices);
        var values = new Dictionary<string, string> { ["name"] = "Élodie {{date}}", ["response"] = "Yes|maybe" };
        Assert.AreEqual(@"Hi Élodie {{date}} (Élodie {{date}}), use {{literal}} or C:\notes on 11/27/2026. Yes|maybe \",
            template.Render(values, Date, CultureInfo.GetCultureInfo("en-US")));
        Assert.AreEqual(@"Hi Élodie {{date}} (Élodie {{date}}), use {{literal}} or C:\notes on 27/11/2026. Yes|maybe \",
            template.Render(values, Date, CultureInfo.GetCultureInfo("en-GB")));
    }

    [TestMethod]
    public void EmptyMissingAndUnlistedValuesPreventExpansion()
    {
        var template = SnippetTemplate.Parse("{{name}} {{choice|A|B}}");
        var culture = CultureInfo.InvariantCulture;
        Assert.IsNull(template.Render(new Dictionary<string, string>(), Date, culture));
        Assert.IsNull(template.Render(new Dictionary<string, string> { ["name"] = "", ["choice"] = "A" }, Date, culture));
        Assert.IsNull(template.Render(new Dictionary<string, string> { ["name"] = "  ", ["choice"] = "A" }, Date, culture));
        Assert.IsNull(template.Render(new Dictionary<string, string> { ["name"] = "Sam", ["choice"] = "C" }, Date, culture));
        Assert.ThrowsExactly<InvalidDataException>(() => SnippetTemplate.Parse("{{name"));
        Assert.ThrowsExactly<InvalidDataException>(() => SnippetTemplate.Parse("{{choice|A|}}"));
        Assert.ThrowsExactly<InvalidDataException>(() => SnippetTemplate.Parse("{{date|A|B}}"));
        Assert.ThrowsExactly<InvalidDataException>(() => SnippetTemplate.Parse("{{choice|A|B}} then {{choice|B|A}}"));
    }

    [TestMethod]
    public void PersonalCollectionsPersistAndAreIsolatedByAccountAndOrigin()
    {
        string directory = Directory.CreateTempSubdirectory("typeon-snippet-tests-").FullName;
        try
        {
            var first = new SnippetLibrary(directory);
            var author = PreferenceAccount.Create("https://sync.example.test", "author");
            var other = PreferenceAccount.Create("https://sync.example.test", "other");
            var otherOrigin = PreferenceAccount.Create("https://different.example.test", "author");
            var saved = new Snippet(Guid.NewGuid(), "Perfect fit", "fit", "For {{name}}.", 0);
            first.SavePersonal(author, saved);
            first.SavePersonal(null, saved with { Name = "Local title" });
            var reopened = new SnippetLibrary(directory);
            CollectionAssert.AreEqual(new[] { saved }, reopened.Personal(author));
            Assert.AreEqual("Local title", reopened.Personal(null).Single().Name);
            Assert.IsEmpty(reopened.Personal(other));
            Assert.IsEmpty(reopened.Personal(otherOrigin));
            Assert.ThrowsExactly<InvalidDataException>(() => reopened.SavePersonal(author, saved with { Id = Guid.NewGuid(), Keyword = "FIT" }));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [TestMethod]
    public void TriggerFilterSkipsPathTypingAndKeepsAmbiguousBackslashInsertions()
    {
        Assert.IsFalse(SnippetInsertion.CouldTrigger(@"C:\Temp", @"C:\Temp1"));
        Assert.IsFalse(SnippetInsertion.CouldTrigger(@"C:\Temp", @"C:\Temp\"));
        Assert.IsFalse(SnippetInsertion.CouldTrigger(@"a \b", @"a \bc"));
        Assert.IsFalse(SnippetInsertion.CouldTrigger("one ", @"two \"));
        foreach (string original in new[] { "", " ", "word next", @" \abc", @"\\", "line\nend", "😀 text" })
        {
            for (int i = 0; i <= original.Length; i++)
            {
                string changed = original.Insert(i, @"\");
                if (SnippetInsertion.WasLiteralTrigger(original, changed, i + 1))
                    Assert.IsTrue(SnippetInsertion.CouldTrigger(original, changed));
            }
        }
    }

    [TestMethod]
    public void OnlyVerifiedLiteralCaretMayRecoverFromActivationSelectingAll()
    {
        var draft = new FocusedParagraph(new(new(11, 13), "draft"), 2, @"Hello \world");
        var host = new Host(draft.Text, (0, draft.Text.Length));
        Assert.AreEqual(EditOutcome.Stale, new SnippetInsertion(draft, 7, 7, true).Apply(host, "there "));
        Assert.AreEqual(EditOutcome.Stale, new SnippetInsertion(draft, 7, 7, false).Apply(host, "there ", true));
        host.Select(1, 4);
        Assert.AreEqual(EditOutcome.Stale, new SnippetInsertion(draft, 7, 7, true).Apply(host, "there ", true));
        Assert.AreEqual(0, host.Replacements);
        host.Select(0, draft.Text.Length);
        Assert.AreEqual(EditOutcome.Applied, new SnippetInsertion(draft, 7, 7, true).Apply(host, "there ", true));
        Assert.AreEqual("Hello there world", host.Text);
        host.Undo();
        Assert.AreEqual(draft.Text, host.Text);
    }

    [TestMethod]
    public void PermissionWithdrawalDuringSelectionStopsReplacement()
    {
        var draft = new FocusedParagraph(new(new(11, 13), "draft"), 2, @"Hello \");
        var host = new Host(draft.Text, (7, 7));
        var insertion = new SnippetInsertion(draft, 7, 7, literal: true, () => host.HasSelection(7, 7));
        Assert.AreEqual(EditOutcome.Stale, insertion.Apply(host, "again"));
        Assert.AreEqual(0, host.Replacements);
        Assert.AreEqual(draft.Text, host.Text);
    }

    [TestMethod]
    public void LiteralTriggerMatchesOneInsertionAtAWordBoundary()
    {
        Assert.IsTrue(SnippetInsertion.WasLiteralTrigger("😀 Ready. ", "😀 Ready. \\", 11));
        Assert.IsTrue(SnippetInsertion.WasLiteralTrigger("", "\\", 1));
        Assert.IsFalse(SnippetInsertion.WasLiteralTrigger("C:", "C:\\", 3));
        Assert.IsFalse(SnippetInsertion.WasLiteralTrigger("Start", "Start \\", 7));
        Assert.IsFalse(SnippetInsertion.WasLiteralTrigger("draft ", "other \\", 7));
        Assert.IsFalse(SnippetInsertion.WasLiteralTrigger("draft ", "draft \\", 2));
    }

    [TestMethod]
    public void ExpansionUsesOneReplacementAndUndoRestoresTheLiteralTrigger()
    {
        var draft = new FocusedParagraph(new(new(11, 13), "draft"), 2, "Hello \\ world");
        var insertion = new SnippetInsertion(draft, 7, 7, literal: true);
        var host = new Host(draft.Text, (7, 7));
        Assert.AreEqual(EditOutcome.Applied, insertion.Apply(host, "snippet"));
        Assert.AreEqual("Hello snippet world", host.Text);
        Assert.AreEqual(EditOutcome.AlreadyUsed, insertion.Apply(host, "snippet"));
        Assert.AreEqual(1, host.Replacements);
        host.Undo();
        Assert.AreEqual(draft.Text, host.Text);
    }

    [TestMethod]
    public void ChangedFocusTextOrSelectionLeavesDraftUntouched()
    {
        var draft = new FocusedParagraph(new(new(11, 13), "draft"), 2, "Hello");
        var wrongDraft = new Host(draft.Text, (5, 5)) { IsCurrent = false };
        var wrongSelection = new Host(draft.Text, (4, 4));
        var changed = new Host("Hallo", (5, 5));
        foreach (var host in new[] { wrongDraft, wrongSelection, changed })
        {
            var insertion = new SnippetInsertion(draft, 5, 5, literal: false);
            Assert.AreEqual(EditOutcome.Stale, insertion.Apply(host, " again"));
            Assert.AreEqual(0, host.Replacements);
        }
    }

    [TestMethod]
    public void BlankFieldInsertionRejectsRevocationAndSupportsOneUndo()
    {
        var blank = new FocusedParagraph(new(new(11, 13), "draft"), 2, "");
        var host = new Host("", (0, 0));
        var stale = new SnippetInsertion(blank, 0, 0, literal: false);
        stale.Revoke();
        Assert.AreEqual(EditOutcome.Stale, stale.Apply(host, "Welcome to the team."));
        Assert.AreEqual(0, host.Replacements);

        var current = new SnippetInsertion(blank, 0, 0, literal: false);
        Assert.AreEqual(EditOutcome.Applied, current.Apply(host, "Welcome to the team."));
        Assert.AreEqual(EditOutcome.AlreadyUsed, current.Apply(host, "Welcome to the team."));
        Assert.AreEqual("Welcome to the team.", host.Text);
        host.Undo();
        Assert.AreEqual("", host.Text);
        Assert.AreEqual(1, host.Replacements);
    }

    private sealed class Host(string text, (int Start, int End) selection) : IReviewHost
    {
        public bool IsCurrent { get; init; } = true;
        public string Text { get; private set; } = text;
        public int Replacements { get; private set; }
        private string? undo;

        public string Read() => Text;
        public bool Select(int start, int end) { selection = (start, end); return true; }
        public bool HasSelection(int start, int end) => selection == (start, end);
        public void Replace(string replacement)
        {
            Replacements++;
            undo = Text;
            Text = Text[..selection.Start] + replacement + Text[selection.End..];
        }

        public void Undo() => Text = undo!;
    }
}
