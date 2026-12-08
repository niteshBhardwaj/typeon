using Microsoft.VisualStudio.TestTools.UnitTesting;
using WritingAssistant.Engine;

namespace WritingAssistant.Tests;

[TestClass]
public sealed class DesktopShortcutTests
{
    private const ShortcutModifiers CtrlShift = ShortcutModifiers.Ctrl | ShortcutModifiers.Shift;
    private static readonly ShortcutChord DefaultReview = new(CtrlShift, 0x76);
    private static readonly ShortcutChord CustomReview = new(CtrlShift, 0x7a);

    [TestMethod]
    [DataRow(" f11 ", "Ctrl+Shift+F11")]
    [DataRow("a", "Ctrl+Shift+A")]
    [DataRow("8", "Ctrl+Shift+8")]
    public void ParsesAndDisplaysSupportedKeys(string key, string display)
    {
        Assert.IsTrue(ShortcutChord.TryParse(CtrlShift, key, out var chord));
        Assert.AreEqual(display, chord.ToString());
        Assert.IsFalse(ShortcutChord.TryParse(ShortcutModifiers.Shift, key, out _));
    }

    [TestMethod]
    [DataRow("F12")]
    [DataRow("Tab")]
    [DataRow("😀")]
    [DataRow("+")]
    public void RejectsUnsupportedKeys(string key) => Assert.IsFalse(ShortcutChord.TryParse(CtrlShift, key, out _));

