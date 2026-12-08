using Microsoft.VisualStudio.TestTools.UnitTesting;
using WritingAssistant.Focus;

namespace WritingAssistant.Tests;

[TestClass]
public sealed class NotepadDismissalHistoryTests
{
    private static readonly FocusedParagraph Draft = new(new(new(101, 200), "tab-a"), 1, "Synthetic draft.", 102);
    private const string Scope = "local-settings";
    private const string EarlierSingle = "fixture:spelling:3";
    private static readonly string[] EarlierBatch = ["fixture:spelling:1", "fixture:spelling:5"];
    private static readonly string[] LatestBatch = ["fixture:grammar:2", "fixture:punctuation:4"];
    private static readonly string[] Findings = [EarlierSingle, .. EarlierBatch, .. LatestBatch];

    [TestMethod]
    public void RestartRetainsSeparateLastBatchesAndConsumesOnlyTheRequestedTab()
    {
        string directory = Directory.CreateTempSubdirectory("TypeOn-dismissals-").FullName;
        try
        {
            string path = Path.Combine(directory, "dismissals.json");
            var other = Draft with { Field = Draft.Field with { RuntimeId = "tab-b" }, NativeWindow = 103 };
            var before = new NotepadDismissalHistory(path, _ => 5);
            Assert.IsTrue(before.Dismiss(Draft, Scope, [EarlierSingle], false));
            Assert.IsTrue(before.Dismiss(Draft, Scope, EarlierBatch, true));
            Assert.IsTrue(before.Dismiss(Draft, Scope, LatestBatch, true));
            Assert.IsTrue(before.Dismiss(other, Scope, EarlierBatch, true));

            var after = new NotepadDismissalHistory(path, _ => 5);
            var reopened = Draft with { Revision = 12 };
            CollectionAssert.AreEquivalent(Findings, after.Read(reopened, Scope, Findings).Hidden.ToArray());
            CollectionAssert.AreEquivalent(LatestBatch, after.Read(reopened, Scope, Findings).Batch.ToArray());
            Assert.IsFalse(after.Undo(reopened, Scope, EarlierBatch));
            Assert.IsTrue(after.Undo(reopened, Scope, LatestBatch));
            Assert.IsFalse(after.Undo(reopened, Scope, LatestBatch));

            var latest = new NotepadDismissalHistory(path, _ => 5);
            string[] earlier = [EarlierSingle, .. EarlierBatch];
            CollectionAssert.AreEquivalent(earlier, latest.Read(reopened, Scope, Findings).Hidden.ToArray());
            Assert.IsEmpty(latest.Read(reopened, Scope, Findings).Batch);
            CollectionAssert.AreEquivalent(EarlierBatch, latest.Read(other, Scope, Findings).Batch.ToArray());
            string stored = File.ReadAllText(path);
            Assert.DoesNotContain(Draft.Text, stored);
            Assert.DoesNotContain(EarlierSingle, stored);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [TestMethod]
    public void UndoInlineRestoresOnlyTheLatestSingleDismissalForThisDraft()
    {
        string directory = Directory.CreateTempSubdirectory("TypeOn-dismissals-").FullName;
        try
        {
            string path = Path.Combine(directory, "dismissals.json");
            var before = new NotepadDismissalHistory(path, _ => 5);
            var other = Draft with { Field = Draft.Field with { RuntimeId = "tab-b" }, NativeWindow = 103 };
            string last = LatestBatch[0];
            Assert.IsTrue(before.Dismiss(Draft, Scope, EarlierBatch, rememberBatch: true));
            Assert.IsTrue(before.DismissInline(Draft, Scope, EarlierSingle));
            Assert.IsTrue(before.DismissInline(Draft, Scope, last));
            Assert.IsTrue(before.DismissInline(other, Scope, last));

            var after = new NotepadDismissalHistory(path, _ => 5);
            var reopened = Draft with { Field = Draft.Field with { RuntimeId = "tab-a-refreshed" }, Revision = 12 };
            var otherReopened = other with { Field = other.Field with { RuntimeId = "tab-b-refreshed" }, Revision = 13 };
            Assert.IsTrue(after.HasInlineDismissal(reopened, Scope));
            Assert.IsNull(after.UndoInline(reopened with { Text = "Changed draft." }, Scope, Findings));
            Assert.IsNull(after.UndoInline(reopened, Scope, [EarlierSingle]));
            Assert.AreEqual(last, after.UndoInline(reopened, Scope, Findings));
            Assert.IsNull(after.UndoInline(reopened, Scope, Findings));
            Assert.IsFalse(after.HasInlineDismissal(reopened, Scope));
            Assert.IsTrue(after.HasInlineDismissal(otherReopened, Scope));

            var history = after.Read(reopened, Scope, Findings);
            CollectionAssert.AreEquivalent(new[] { EarlierSingle }.Concat(EarlierBatch).ToArray(), history.Hidden.ToArray());
            CollectionAssert.AreEquivalent(EarlierBatch, history.Batch.ToArray());
            CollectionAssert.AreEquivalent(new[] { last }, after.Read(otherReopened, Scope, Findings).Hidden.ToArray());
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [TestMethod]
    public void LegacyDismissalsRetainTheirEarlierEntriesAfterNativeTabAssociation()
    {
        string directory = Directory.CreateTempSubdirectory("TypeOn-dismissals-").FullName;
        try
        {
            string path = Path.Combine(directory, "dismissals.json");
            string key = DismissedOccurrences.Digest($"{Scope}|5|200|101|102|tab-a");
            string last = LatestBatch[0];
            TypeOn.Preferences.PreferenceFiles.Save(path, new[]
            {
                new
                {
                    Key = key,
                    Draft = DismissedOccurrences.Digest(key + Draft.Text),
                    Hidden = new[] { DismissedOccurrences.Digest(key + EarlierSingle), DismissedOccurrences.Digest(key + last) },
                    Batch = Array.Empty<string>(),
                    LastInline = DismissedOccurrences.Digest(key + last),
                },
            });

            var upgraded = new NotepadDismissalHistory(path, _ => 5);
            CollectionAssert.AreEquivalent(new[] { EarlierSingle, last }, upgraded.Read(Draft, Scope, Findings).Hidden.ToArray());

            var restarted = new NotepadDismissalHistory(path, _ => 5);
            var reopened = Draft with { Field = Draft.Field with { RuntimeId = "tab-a-refreshed" }, Revision = 12 };
            Assert.AreEqual(last, restarted.UndoInline(reopened, Scope, Findings));
            CollectionAssert.AreEquivalent(new[] { EarlierSingle }, restarted.Read(reopened, Scope, Findings).Hidden.ToArray());
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [TestMethod]
    public void ReopenedNotepadRestoresOnlyTheMatchingDraftAcrossProcesses()
    {
        string directory = Directory.CreateTempSubdirectory("TypeOn-dismissals-").FullName;
        try
        {
            string path = Path.Combine(directory, "dismissals.json");
            var first = Draft with { NotepadReopenIdentity = "name|FIRST.TXT" };
            var second = Draft with { NativeWindow = 103, NotepadReopenIdentity = "name|SECOND.TXT" };
            var history = new NotepadDismissalHistory(path, _ => 5, (_, _) => false);
            Assert.IsTrue(history.DismissInline(first, Scope, EarlierSingle));
            Assert.IsTrue(history.DismissInline(first, Scope, LatestBatch[0]));
            Assert.IsTrue(history.DismissInline(second, Scope, LatestBatch[1]));

            var reopenedHistory = new NotepadDismissalHistory(path, pid => pid == 201 ? 6 : null, (_, _) => false);
            var newWindow = new HostWindow(301, 201);
            var reopenedFirst = first with { Field = new(newWindow, "refocused-first"), NativeWindow = 302 };
            var reopenedSecond = second with { Field = new(newWindow, "refocused-second"), NativeWindow = 303 };

            Assert.IsNull(reopenedHistory.UndoInline(reopenedFirst with { Text = "Changed draft." }, Scope, Findings));
            Assert.AreEqual(LatestBatch[0], reopenedHistory.UndoInline(reopenedFirst, Scope, Findings));
            Assert.IsNull(reopenedHistory.UndoInline(reopenedFirst, Scope, Findings));
            CollectionAssert.AreEquivalent(new[] { EarlierSingle }, reopenedHistory.Read(reopenedFirst, Scope, Findings).Hidden.ToArray());
            Assert.AreEqual(LatestBatch[1], reopenedHistory.UndoInline(reopenedSecond, Scope, Findings));
            CollectionAssert.AreEquivalent(new[] { EarlierSingle }, reopenedHistory.Read(reopenedFirst, Scope, Findings).Hidden.ToArray());
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [TestMethod]
    public void ReopenRecoveryLeavesLiveOrAmbiguousDraftHistoriesAlone()
    {
        string directory = Directory.CreateTempSubdirectory("TypeOn-dismissals-").FullName;
        try
        {
            string path = Path.Combine(directory, "dismissals.json");
            var first = Draft with { NotepadReopenIdentity = "name|SAME.TXT" };
            var second = first with { Field = first.Field with { RuntimeId = "tab-b" }, NativeWindow = 103 };
            var reopened = first with { Field = new(new(301, 201), "refocused"), NativeWindow = 302 };
            var before = new NotepadDismissalHistory(path, _ => 5, (_, _) => true);
            Assert.IsTrue(before.DismissInline(first, Scope, EarlierSingle));
            Assert.IsNull(before.UndoInline(reopened, Scope, Findings));
            Assert.IsTrue(before.DismissInline(second, Scope, LatestBatch[0]));

            var after = new NotepadDismissalHistory(path, pid => pid == 201 ? 6 : null, (_, _) => false);
            Assert.IsNull(after.UndoInline(reopened, Scope, Findings));
            Assert.IsEmpty(after.Read(reopened, Scope, Findings).Hidden);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [TestMethod]
    public void ChangedTextSettingsOrProcessIdentityCannotReuseThePreviousBatch()
    {
        string directory = Directory.CreateTempSubdirectory("TypeOn-dismissals-").FullName;
        try
        {
            string path = Path.Combine(directory, "dismissals.json");
            var history = new NotepadDismissalHistory(path, _ => 5);
            Assert.IsTrue(history.Dismiss(Draft, Scope, LatestBatch, true));

            var newProcess = new NotepadDismissalHistory(path, _ => 6);
            Assert.IsEmpty(newProcess.Read(Draft, Scope, Findings).Hidden);
            Assert.IsFalse(newProcess.Undo(Draft, Scope, LatestBatch));
            Assert.IsEmpty(history.Read(Draft, "other-settings", Findings).Hidden);
            Assert.IsEmpty(history.Read(Draft with { Text = Draft.Text + " Edited." }, Scope, Findings).Batch);
            Assert.IsEmpty(history.Read(Draft, Scope, Findings).Hidden);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
}
