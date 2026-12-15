using Microsoft.VisualStudio.TestTools.UnitTesting;
using TypeOn.Preferences;

namespace WritingAssistant.Tests;

[TestClass]
public sealed class ManagedPolicyTests
{
    private static readonly PreferenceAccount Work = PreferenceAccount.Create("https://work.example", "writer");
    private static readonly ManagedDevice Device = new(ClientDeployment.Managed, Work.Endpoint, ["excel.exe"], true);
    private static readonly ManagedPolicy Standard = new("writer", ["standard"], ClientDeployment.Managed, ["notepad.exe"],
        ManagedFeature.Rewrite | ManagedFeature.Authorship | ManagedFeature.WorkspaceAgents, 30);

    [TestMethod]
    public void RepeatedDeviceAndAccountChecksDoNotAllocate()
    {
        var access = new ManagedAccess(Device, Work, new LeaseClock());
        access.SetPolicy(Standard, 0);
        Assert.IsTrue(access.CanReadApp("fixture"));
        long before = GC.GetAllocatedBytesForCurrentThread();
        int allowed = 0;
        for (int i = 0; i < 1000; i++)
        {
            if (access.CanReadApp("fixture")) allowed++;
            if (access.CanReadApp("EXCEL")) allowed++;
            if (access.CanReadApp("Notepad")) allowed++;
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.AreEqual(1000, allowed);
        Assert.AreEqual(0L, allocated);
    }

    [TestMethod]
    public void EnrolledDeviceRequiresTheAuthorizedWorkAccountAndCentralInstall()
    {
        var clock = new LeaseClock();
        Assert.IsFalse(new ManagedAccess(Device, null, clock).CanCheck);
        var personal = new ManagedAccess(Device, PreferenceAccount.Create("https://personal.example", "writer"), clock);
        Assert.IsFalse(personal.CanFetch);
        Assert.IsFalse(personal.CanCheck);
        var copy = new ManagedAccess(Device with { CentralInstall = false }, Work, clock);
        Assert.IsFalse(copy.CanCheck);
        Assert.IsFalse(copy.CanFetch);
        var access = new ManagedAccess(Device, Work, clock);
        Assert.IsTrue(access.CanFetch);
        Assert.IsFalse(access.CanCheck);
        access.SetPolicy(Standard, 0);
        Assert.IsTrue(access.CanCheck);
        Assert.IsFalse(access.CanReadApp("EXCEL"));
        Assert.IsFalse(access.CanReadApp("notepad"));
        Assert.IsTrue(access.CanReadApp("fixture"));
        Assert.IsTrue(access.Allows(ManagedFeature.Ai));
        Assert.IsFalse(access.Allows(ManagedFeature.Rewrite));
        Assert.IsFalse(access.Allows(ManagedFeature.Authorship));
        Assert.IsFalse(access.Allows(ManagedFeature.WorkspaceAgents));
    }

    [TestMethod]
    public void WorkLeaseExpiresAtTheOriginalMonotonicDeadlineAndCannotCrossAccounts()
    {
        var clock = new LeaseClock();
        var access = new ManagedAccess(Device, Work, clock);
        access.SetPolicy(Standard, 0);
        clock.Seconds = 29;
        clock.Wall = DateTimeOffset.UnixEpoch.AddDays(-3);
        Assert.IsTrue(access.CanCheck);
        var second = new ManagedAccess(Device, Work with { Id = "other" }, clock);
        Assert.IsFalse(second.CanCheck);
        Assert.ThrowsExactly<InvalidDataException>(() => second.SetPolicy(Standard, clock.GetTimestamp()));
        clock.Seconds = 30;
        Assert.IsFalse(access.CanCheck);
        Assert.IsFalse(access.CanReadApp("fixture"));
        Assert.IsFalse(access.Allows(ManagedFeature.Ai));
        access.SetPolicy(Standard, 0);
        Assert.IsFalse(access.CanCheck, "A delayed response cannot restart its own lease.");
        access.SetPolicy(Standard, clock.GetTimestamp());
        Assert.IsTrue(access.CanCheck);
        access.SetPolicy(null, clock.GetTimestamp());
        Assert.IsFalse(access.CanCheck);
    }

    [TestMethod]
    public void SelfInstalledWorkClientsHonorAllThreeDeploymentStates()
    {
        var clock = new LeaseClock();
        var access = new ManagedAccess(ManagedDevice.Available, Work, clock);
        Assert.IsFalse(access.CanCheck);
        access.SetPolicy(Standard with { Deployment = ClientDeployment.Available }, 0);
        Assert.IsTrue(access.CanCheck);
        access.SetPolicy(Standard, 0);
        Assert.IsFalse(access.CanCheck);
        access.SetPolicy(Standard with { Deployment = ClientDeployment.Blocked }, 0);
        Assert.IsFalse(access.CanCheck);
        var personal = new ManagedAccess(ManagedDevice.Available, Work with { Id = "other" }, clock);
        personal.SetPolicy(null, 0);
        Assert.IsTrue(personal.CanCheck);
        Assert.IsTrue(new ManagedAccess(ManagedDevice.Available, null, clock).CanCheck);
        Assert.IsFalse(new ManagedAccess(ManagedDevice.Blocked, Work, clock).CanCheck);
    }

    internal sealed class LeaseClock : TimeProvider
    {
        public long Seconds;
        public DateTimeOffset Wall = DateTimeOffset.UnixEpoch;
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Seconds;
        public override DateTimeOffset GetUtcNow() => Wall;
    }
}

public sealed partial class InferenceTests
{
    [TestMethod]
    public async Task WorkLeaseSurvivesIsolatedServiceOutageUntilDeadlineAndThenDeniesCapture()
    {
        await using var test = await Fixture.Start(extraSettings:
        [
            "--ManagedPolicy:Groups:editors:ExcludedApps=notepad.exe",
            "--ManagedPolicy:Accounts:writer=editors",
            "--ManagedPolicy:LifetimeSeconds=30",
        ]);
        var account = test.Account("writer");
        var clock = new ManagedPolicyTests.LeaseClock();
        var access = new ManagedAccess(new(ClientDeployment.Managed, account.Endpoint, [], true), account, clock);
        var client = new ManagedPolicyClient();
        access.SetPolicy(await client.Read(account, test.Key("writer")), clock.GetTimestamp());
        Assert.IsTrue(access.CanReadApp("fixture"));
        Assert.IsFalse(access.CanReadApp("notepad"));

        await test.StopGateway();
        clock.Seconds = 29;
        await Assert.ThrowsExactlyAsync<HttpRequestException>(async () => await client.Read(account, test.Key("writer")));
        Assert.IsTrue(access.CanReadApp("fixture"));
        clock.Seconds = 30;
        Assert.IsFalse(access.CanReadApp("fixture"));
        Assert.IsFalse(new ManagedAccess(new(ClientDeployment.Managed, account.Endpoint, [], true), account, clock).CanCheck);
    }

