using Microsoft.VisualStudio.TestTools.UnitTesting;
using WritingAssistant.Focus;

namespace WritingAssistant.Tests;

[TestClass]
public sealed class SettingsTests
{
    [TestMethod]
    public void LiveExclusionChecksMatchStoredNamesWithoutAllocating()
    {
        string[] entries = ["  Editor.EXE ", "App.With.Dots", " second.exe.exe "];
        Assert.IsTrue(AppExclusions.ContainsExecutable(entries, "EDITOR"));
        Assert.IsTrue(AppExclusions.ContainsExecutable(entries, "app.with.dots"));
        Assert.IsTrue(AppExclusions.ContainsExecutable(entries, "second.exe"));
        Assert.IsFalse(AppExclusions.ContainsExecutable(entries, "second"));
        Assert.IsFalse(AppExclusions.ContainsExecutable([], "editor"));
        long before = GC.GetAllocatedBytesForCurrentThread();
        int matches = 0;
        for (int i = 0; i < 1000; i++)
            if (AppExclusions.ContainsExecutable(entries, "other")) matches++;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.AreEqual(0, matches);
        Assert.AreEqual(0L, allocated);
    }

    [TestMethod]
    public void PauseEndsAtOneHourAndCanBeResumedEarly()
    {
        var clock = new ManualClock(new(2026, 11, 27, 4, 0, 0, TimeSpan.Zero));
        var pause = new CheckingPause(clock);
        Assert.IsFalse(pause.IsActive);

        pause.Start();
        Assert.AreEqual(clock.UtcNow.AddHours(1), pause.Until);
        Assert.AreEqual(TimeSpan.FromHours(1), pause.Remaining);
        clock.UtcNow = clock.UtcNow.AddMinutes(59).AddSeconds(59);
        Assert.IsTrue(pause.IsActive);
        Assert.AreEqual(TimeSpan.FromSeconds(1), pause.Remaining);
        clock.UtcNow = clock.UtcNow.AddSeconds(1);
        Assert.IsFalse(pause.IsActive);
        Assert.AreEqual(TimeSpan.Zero, pause.Remaining);

        pause.Start();
        pause.Resume();
        Assert.IsNull(pause.Until);
        Assert.IsFalse(pause.IsActive);
    }

    [TestMethod]
    public void MissingExclusionsAreEmptyButInvalidDataFailsClosed()
    {
        string file = Path.Combine(Path.GetTempPath(), $"typeon-exclusions-{Guid.NewGuid():N}.json");
        try
        {
            var store = new AppExclusions(file);
            Assert.IsTrue(store.TryLoad(out string[] missing));
            Assert.IsEmpty(missing);

            Assert.IsTrue(store.TrySave(["  Notepad.exe  ", "notepad", "draft.exe.exe", ""]));
            Assert.IsTrue(new AppExclusions(file).TryLoad(out string[] saved));
            CollectionAssert.AreEqual(new[] { "draft.exe.exe", "Notepad.exe" }, saved);

            File.WriteAllText(file, "[\"Notepad.exe\",null]");
            Assert.IsFalse(new AppExclusions(file).TryLoad(out _));
            File.WriteAllText(file, "{");
            Assert.IsFalse(new AppExclusions(file).TryLoad(out _));
        }
        finally { File.Delete(file); }
    }

    private sealed class ManualClock(DateTimeOffset initial) : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = initial;
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }
}
