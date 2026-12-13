using Microsoft.VisualStudio.TestTools.UnitTesting;
using WritingAssistant.Badge;

namespace WritingAssistant.Tests;

[TestClass]
public sealed class TrayRegistrationTests
{
    [TestMethod]
    public void LateExplorerRecoveryStopsPollingAndResetsDelay()
    {
        var tray = new TrayRegistration();
        foreach (int seconds in new[] { 1, 2, 4, 8, 16, 32 })
            Assert.AreEqual(TimeSpan.FromSeconds(seconds), tray.RecordAttempt(false));
        for (int minute = 0; minute < 1440; minute++)
            Assert.AreEqual(TimeSpan.FromMinutes(1), tray.RecordAttempt(false));
        Assert.IsFalse(tray.IsRegistered);
        Assert.IsNull(tray.RecordAttempt(true));
        Assert.IsTrue(tray.IsRegistered);
        Assert.AreEqual(TimeSpan.FromSeconds(1), tray.RecordAttempt(false));
        Assert.IsFalse(tray.IsRegistered);
    }

    [TestMethod]
    public void TaskbarRecreationRestartsRetriesEvenDuringBackoff()
    {
        var tray = new TrayRegistration();
        for (int i = 0; i < 10; i++)
            tray.RecordAttempt(false);
        Assert.AreEqual(TimeSpan.FromSeconds(1), tray.RecordAttempt(false, shellRestarted: true));
        Assert.AreEqual(TimeSpan.FromSeconds(2), tray.RecordAttempt(false));
        Assert.IsNull(tray.RecordAttempt(true, shellRestarted: true));
        Assert.IsNull(tray.RecordAttempt(true, shellRestarted: true));
        Assert.IsTrue(tray.IsRegistered);
    }
}