    [TestMethod]
    public async Task ManagedServiceAuthenticatesGroupPolicyAndEnforcesIndependentInferenceFlags()
    {
        await using var test = await Fixture.Start(extraSettings:
        [
            "--ManagedPolicy:Groups:base:ExcludedApps=excel.exe",
            "--ManagedPolicy:Groups:editing:Deployment=Managed",
            "--ManagedPolicy:Groups:editing:ExcludedApps=notepad.exe",
            "--ManagedPolicy:Groups:editing:Disabled=Rewrite,Authorship,WorkspaceAgents",
            "--ManagedPolicy:Groups:support:Disabled=Ai",
            "--ManagedPolicy:Groups:support:ExcludedApps=slack.exe",
            "--ManagedPolicy:Accounts:writer=base,editing",
            "--ManagedPolicy:Accounts:other=support",
            "--Inference:Accounts:denied=both",
        ]);
        var client = new ManagedPolicyClient();
        Assert.IsNull(await client.Read(test.Account("writer"), test.Key("other")));
        Assert.IsNull(await client.Read(test.Account("denied"), test.Key("denied")));
        var writer = await client.Read(test.Account("writer"), test.Key("writer"));
        var other = await client.Read(test.Account("other"), test.Key("other"));
        Assert.IsNotNull(writer);
        Assert.IsNotNull(other);
        CollectionAssert.AreEquivalent(new[] { "excel.exe", "notepad.exe" }, writer.ExcludedApps);
        CollectionAssert.AreEqual(new[] { "slack.exe" }, other.ExcludedApps);
        Assert.AreEqual(ClientDeployment.Managed, writer.Deployment);
        Assert.AreEqual(ClientDeployment.Available, other.Deployment);

        Assert.AreEqual(403, (await test.Open("writer", test.Lease(Request()))).Status);
        Assert.AreEqual(403, (await test.Open("other", test.Lease(Request()))).Status);
        Assert.AreEqual(403, (await test.Open("other", test.Lease(Request(operation: "chat")))).Status);
        Assert.IsEmpty(test.Calls);
        Assert.AreEqual(200, (await test.Fresh("writer", Request(operation: "chat"))).Status);
        Assert.AreEqual(200, (await test.Fresh("denied", Request())).Status);
        Assert.HasCount(2, test.Calls);
    }
}