    [TestMethod]
    public void RemembersAnOverrideAndRestoresOnlyTheSelectedDefault()
    {
        string directory = Directory.CreateTempSubdirectory("TypeOn-shortcuts-").FullName;
        try
        {
            string path = Path.Combine(directory, "keyboard-shortcuts.json");
            var settings = new ShortcutPreferences(path);
            settings.Load();
            Assert.AreEqual(DefaultReview, settings.Get(ShortcutAction.Review));
            Assert.AreEqual("Ctrl+Shift+F8", settings.Default(ShortcutAction.PickSnippet).ToString());
            Assert.AreEqual("Alt+Shift+S", settings.Default(ShortcutAction.CreateSnippet).ToString());
            Assert.AreEqual("Ctrl+Shift+F9", settings.Default(ShortcutAction.Rewrite).ToString());
            Assert.AreEqual("Ctrl+Shift+F10", settings.Default(ShortcutAction.ChatWithSelection).ToString());
            Assert.AreEqual(CustomReview, settings.Get(ShortcutAction.ReviewAtCaret));
            Assert.IsTrue(settings.Conflicts(ShortcutAction.Review, CustomReview));
            var review = new ShortcutChord(CtrlShift, 'R');
            var chat = new ShortcutChord(CtrlShift, 'K');
            settings.Save(ShortcutAction.Review, review);
            settings.Save(ShortcutAction.ChatWithSelection, chat);

            var restarted = new ShortcutPreferences(path);
            restarted.Load();
            Assert.AreEqual(review, restarted.Get(ShortcutAction.Review));
            restarted.Save(ShortcutAction.Review, restarted.Default(ShortcutAction.Review));
            settings.Load();
            Assert.AreEqual(DefaultReview, settings.Get(ShortcutAction.Review));
            Assert.AreEqual(chat, settings.Get(ShortcutAction.ChatWithSelection));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [TestMethod]
    public void DetectsDefaultAndAlternateConflictsAndRejectsConflictingSavedSettings()
    {
        string directory = Directory.CreateTempSubdirectory("TypeOn-shortcuts-").FullName;
        try
        {
            string path = Path.Combine(directory, "keyboard-shortcuts.json");
            var settings = new ShortcutPreferences(path);
            var snippetDefault = settings.Default(ShortcutAction.PickSnippet) ?? throw new AssertFailedException("The snippet shortcut has a default.");
            Assert.IsTrue(settings.Conflicts(ShortcutAction.Review, snippetDefault));
            Assert.IsTrue(settings.Conflicts(ShortcutAction.Review, ShortcutPreferences.AlternateReview));
            Assert.IsFalse(settings.Conflicts(ShortcutAction.Review, DefaultReview));
            Assert.ThrowsExactly<ArgumentException>(() => settings.Save(ShortcutAction.Review, snippetDefault));
            Assert.IsFalse(File.Exists(path));

            File.WriteAllText(path, """{"Review":{"modifiers":6,"key":119}}""");
            Assert.ThrowsExactly<InvalidDataException>(settings.Load);
            Assert.AreEqual(DefaultReview, settings.Get(ShortcutAction.Review));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [TestMethod]
    public void DocumentShortcutStartsUnassignedAndSavesIndependentlyOfExistingReview()
    {
        string directory = Directory.CreateTempSubdirectory("TypeOn-shortcuts-").FullName;
        try
        {
            string path = Path.Combine(directory, "keyboard-shortcuts.json");
            File.WriteAllText(path, """{"Review":{"modifiers":6,"key":122}}""");
            var settings = new ShortcutPreferences(path);
            settings.Load();
            Assert.AreEqual(CustomReview, settings.Get(ShortcutAction.Review));
            Assert.IsNull(settings.Get(ShortcutAction.ReviewDocument));
            Assert.IsNull(settings.Get(ShortcutAction.ReviewAtCaret));
            Assert.AreEqual(CustomReview, settings.Default(ShortcutAction.ReviewAtCaret));
            Assert.ThrowsExactly<ArgumentException>(() => settings.Save(ShortcutAction.ReviewDocument, CustomReview));

            var document = new ShortcutChord(CtrlShift, 'D');
            settings.Save(ShortcutAction.ReviewDocument, document);
            var restarted = new ShortcutPreferences(path);
            restarted.Load();
            Assert.AreEqual(document, restarted.Get(ShortcutAction.ReviewDocument));
            Assert.AreEqual(CustomReview, restarted.Get(ShortcutAction.Review));

            restarted.Save(ShortcutAction.ReviewDocument, null);
            settings.Load();
            Assert.IsNull(settings.Get(ShortcutAction.ReviewDocument));
            Assert.AreEqual(CustomReview, settings.Get(ShortcutAction.Review));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [TestMethod]
    public void RemovingTheDocumentShortcutReleasesOnlyItsBindingAfterSaving()
    {
        var registered = new Dictionary<int, ShortcutChord>();
        using var bindings = new ShortcutBindings((id, chord) =>
        {
            registered.Add(id, chord);
            return ShortcutChange.Applied;
        }, id => registered.Remove(id));
        Assert.AreEqual(ShortcutChange.Applied, bindings.Change(ShortcutAction.Review, DefaultReview, () => true));
        Assert.AreEqual(ShortcutChange.Applied, bindings.Change(ShortcutAction.ReviewDocument, CustomReview, () => true));
        int documentId = registered.Single(pair => pair.Value == CustomReview).Key;

        Assert.AreEqual(ShortcutChange.NotSaved, bindings.Change(ShortcutAction.ReviewDocument, null, () => false));
        Assert.AreEqual(ShortcutAction.ReviewDocument, bindings.ActionFor(documentId));
        Assert.AreEqual(ShortcutChange.Applied, bindings.Change(ShortcutAction.ReviewDocument, null, () => true));
        Assert.IsNull(bindings.ActionFor(documentId));
        Assert.AreEqual(DefaultReview, registered.Single().Value);
    }

    [TestMethod]
    public void KeepsTheOldBindingOnWindowsConflictAndFailedWriteThenReleasesItOnSuccess()
    {
        var registered = new Dictionary<int, ShortcutChord>();
        bool inUse = true;
        using var bindings = new ShortcutBindings((id, chord) =>
        {
            if (inUse && chord == CustomReview)
                return ShortcutChange.InUse;
            registered.Add(id, chord);
            return ShortcutChange.Applied;
        }, id => registered.Remove(id));
        Assert.AreEqual(ShortcutChange.Applied, bindings.Change(ShortcutAction.Review, DefaultReview, () => true));
        int initialId = registered.Single().Key;

        Assert.AreEqual(ShortcutChange.InUse, bindings.Change(ShortcutAction.Review, CustomReview,
            () => throw new AssertFailedException("A rejected binding must not save.")));
        Assert.AreEqual(DefaultReview, bindings.Active(ShortcutAction.Review));
        Assert.AreEqual(ShortcutAction.Review, bindings.ActionFor(initialId));

        inUse = false;
        Assert.AreEqual(ShortcutChange.NotSaved, bindings.Change(ShortcutAction.Review, CustomReview, () => false));
        Assert.AreEqual(DefaultReview, registered.Single().Value);
        Assert.AreEqual(ShortcutAction.Review, bindings.ActionFor(initialId));

        Assert.AreEqual(ShortcutChange.Applied, bindings.Change(ShortcutAction.Review, CustomReview, () => true));
        Assert.AreEqual(CustomReview, registered.Single().Value);
        Assert.IsNull(bindings.ActionFor(initialId));
        Assert.AreEqual(ShortcutAction.Review, bindings.ActionFor(registered.Single().Key));
        bindings.Dispose();
        Assert.IsEmpty(registered);
    }
}
