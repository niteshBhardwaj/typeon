using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WritingAssistant.Engine;

namespace WritingAssistant.Tests;

[TestClass]
public sealed class LocalMailReviewTests
{
    [TestMethod]
    [DataRow("dispatch-request.eml", MailLabel.NeedsReply)]
    [DataRow("sample-followup.eml", MailLabel.FollowUp)]
    public async Task OpenedMessageProducesATypeOnLabelAndCue(string file, MailLabel label)
    {
        var message = await LocalMailFile.Read(Fixture(file));
        var suggestion = LocalMailReview.Evaluate(message);
        Assert.IsNotNull(suggestion);
        Assert.AreEqual(label, suggestion.Label);
        Assert.IsFalse(string.IsNullOrWhiteSpace(suggestion.Cue));
        if (label == MailLabel.FollowUp)
        {
            Assert.AreEqual("Follow-up on the café samples", message.Subject);
            StringAssert.Contains(message.Body, "Just following up on the café samples from Monday.");
            Assert.IsFalse(message.Body.Contains("unrelated action", StringComparison.Ordinal));
        }
    }

    [TestMethod]
    [DataRow("automated-bulletin.eml")]
    [DataRow("closed-thread.eml")]
    public async Task AutomaticMailAndQuotedRequestsAbstain(string file) =>
        Assert.IsNull(LocalMailReview.Evaluate(await LocalMailFile.Read(Fixture(file))));

    [TestMethod]
    public async Task IndependentDismissalsSurviveReopenStayInProfileAndLeaveOriginalFilesUntouched()
    {
        using var folder = new TestFolder();
        var path = Fixture("dispatch-request.eml");
        var original = await File.ReadAllBytesAsync(path);
        var message = await LocalMailFile.Read(path);
        var followUp = await LocalMailFile.Read(Fixture("sample-followup.eml"));
        var review = new MailReviewDismissals(folder.Path);
        review.Dismiss(message, MailNotice.Cue);
        var reopened = new MailReviewDismissals(folder.Path);
        Assert.IsTrue(reopened.IsDismissed(message, MailNotice.Cue));
        Assert.IsFalse(reopened.IsDismissed(message, MailNotice.Label));
        Assert.IsFalse(reopened.IsDismissed(followUp, MailNotice.Cue));
        reopened.Dismiss(message, MailNotice.Label);
        reopened.Dismiss(message, MailNotice.Label);
        var restored = new MailReviewDismissals(folder.Path);
        Assert.IsTrue(restored.IsDismissed(message, MailNotice.Cue));
        Assert.IsTrue(restored.IsDismissed(message, MailNotice.Label));
        Assert.IsFalse(restored.IsDismissed(followUp, MailNotice.Label));
        var other = new MailReviewDismissals(System.IO.Path.Combine(folder.Path, "another-profile"));
        Assert.IsFalse(other.IsDismissed(message, MailNotice.Cue));
        string unchangedCopy = folder.File("same-message.renamed.eml");
        await File.WriteAllBytesAsync(unchangedCopy, original);
        Assert.IsTrue(restored.IsDismissed(await LocalMailFile.Read(unchangedCopy), MailNotice.Cue));
        await File.AppendAllTextAsync(unchangedCopy, "\nPlease send a revised time.");
        Assert.IsFalse(restored.IsDismissed(await LocalMailFile.Read(unchangedCopy), MailNotice.Cue));
        CollectionAssert.AreEqual(original, await File.ReadAllBytesAsync(path));
        string saved = await File.ReadAllTextAsync(folder.File("mail-dismissals.json"));
        Assert.IsFalse(saved.Contains(message.From, StringComparison.Ordinal));
        Assert.IsFalse(saved.Contains(message.Subject, StringComparison.Ordinal));
        Assert.IsFalse(saved.Contains("12 kits", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task InstructedNoReplyOverridesARequestAndMixedMailIgnoresTextAttachments()
    {
        using var folder = new TestFolder();
        string path = folder.File("mixed.eml");
        await File.WriteAllTextAsync(path, """
            From: Sender <sender@example.test>
            Subject: Schedule only
            Content-Type: multipart/mixed; boundary=one

            --one
            Content-Type: text/plain; charset=utf-8
            Content-Disposition: attachment; filename="note.txt"

            Could you approve the note?
            --one
            Content-Type: text/plain; charset=utf-8
            Content-Transfer-Encoding: base64

            """ + "\n" + Convert.ToBase64String(Encoding.UTF8.GetBytes("Please review the attached plan. No reply needed.")) + "\n--one--\n");
        var message = await LocalMailFile.Read(path);
        Assert.AreEqual("Please review the attached plan. No reply needed.", message.Body);
        Assert.IsNull(LocalMailReview.Evaluate(message));
    }

    [TestMethod]
    [DataRow("Content-Type: text/html", "<p>Please respond.</p>")]
    [DataRow("Content-Type: multipart/encrypted; boundary=one", "--one\nContent-Type: text/plain\n\nPlease respond.\n--one--")]
    [DataRow("Content-Type: multipart/alternative; boundary=one", "--one\nContent-Type: text/plain\n\nPlease respond.")]
    [DataRow("Content-Transfer-Encoding: base64", "bad@bytes")]
    [DataRow("From: other@example.test", "Please respond.")]
    public async Task DamagedOrUnsupportedMessagesCannotProduceLabels(string header, string body)
    {
        using var directory = new TestFolder();
        string path = directory.File("invalid.eml");
        await File.WriteAllTextAsync(path, $"From: sender@example.test\r\n{header}\r\n\r\n{body}");
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => LocalMailFile.Read(path));
    }

    [TestMethod]
    public async Task OversizeFileAndBodyAndCancelledReadFailBeforeEvaluation()
    {
        using var directory = new TestFolder();
        string large = directory.File("large.eml");
        await File.WriteAllBytesAsync(large, new byte[LocalMailFile.FileLimit + 1]);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => LocalMailFile.Read(large));
        string longText = directory.File("long.eml");
        await File.WriteAllTextAsync(longText, "From: sender@example.test\n\n" + new string('a', 65_537));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => LocalMailFile.Read(longText));
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        try
        {
            await LocalMailFile.Read(Fixture("dispatch-request.eml"), cancel.Token);
            Assert.Fail("Expected an open to respect cancellation.");
        }
        catch (OperationCanceledException) { }
    }

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "mail-review", name);

    private sealed class TestFolder : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("typeon-mail-").FullName;
        public string File(string name) => System.IO.Path.Combine(Path, name);
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
