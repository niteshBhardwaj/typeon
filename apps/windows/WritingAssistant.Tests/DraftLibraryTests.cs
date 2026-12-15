using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WritingAssistant.Engine;

namespace WritingAssistant.Tests;

[TestClass]
public sealed class DraftLibraryTests
{
    private string directory = null!;

    [TestInitialize]
    public void CreateLibraryDirectory() =>
        directory = Directory.CreateTempSubdirectory("typeon-draft-library-").FullName;

    [TestCleanup]
    public void RemoveLibraryDirectory() => Directory.Delete(directory, recursive: true);

    [TestMethod]
    public void KeepsTwentyVersionsAndRestoresAnEarlierVersionAfterReopening()
    {
        var library = new DraftLibrary(directory);
        var draft = library.Save("Synthetic draft", "");
        Assert.AreEqual(1L, draft.Current.Number);
        Assert.AreEqual(1L, library.Save(draft.Title, "", draft).Current.Number);

        for (int version = 2; version <= 21; version++)
            draft = library.Save(draft.Title, $"Revision {version}", draft);

        var reopened = new DraftLibrary(directory);
        draft = reopened.Read(draft.Id)!;
        CollectionAssert.AreEqual(Enumerable.Range(2, 20).Select(number => (long)number).ToArray(),
            draft.Versions.Select(version => version.Number).ToArray());
        var copy = reopened.Save("Copy", draft.Current.Text);
        Assert.AreNotEqual(draft.Id, copy.Id);
        Assert.AreEqual(1L, copy.Current.Number);

        var restored = reopened.Save(draft.Title, draft.Versions[0].Text, draft);
        Assert.AreEqual("Revision 2", restored.Current.Text);
        Assert.AreEqual(22L, restored.Current.Number);
        Assert.AreEqual("Revision 21", reopened.Read(copy.Id)!.Current.Text);
    }

    [TestMethod]
    public async Task AllowsOnlyOneSaveFromTheSameRevision()
    {
        var draft = new DraftLibrary(directory).Save("Concurrent", "Original");
        var attempts = await Task.WhenAll(Task.Run(() => TrySave("First")), Task.Run(() => TrySave("Second")));

        var winner = attempts.OfType<SavedDraft>().Single();
        Assert.AreEqual(2L, winner.Current.Number);
        var stored = new DraftLibrary(directory).Read(draft.Id)!;
        Assert.AreEqual(winner.Current, stored.Current);
        Assert.AreEqual("Original", stored.Versions[0].Text);
        Assert.ThrowsExactly<InvalidDataException>(() => new DraftLibrary(directory).Save(draft.Title, "Stale", draft));

        SavedDraft? TrySave(string text)
        {
            try { return new DraftLibrary(directory).Save(draft.Title, text, draft); }
            catch (Exception error) when (error is IOException or InvalidDataException) { return null; }
        }
    }

    [TestMethod]
    public void ProtectsAReplacedDraftWithTheSameRevisionNumber()
    {
        var library = new DraftLibrary(directory);
        var draft = library.Save("Original title", "Original text");
        string path = Path.Combine(directory, $"{draft.Id:N}.json");
        string original = File.ReadAllText(path);
        foreach (string field in new[] { "title", "text" })
        {
            string replacement = original.Replace($"Original {field}", $"Restored {field}");
            Assert.AreNotEqual(original, replacement);
            File.WriteAllText(path, replacement);
            Assert.ThrowsExactly<InvalidDataException>(() => library.Save(draft.Title, "Unsaved edit", draft));
            Assert.AreEqual(replacement, File.ReadAllText(path));
        }
    }

    [TestMethod]
    public void KeepsLastReadableVersionWhenRevisionNumbersAreExhausted()
    {
        var library = new DraftLibrary(directory);
        var draft = library.Save("Archive", "Saved text");
        string path = Path.Combine(directory, $"{draft.Id:N}.json");
        File.WriteAllText(path, File.ReadAllText(path).Replace("\"number\":1", "\"number\":9223372036854775807"));
        var last = library.Read(draft.Id)!;
        Assert.AreEqual(long.MaxValue, last.Current.Number);
        Assert.AreEqual(last.Current, library.Save(last.Title, last.Current.Text, last).Current);
        Assert.ThrowsExactly<InvalidDataException>(() => library.Save(last.Title, "Revision", last));
        Assert.AreEqual(last.Current, library.Read(draft.Id)!.Current);
    }

