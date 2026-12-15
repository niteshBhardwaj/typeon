using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TypeOn.Preferences;
using TypeOn.Snippets;
using WritingAssistant.Engine;

namespace WritingAssistant.Tests;

[TestClass]
public sealed class SnippetImportTests
{
    private static readonly Snippet Existing = new(new Guid("8d17e2bb-5e59-4444-8563-e5d766e1b75f"), "Existing tag",
        "qa-existing", "Existing note.", 0);
    private static readonly Snippet Protected = new(new Guid("8020e8ee-f99d-401e-bf64-102524e24b51"), "Protected note",
        "qa-protected", "Keep the original.", 0);
    private static readonly string[] ExpectedCodes =
        ["accepted", "accepted", "invalid_snippet", "duplicate_in_file", "invalid_snippet", "accepted", "keyword_exists"];

    [TestMethod]
    public async Task PersonalMixedImportReplaysExactlyAndUndoKeepsExistingAndUnrelatedSnippets()
    {
        using var scratch = new Scratch();
        string path = Path.Combine(scratch.Directory, "snippets", "local.json");
        PreferenceFiles.Save(path, new[] { Existing, Protected });
        var import = await ReadFixture();

        // Multiple callers may retry after a lost response. The lock serializes both decisions and commits.
        var reports = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
            Task.Run(() => new SnippetLibrary(scratch.Directory).ImportPersonal(null, import))));
        var first = reports[0];
        AssertReport(first);
        foreach (var retry in reports.Skip(1))
            AssertSameReport(first, retry);

        var restarted = new SnippetLibrary(scratch.Directory);
        Assert.HasCount(4, restarted.Personal(null));
        AssertSameReport(first, restarted.ImportPersonal(null, import));
        var unrelated = new Snippet(Guid.NewGuid(), "Unrelated", "unrelated", "Keep my later edit.", 0);
        restarted.SavePersonal(null, unrelated);
        Assert.IsTrue(restarted.UndoPersonalImport(null, first.UndoId!.Value));
        CollectionAssert.AreEqual(new[] { Existing, Protected, unrelated }, restarted.Personal(null));
        Assert.IsFalse(restarted.UndoPersonalImport(null, first.UndoId.Value));
    }

    [TestMethod]
    public async Task RollbackDoesNotRemoveAnyEntryIfAnImportedSnippetWasEdited()
    {
        using var scratch = new Scratch();
        var library = new SnippetLibrary(scratch.Directory);
        library.SavePersonal(null, Existing);
        library.SavePersonal(null, Protected);
        var report = library.ImportPersonal(null, await ReadFixture());
        var created = library.Personal(null).Single(item => item.Keyword == "qa-welcome");
        library.SavePersonal(null, created with { Template = "My edited welcome." });

        Assert.IsFalse(new SnippetLibrary(scratch.Directory).UndoPersonalImport(null, report.UndoId!.Value));
        Assert.HasCount(4, library.Personal(null));
        Assert.AreEqual("My edited welcome.", library.Personal(null).Single(item => item.Id == created.Id).Template);
    }

    [TestMethod]
    public async Task ValidRowsSurviveBadShapesAndCapacityRejectsOnlyNewRows()
    {
        var items = Enumerable.Range(0, 99).Select(index =>
            new Snippet(Guid.NewGuid(), "Name " + index, "key" + index, "Template", 0)).ToArray();
        var first = await Parse("""
            {"schemaVersion":1,"snippets":[null,{"name":"Added","keyword":"added","template":"Added"},
              {"name":"Full","keyword":"full","template":"Full"},{"name":"Name 0","keyword":"KEY0","template":"Template"},
              {"name":"Bad \ud800","keyword":"unicode","template":"Invalid escaped Unicode"}]}
            """);
        var (collection, report) = first.Apply(new(items, null), null);
        Assert.HasCount(100, collection.Snippets);
        CollectionAssert.AreEqual(new[] { "invalid_record", "accepted", "collection_full", "accepted", "invalid_record" },
            report.Rows.Select(row => row.Code).ToArray());
        Assert.AreEqual(items[0].Id, report.Rows[3].SnippetId);
        AssertSameReport(report, first.Apply(collection, null).Result);

        await Assert.ThrowsExactlyAsync<InvalidDataException>(async () => await Parse("""{"schemaVersion":2,"snippets":[]}"""));
        using var oversize = new MemoryStream(new byte[SnippetImport.MaximumBytes + 1]);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(async () => await SnippetImport.ReadAsync(oversize, CancellationToken.None));
        using var invalidUtf8 = new MemoryStream([0xff]);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(async () => await SnippetImport.ReadAsync(invalidUtf8, CancellationToken.None));
    }

    [TestMethod]
    public async Task SharedImportEnforcesRolesAndReplaysAcrossRestartWithoutChangingOtherGroups()
    {
        using var scratch = new Scratch();
        using var http = new HttpClient();
        var library = new SnippetLibrary(scratch.Directory);
        var batch = await ReadFixture();
        SnippetImportResult imported;
        Snippet before;
        await using (var service = await StartService(scratch.Directory))
        {
            var editor = Account(service, "writer");
            before = await library.Publish(editor, Key("writer"), "alpha", Existing, CancellationToken.None);
            await library.Publish(editor, Key("writer"), "alpha", Protected, CancellationToken.None);
            await library.Publish(Account(service, "other"), Key("other"), "beta", Protected, CancellationToken.None);

            Assert.AreEqual(HttpStatusCode.Unauthorized, await Post(http, service, "writer", "alpha", Key("reader"), batch.FileBytes));
            Assert.AreEqual(HttpStatusCode.Forbidden, await Post(http, service, "reader", "alpha", Key("reader"), batch.FileBytes));
            Assert.AreEqual(HttpStatusCode.NotFound, await Post(http, service, "other", "alpha", Key("other"), batch.FileBytes));
            Assert.AreEqual(HttpStatusCode.BadRequest, await Post(http, service, "writer", "alpha", Key("writer"), "{"u8.ToArray()));
            Assert.AreEqual(HttpStatusCode.RequestEntityTooLarge, await Post(http, service, "writer", "alpha", Key("writer"),
                new byte[SnippetImport.MaximumBytes + 1]));
            Assert.HasCount(2, (await library.ReadShared(editor, Key("writer"), CancellationToken.None)).Groups.Single().Snippets);

            imported = await library.ImportShared(editor, Key("writer"), "alpha", batch, CancellationToken.None);
            AssertReport(imported);
            Assert.AreEqual(before.Id, imported.Rows[5].SnippetId);
        }
        await using (var service = await StartService(scratch.Directory))
        {
            var editor = Account(service, "writer");
            var retry = await library.ImportShared(editor, Key("writer"), "alpha", batch, CancellationToken.None);
            AssertSameReport(imported, retry);
            Assert.HasCount(4, (await library.ReadShared(Account(service, "reader"), Key("reader"), CancellationToken.None)).Groups.Single().Snippets);
            var other = (await library.ReadShared(Account(service, "other"), Key("other"), CancellationToken.None)).Groups.Single();
            Assert.AreEqual("beta", other.Id);
            Assert.AreEqual("Keep the original.", other.Snippets.Single().Template);
            Assert.IsFalse(await library.UndoSharedImport(Account(service, "second"), Key("second"), "alpha",
                imported.UndoId!.Value, CancellationToken.None));
            Assert.IsTrue(await library.UndoSharedImport(editor, Key("writer"), "alpha", imported.UndoId.Value, CancellationToken.None));
            var saved = (await library.ReadShared(editor, Key("writer"), CancellationToken.None)).Groups.Single().Snippets;
            CollectionAssert.AreEqual(new[] { Existing with { Version = 1 }, Protected with { Version = 1 } }, saved);
        }
    }

    [TestMethod]
    public async Task StaleSharedEditAndDuplicateKeywordPreserveTheOtherEditorsVersion()
    {
        using var scratch = new Scratch();
        await using var service = await StartService(scratch.Directory);
        var library = new SnippetLibrary(scratch.Directory);
        var first = Account(service, "writer");
        var second = Account(service, "second");
        var token = CancellationToken.None;
        var original = await library.Publish(first, Key("writer"), "alpha", Existing, token);
        var updated = await library.Publish(second, Key("second"), "alpha", original with { Template = "New wording." }, token);
        Assert.AreEqual(original.Version + 1, updated.Version);
        foreach (var draft in new[] { original with { Template = "Stale wording." },
                     Protected with { Keyword = original.Keyword.ToUpperInvariant() } })
        {
            var error = await Assert.ThrowsExactlyAsync<HttpRequestException>(() =>
                library.Publish(first, Key("writer"), "alpha", draft, token));
            Assert.AreEqual(HttpStatusCode.Conflict, error.StatusCode);
        }
        var current = (await library.ReadShared(first, Key("writer"), token)).Groups.Single().Snippets.Single();
        Assert.AreEqual(updated, current);
        var retried = await library.Publish(first, Key("writer"), "alpha", current with { Name = "Reviewed" }, token);
        Assert.AreEqual(updated.Template, retried.Template);
        Assert.AreEqual(updated.Version + 1, retried.Version);
    }

    private static void AssertReport(SnippetImportResult result)
    {
        Assert.IsNotNull(result.UndoId);
        CollectionAssert.AreEqual(ExpectedCodes, result.Rows.Select(row => row.Code).ToArray());
        CollectionAssert.AreEqual(Enumerable.Range(1, 7).ToArray(), result.Rows.Select(row => row.Row).ToArray());
        Assert.AreEqual(3, result.Rows.Count(row => row.Accepted));
        Assert.AreEqual(Existing.Id, result.Rows[5].SnippetId);
    }

    private static void AssertSameReport(SnippetImportResult first, SnippetImportResult retry)
    {
        Assert.AreEqual(first.UndoId, retry.UndoId);
        CollectionAssert.AreEqual(first.Rows, retry.Rows);
    }

    private static async Task<SnippetImport> ReadFixture()
    {
        await using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "snippet-import.json"));
        return await SnippetImport.ReadAsync(file, CancellationToken.None);
    }

    private static async Task<SnippetImport> Parse(string json)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        return await SnippetImport.ReadAsync(stream, CancellationToken.None);
    }

    private static string Key(string id) => id.PadRight(43, 'x');

    private static async Task<WebApplication> StartService(string directory)
    {
        string[] accounts = ["writer", "reader", "other", "second"];
        string[] options =
        [
            "--urls=http://127.0.0.1:0", "--DataDirectory=" + directory, "--Logging:LogLevel:Default=Warning",
            "--SnippetGroups:alpha:Members:writer=editor", "--SnippetGroups:alpha:Members:reader=reader",
            "--SnippetGroups:alpha:Members:second=editor", "--SnippetGroups:beta:Members:other=editor",
            .. accounts.Select(id => "--AccountKeys:" + id + "=" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Key(id))))),
        ];
        var service = SyncService.Build(options);
        await service.StartAsync();
        return service;
    }

    private static PreferenceAccount Account(WebApplication service, string id) =>
        PreferenceAccount.Create(service.Urls.Single(), id);

    private static async Task<HttpStatusCode> Post(HttpClient http, WebApplication service, string account, string group,
        string key, ReadOnlyMemory<byte> body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{service.Urls.Single()}/v1/snippets/{account}/{group}/imports");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Content = new ReadOnlyMemoryContent(body);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var response = await http.SendAsync(request);
        return response.StatusCode;
    }

    private sealed class Scratch : IDisposable
    {
        public string Directory { get; } = System.IO.Directory.CreateTempSubdirectory("typeon-import-tests-").FullName;
        public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);
    }
}
