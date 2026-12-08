using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TypeOn.Preferences;

namespace WritingAssistant.Tests;

[TestClass]
public sealed class SharedDraftTests
{
    [TestMethod]
    [DoNotParallelize]
    public async Task EnforcesRolesAndIsolatesGroupsThroughTheRealApi()
    {
        string data = Directory.CreateTempSubdirectory("typeon-shared-draft-access-").FullName;
        try
        {
            await using var service = await Start(data);
            var owner = Client(service, "owner");
            var viewer = Client(service, "viewer");
            var commenter = Client(service, "commenter");
            var editor = Client(service, "editor");
            var outsider = Client(service, "outsider");
            var token = CancellationToken.None;
            var created = await owner.Publish(new("Synthetic draft", "Original"), token);
            Guid id = created.Info.Id;
            Assert.AreEqual(DraftAccess.Owner, (await owner.List(token)).Single().Access);

            Assert.IsEmpty(await viewer.List(token));
            await Reject(HttpStatusCode.NotFound, () => viewer.Read(id, token));
            await Reject(HttpStatusCode.Unauthorized, () => Client(service, "owner", "viewer").Read(id, token));
            await Reject(HttpStatusCode.NotFound, () => owner.SetAccess(id, new("outsider", DraftAccess.View), token));
            Assert.IsEmpty(await outsider.List(token));
            await Reject(HttpStatusCode.NotFound, () => outsider.Read(id, token));
            await Reject(HttpStatusCode.NotFound, () => outsider.Save(id, new(1, "Cross group"), token));

            await owner.SetAccess(id, new("viewer", DraftAccess.View), token);
            await owner.SetAccess(id, new("commenter", DraftAccess.Comment), token);
            await owner.SetAccess(id, new("editor", DraftAccess.Edit), token);
            Assert.AreEqual(DraftAccess.View, (await viewer.List(token)).Single().Access);
            Assert.AreEqual("Original", (await viewer.Read(id, token)).Text);
            Assert.IsEmpty((await viewer.Read(id, token)).Grants);
            await Reject(HttpStatusCode.Forbidden, () => viewer.Comment(id, new(1, "Blocked"), token));
            await Reject(HttpStatusCode.Forbidden, () => viewer.Save(id, new(1, "Blocked"), token));
            await Reject(HttpStatusCode.Forbidden, () => commenter.Save(id, new(1, "Blocked"), token));
            await Reject(HttpStatusCode.Forbidden, () => editor.SetAccess(id, new("viewer", DraftAccess.Edit), token));

            var commented = await commenter.Comment(id, new(1, "Comment on the first revision"), token);
            Assert.AreEqual(1L, commented.Comments.Single().Revision);
            var saved = await editor.Save(id, new(1, "Updated"), token);
            Assert.AreEqual(2L, saved.Info.Revision);
            Assert.AreEqual("Updated", (await owner.Read(id, token)).Text);
            await Reject(HttpStatusCode.Conflict, () => commenter.Comment(id, new(1, "Stale comment"), token));

            await owner.SetAccess(id, new("editor", null), token);
            Assert.IsEmpty(await editor.List(token));
            await Reject(HttpStatusCode.NotFound, () => editor.Read(id, token));
            await Reject(HttpStatusCode.NotFound, () => editor.Save(id, new(2, "Revoked"), token));
            await Reject(HttpStatusCode.NotFound, () => editor.Comment(id, new(2, "Revoked"), token));
            await Reject(HttpStatusCode.NotFound, () => editor.SetAccess(id, new("viewer", null), token));
        }
        finally { Directory.Delete(data, recursive: true); }
    }

    [TestMethod]
    [DoNotParallelize]
    public async Task PreservesOneConcurrentRevisionAndOtherChangesAcrossRestart()
    {
        string data = Directory.CreateTempSubdirectory("typeon-shared-draft-restart-").FullName;
        try
        {
            var token = CancellationToken.None;
            Guid id;
            string expected;
            await using (var service = await Start(data))
            {
                var owner = Client(service, "owner");
                var editor = Client(service, "editor");
                id = (await owner.Publish(new("Concurrent draft", "Original"), token)).Info.Id;
                await owner.SetAccess(id, new("editor", DraftAccess.Edit), token);
                await owner.SetAccess(id, new("commenter", DraftAccess.Comment), token);
                var edits = await Task.WhenAll(TryEdit(owner, "First"), TryEdit(editor, "Second"));
                expected = edits.OfType<SharedDraft>().Single().Text;
                Assert.AreEqual(2L, (await owner.Read(id, token)).Info.Revision);

                await Task.WhenAll(
                    Client(service, "commenter").Comment(id, new(2, "Comment during sharing update"), token),
                    owner.SetAccess(id, new("viewer", DraftAccess.View), token),
                    owner.SetAccess(id, new("editor", null), token));

                async Task<SharedDraft?> TryEdit(SharedDraftClient client, string text)
                {
                    try { return await client.Save(id, new(1, text), token); }
                    catch (SharedDraftException error) when (error.StatusCode == HttpStatusCode.Conflict) { return null; }
                }
            }

            await using var restarted = await Start(data);
            var persisted = await Client(restarted, "owner").Read(id, token);
            Assert.AreEqual(expected, persisted.Text);
            Assert.AreEqual(2L, persisted.Info.Revision);
            Assert.AreEqual("Comment during sharing update", persisted.Comments.Single().Text);
            Assert.AreEqual(2L, persisted.Comments.Single().Revision);
            Assert.HasCount(2, persisted.Grants);
            Assert.AreEqual(DraftAccess.View, (await Client(restarted, "viewer").Read(id, token)).Info.Access);
            Assert.IsEmpty(await Client(restarted, "editor").List(token));
        }
        finally { Directory.Delete(data, recursive: true); }
    }

    private static async Task Reject(HttpStatusCode status, Func<Task> request)
    {
        var error = await Assert.ThrowsExactlyAsync<SharedDraftException>(request);
        Assert.AreEqual(status, error.StatusCode);
    }

    private static SharedDraftClient Client(WebApplication service, string account, string? keyFor = null) =>
        new(PreferenceAccount.Create(service.Urls.Single(), account), Key(keyFor ?? account));

    private static string Key(string account) => account.PadRight(43, 's');

    private static async Task<WebApplication> Start(string data)
    {
        var arguments = new List<string>
        {
            "--urls=http://127.0.0.1:0", $"--DataDirectory={data}", "--Logging:LogLevel:Default=Warning"
        };
        foreach (string account in new[] { "owner", "viewer", "commenter", "editor", "outsider" })
        {
            string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Key(account))));
            string group = account == "outsider" ? "outside" : "writing";
            arguments.Add($"--AccountKeys:{account}={hash}");
            arguments.Add($"--DraftSharing:Accounts:{account}={group}");
        }

        var service = SyncService.Build(arguments.ToArray());
        await service.StartAsync();
        return service;
    }
}