    [TestMethod]
    public void IsolatesACorruptOrLockedEntryAndPreservesExistingTextOnWriteFailure()
    {
        var library = new DraftLibrary(directory);
        var draft = library.Save("Available", "Original");
        Guid corrupt = Guid.NewGuid();
        File.WriteAllText(Path.Combine(directory, $"{corrupt:N}.json"), "{");

        Assert.AreEqual(draft.Id, library.List(out int unavailable).Single().Id);
        Assert.AreEqual(1, unavailable);
        Assert.ThrowsExactly<System.Text.Json.JsonException>(() => library.Read(corrupt));

        string path = Path.Combine(directory, $"{draft.Id:N}.json");
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.IsEmpty(library.List(out unavailable));
            Assert.AreEqual(2, unavailable);
        }

        using (File.Open(Path.Combine(directory, "write.lock"), FileMode.Open, FileAccess.Write, FileShare.None))
            Assert.ThrowsExactly<IOException>(() => library.Save(draft.Title, "Blocked update", draft));
        Assert.AreEqual(draft.Current, library.Read(draft.Id)!.Current);
    }

    [TestMethod]
    public void RoundTripsUnicodeAndMixedLineEndingsAcrossSupportedEncodings()
    {
        const string text = "👩🏽‍💻 Cafe\u0301\r\n\nSecond line\rThird line\n";
        string input = Path.Combine(directory, "input.txt");
        string output = Path.Combine(directory, "output.txt");
        foreach (Encoding encoding in new Encoding[]
        {
            new UTF8Encoding(false), new UTF8Encoding(true), Encoding.Unicode, Encoding.BigEndianUnicode
        })
        {
            File.WriteAllText(input, text, encoding);
            string imported = DraftLibrary.Import(input);
            Assert.AreEqual(text, imported);
            DraftLibrary.Export(output, imported);
            CollectionAssert.AreEqual(Encoding.UTF8.GetBytes(text), File.ReadAllBytes(output));
        }
    }

    [TestMethod]
    public void RejectsMalformedOrOversizedTextAndKeepsAPreviousExport()
    {
        string path = Path.Combine(directory, "draft.txt");
        foreach (byte[] bytes in new byte[][] { [0xc3, 0x28], [0xff, 0xfe, 0x00, 0xd8], [0x61, 0] })
        {
            File.WriteAllBytes(path, bytes);
            Assert.ThrowsExactly<InvalidDataException>(() => DraftLibrary.Import(path));
        }

        string maximum = new('界', DraftLibrary.MaxLength);
        File.WriteAllText(path, maximum);
        Assert.AreEqual(maximum, DraftLibrary.Import(path));
        File.WriteAllText(path, new string('a', DraftLibrary.MaxLength + 1));
        Assert.ThrowsExactly<InvalidDataException>(() => DraftLibrary.Import(path));

        DraftLibrary.Export(path, "Keep this.\r\n");
        Assert.ThrowsExactly<InvalidDataException>(() => DraftLibrary.Export(path, "\ud800"));
        Assert.AreEqual("Keep this.\r\n", DraftLibrary.Import(path));
    }

    [TestMethod]
    public void CountsGraphemesAndTreatsBlankLinesAsParagraphSeparators()
    {
        Assert.AreEqual(new DraftMetrics(0, 0, 0), DraftMetrics.Measure(""));
        Assert.AreEqual(new DraftMetrics(3, 7, 2), DraftMetrics.Measure("A\u2028B\u2028 \u2028C"));
        Assert.AreEqual(new DraftMetrics(1, DraftLibrary.MaxLength, 1),
            DraftMetrics.Measure(new string('a', DraftLibrary.MaxLength)));
        const string draft = "It’s Cafe\u0301 👩🏽‍💻\r\nMore\r\n\r\nDone!";
        Assert.AreEqual(new DraftMetrics(4, 23, 2), DraftMetrics.Measure(draft));
    }
}
