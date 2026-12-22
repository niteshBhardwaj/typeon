using System.Collections.Concurrent;
using System.Drawing;
using System.Threading.Channels;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TypeOn.Preferences;
using WritingAssistant.Focus;

namespace WritingAssistant.Tests;

[TestClass]
public sealed class FocusMonitorTests
{
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(5);
    private const int OwnProcess = 100;

    [TestMethod]
    public async Task ComposerDiscoveryRetriesOnceAndRechecksProtection()
    {
        foreach (var outcome in new[] { "ready", "protected", "missing", "other-app" })
        {
            var field = new Field(200, "draft", "We was ready.") { IsProtected = outcome == "protected" };
            int attempts = 0;
            var source = new Source(field, outcome == "other-app" ? "drafts" : "T3 Code (Beta)", 201)
            {
                FieldAvailable = () => Interlocked.Increment(ref attempts) > 1 && outcome != "missing"
            };
            var events = Channel.CreateUnbounded<FocusObservation>();
            using var monitor = Open(source, events, (_, _) => { });
            monitor.Configure(true, []);
            await Expect(events, FocusState.Unavailable);
            if (outcome != "other-app")
                await Expect(events, outcome switch
                {
                    "ready" => FocusState.Captured,
                    "protected" => FocusState.Protected,
                    _ => FocusState.Unavailable
                });
            if (outcome != "ready")
            {
                await Task.Delay(350, TestContext.CancellationToken);
                Assert.AreEqual(outcome == "other-app" ? 1 : 2, Volatile.Read(ref attempts));
                Assert.AreEqual(0, field.PrepareCalls);
            }
            Assert.AreEqual(outcome == "ready" ? 1 : 0, field.ReadCalls);
        }
    }

    [TestMethod]
    public async Task InitialFocusRetriesMissingIdentityOnceWithoutReadingAnUnverifiedField()
    {
        foreach (bool recovers in new[] { true, false })
        {
            int attempts = 0;
            var field = new Field(200, "draft", "We was ready.")
            {
                IdentityAvailable = () => Interlocked.Increment(ref attempts) > 1 && recovers
            };
            var source = new Source(field, "drafts", 201);
            var events = Channel.CreateUnbounded<FocusObservation>();
            using var monitor = Open(source, events, (_, _) => { });
            monitor.Configure(true, []);
            await Expect(events, FocusState.NoEditableField);
            await Expect(events, recovers ? FocusState.Captured : FocusState.NoEditableField);
            if (!recovers)
            {
                await Task.Delay(350, TestContext.CancellationToken);
                Assert.AreEqual(2, Volatile.Read(ref attempts));
            }
            Assert.AreEqual(recovers ? 1 : 0, field.ReadCalls);
        }
    }

    [TestMethod]
    public async Task AppliedRewriteRecapturesUndoEvenIfProviderOmitsTextEvent()
    {
        const string original = "We was ready in order to go.";
        string text = "We were ready to go.";
        var field = new Field(200, "draft", "") { ReadOverride = () => Volatile.Read(ref text) };
        var source = new Source(field, "drafts", 201);
        var events = Channel.CreateUnbounded<FocusObservation>();
        using var monitor = Open(source, events, (_, _) => { });
        monitor.Configure(true, []);
        var first = await Expect(events, FocusState.Captured);
        Assert.AreEqual(text, first.Paragraph?.Text);

        monitor.NotifyEditApplied();
        Volatile.Write(ref text, original);
        var restored = await Expect(events, FocusState.Captured);
        Assert.AreEqual(original, restored.Paragraph?.Text);
        Assert.IsGreaterThan(first.Revision, restored.Revision);
        Assert.AreEqual(2, field.ReadCalls);
    }

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    [DataRow("chrome")]
    [DataRow("msedge")]
    public async Task BrowserUsesComposerOnlyForVerifiedMultilineWebFields(string browser)
    {
        int reads = 0;
        var editor = new PreparedParagraph(() => { reads++; return "\u200B\n"; });
        var field = new Field(200, "body", "fallback") { Composer = editor };
        var source = new Source(field, browser, 201) { DocumentHosts = ["mail.google.com"] };
        var events = Channel.CreateUnbounded<FocusObservation>();
        using var monitor = Open(source, events);
        monitor.Configure(true, []);
        var body = (await Expect(events, FocusState.Captured)).Paragraph!;
        Assert.IsTrue(body.IsGmailComposer);
        Assert.IsTrue(DraftInsertion.IsCandidate(body));
        Assert.AreEqual(1, reads);

        source.DocumentHosts = null;
        source.Focus(field, browser, 201);
        var fallback = (await Expect(events, FocusState.Captured)).Paragraph!;
        Assert.IsFalse(fallback.UsesComposerPaste);
        Assert.AreEqual("fallback", fallback.Text);

        source.DocumentHosts = ["mail.google.com"];
        source.Focus(new Field(200, "recipient", "private") { Composer = editor, BrowserDraft = false }, browser, 201);
        await Expect(events, FocusState.Protected);
        source.Focus(new Field(200, "secret", "private") { Composer = editor, IsProtected = true }, browser, 201);
        await Expect(events, FocusState.Protected);
        Assert.AreEqual(1, reads);
    }

    [TestMethod]
    public async Task LargeComposerPublishesOnlyTheActiveParagraphAndFallsBackForUnverifiedOffsets()
    {
        string prefix = string.Concat(Enumerable.Repeat("Other writing.\r\n", 390));
        const string current = "We was ready.";
        string draft = prefix + current;
        int reads = 0;
        var composer = new PreparedParagraph(() => { reads++; return draft; },
            SelectionOffsets: value => value == draft ? (draft.Length, draft.Length) : null);
        var field = new Field(200, "composer", "fallback") { Composer = composer };
        var source = new Source(field, "T3 Code (Beta)", 201);
        var events = Channel.CreateUnbounded<FocusObservation>();
        using var monitor = Open(source, events);
        monitor.Configure(true, []);

        var live = (await Expect(events, FocusState.Captured)).Paragraph!;
        Assert.AreEqual(current, live.Text);
        Assert.AreEqual(prefix.Length, live.Excerpt?.Start);
        Assert.IsTrue(live.UsesComposerPaste);
        Assert.AreEqual(0, field.ReadCalls);

        source.Focus(new Field(200, "private", "hidden") { Composer = composer, IsProtected = true }, "T3 Code", 201);
        await Expect(events, FocusState.Protected);
        Assert.AreEqual(1, reads);

        source.Focus(field, "other", 201);
        var other = (await Expect(events, FocusState.Captured)).Paragraph!;
        Assert.IsFalse(other.UsesComposerPaste);
        Assert.AreEqual("fallback", other.Text);
        Assert.AreEqual(1, reads);

        source.Focus(new Field(200, "ambiguous", "fallback") { Composer = new(() => draft) }, "T3 Code", 201);
        var ambiguous = (await Expect(events, FocusState.Captured)).Paragraph!;
        Assert.IsFalse(ambiguous.UsesComposerPaste);
        Assert.AreEqual("fallback", ambiguous.Text);
    }

    [TestMethod]
    public async Task DraftsAreFollowedAndRejectedTargetsNeverReachTheProviderRead()
    {
        var draftA = new Field(200, "draft-a", "Synthetic draft A.");
        var draftB = new Field(200, "draft-b", "Synthetic draft B.");
        var password = new Field(200, "password", "Synthetic password.") { IsProtected = true };
        var own = new Field(OwnProcess, "typeon-sample", "Synthetic TypeOn text.");
        var excluded = new Field(300, "excluded-draft", "Synthetic excluded text.");
        var word = new Field(600, "word-draft", "Synthetic Word text.");
        var unknown = new Field(400, "unknown-draft", "Synthetic unknown text.") { IsProtected = null };
        var readOnly = new Field(500, "read-only", "Synthetic read-only text.") { Writable = false };
        var source = new Source(draftA, "drafts", 201);
        var events = Channel.CreateUnbounded<FocusObservation>();
        var attempts = new ConcurrentQueue<FieldIdentity>();
        using var monitor = Open(source, events, (_, field) => attempts.Enqueue(field));
        monitor.Configure(true, [" Blocked.EXE "]);

        FocusObservation first = await Expect(events, FocusState.Captured);
        Assert.AreEqual(new FieldIdentity(new(201, 200), "draft-a"), first.Paragraph?.Field);
        Assert.AreEqual("Synthetic draft A.", first.Paragraph?.Text);

        source.Focus(draftB, "drafts", 201);
        FocusObservation second = await Expect(events, FocusState.Captured);
        Assert.AreEqual(new FieldIdentity(new(201, 200), "draft-b"), second.Paragraph?.Field);
        Assert.AreEqual("Synthetic draft B.", second.Paragraph?.Text);
        Assert.IsGreaterThan(first.Revision, second.Revision);

        source.Focus(password, "drafts", 201);
        await Expect(events, FocusState.Protected);
        Assert.IsNull(source.Watched);

        int lookups = source.FieldLookups;
        source.Focus(excluded, "blocked", 301);
        await Expect(events, FocusState.Excluded);
        source.Focus(own, "typeon", 101);
        await Expect(events, FocusState.SelfOwned);
        source.Focus(word, "WINWORD", 601);
        await Expect(events, FocusState.Delegated);
        Assert.AreEqual(lookups, source.FieldLookups, "Excluded, self-owned and delegated processes must be skipped before lookup.");

        source.Focus(unknown, "unknown", 401);
        await Expect(events, FocusState.Unavailable);
        source.Focus(readOnly, "readonly", 501);
        await Expect(events, FocusState.NoEditableField);
        monitor.Configure(false, []);
        await Expect(events, FocusState.Disabled);

        CollectionAssert.AreEqual(new[] { "draft-a", "draft-b" }, attempts.Select(field => field.RuntimeId).ToArray());
        CollectionAssert.AreEqual(new[] { "draft-a", "draft-b" }, source.Watches.ToArray());
        Assert.AreEqual(1, draftA.ReadCalls);
        Assert.AreEqual(1, draftB.ReadCalls);
        foreach (Field rejected in new[] { password, excluded, own, unknown, readOnly, word })
            Assert.AreEqual(0, rejected.ReadCalls, rejected.Id);
        foreach (Field rejected in new[] { password, excluded, own, unknown, word })
            Assert.AreEqual(0, rejected.PrepareCalls, rejected.Id);
        Assert.AreEqual(0, excluded.PasswordChecks);
        Assert.AreEqual(0, own.PasswordChecks);
        Assert.AreEqual(ApartmentState.MTA, source.WorkerApartment);
        TestContext.WriteLine("Draft A → draft B produced two distinct identities and two provider reads.");
        TestContext.WriteLine("Password, excluded, TypeOn-owned, unknown, and read-only fields produced zero provider reads.");
    }

    [TestMethod]
    public async Task SlowSelectionProviderDoesNotHoldTheRevisionLockOrPublishStaleText()
    {
        var source = new Source(new Field(200, "draft", "First draft."), "editor", 201);
        var observations = Channel.CreateUnbounded<FocusObservation>();
        using var monitor = Open(source, observations);
        monitor.Configure(true, []);
        var initial = await Expect(observations, FocusState.Captured);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var pending = monitor.CaptureSelectionAsync(initial.Revision, () => true, CancellationToken.None, () =>
        {
            started.SetResult();
            if (!release.Wait(TimeSpan.FromSeconds(5), TestContext.CancellationToken))
                Assert.Fail("The provider was still blocked after five seconds.");
            return new(initial.Paragraph!, 0, 5, true, true);
        });
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.CancellationToken);
            await Task.Run(() => monitor.Configure(false, []), TestContext.CancellationToken)
                .WaitAsync(TimeSpan.FromSeconds(2), TestContext.CancellationToken);
        }
        finally { release.Set(); }
        Assert.IsNull(await pending);
    }

    [TestMethod]
    public async Task SelectionCaptureRejectsCancelledOrDeniedReadsAndHandlesProviderFailure()
    {
        var source = new Source(new Field(200, "draft", "First draft."), "editor", 201);
        var observations = Channel.CreateUnbounded<FocusObservation>();
        using var monitor = Open(source, observations);
        monitor.Configure(true, []);
        var initial = await Expect(observations, FocusState.Captured);
        int reads = 0;
        RewriteSelection Read()
        {
            reads++;
            return new(initial.Paragraph!, 0, 5, true, true);
        }
        Assert.IsNull(await monitor.CaptureSelectionAsync(initial.Revision, () => false, CancellationToken.None, Read));
        Assert.IsNull(await monitor.CaptureSelectionAsync(initial.Revision, () => true, new CancellationToken(true), Read));
        Assert.AreEqual(0, reads);
        Assert.IsNull(await monitor.CaptureSelectionAsync(initial.Revision, () => true, CancellationToken.None,
            () => throw new InvalidOperationException("Editor closed")));
        Assert.IsNull(await monitor.CaptureSelectionAsync(initial.Revision, () => reads == 0, CancellationToken.None, Read));
        Assert.AreEqual(1, reads);
        var result = await monitor.CaptureSelectionAsync(initial.Revision, () => true, CancellationToken.None, Read);
        Assert.AreEqual("First", result?.Passage);
    }

    [TestMethod]
    public async Task ChatCapturePrefersSelectionAndLimitsFallbackAfterFocusRestoration()
    {
        var observations = Channel.CreateUnbounded<FocusObservation>();
        using var monitor = Open(new Source(new Field(200, "draft", "First draft."), "editor", 201), observations);
        monitor.Configure(true, []);
        var initial = await Expect(observations, FocusState.Captured);
        var choice = new RewriteSelection(initial.Paragraph!, 0, 5, true, true);
        var revision = initial.Revision;
        Assert.AreSame(choice, await monitor.CaptureChatAsync(revision, () => true, () => choice,
            _ => throw new AssertFailedException("Selection was replaced by a paragraph."), out _));
        Assert.AreSame(choice, await monitor.CaptureChatAsync(revision, () => true, () => null,
            copy => copy ? choice : null, out long offered));
        monitor.Invalidate();
        Assert.IsFalse(monitor.IsCurrent(offered));
        Assert.AreSame(choice, await monitor.CaptureChatAsync(revision, () => true,
            () => throw new AssertFailedException("Stale selection read."), copy => copy ? null : choice, out _));
        Assert.IsNull(await monitor.CaptureChatAsync(revision, () => true, () => null,
            _ => { monitor.Invalidate(); return choice; }, out _));
    }

    [TestMethod]
    public async Task ChatCaptureDropsRevokedTextAndSkipsFallbackAfterAnEdit()
    {
        var observations = Channel.CreateUnbounded<FocusObservation>();
        using var monitor = Open(new Source(new Field(200, "draft", "First draft."), "editor", 201), observations);
        monitor.Configure(true, []);
        var initial = await Expect(observations, FocusState.Captured);
        bool allowed = true;
        RewriteSelection? Unexpected(bool _) => throw new AssertFailedException("Unexpected fallback.");
        Assert.IsNull(await monitor.CaptureChatAsync(initial.Revision, () => allowed,
            () => { allowed = false; return new(initial.Paragraph!, 0, 5, true, true); }, Unexpected, out _));
        Assert.IsNull(await monitor.CaptureChatAsync(initial.Revision, () => true,
            () => throw new InvalidOperationException("Editor closed"), Unexpected, out _));
        Assert.IsNull(await monitor.CaptureChatAsync(initial.Revision, () => true,
            () => { monitor.Invalidate(); return null; }, Unexpected, out _));
        monitor.Configure(false, []);
        Assert.IsNull(await monitor.CaptureChatAsync(initial.Revision, () => true, () => null, Unexpected, out _));
    }

    [TestMethod]
    public async Task SelectionAndTextBurstRevokesOldResultsBeforeCapturingOnlyTheLatestDraft()
    {
        var draft = new Field(200, "draft", "First draft.");
        var source = new Source(draft, "editor", 201);
        var observations = Channel.CreateUnbounded<FocusObservation>();
        Action<FocusChange>? notify = null;
        using var monitor = new FocusMonitor((Action<FocusChange> signal) =>
        {
            notify = signal;
            return source;
        }, OwnProcess, observation => observations.Writer.TryWrite(observation));
        monitor.Configure(true, []);
        var initial = await Expect(observations, FocusState.Captured);
        notify!(FocusChange.Selection);
        monitor.UseCurrentRevision(initial.Revision, () => Assert.Fail("Old suggestions survived an edit."));
        draft.ReadOverride = () => "Changed.";
        notify(FocusChange.Text);
        draft.ReadOverride = () => "Final draft.";
        notify(FocusChange.Selection);

        var last = await Expect(observations, FocusState.Captured);
        Assert.AreEqual(initial.Revision + 3, last.Revision);
        Assert.AreEqual("Final draft.", last.Paragraph?.Text);
        Assert.AreEqual(2, draft.ReadCalls);
        Assert.IsFalse(observations.Reader.TryRead(out _));
    }

    [TestMethod]
    public async Task FocusChangeAndDisablingChecksCancelWaitingEditsBeforeProviderAccess()
    {
        var draft = new Field(200, "draft", "First draft.");
        var password = new Field(200, "password", "Hidden.") { IsProtected = true };
        var source = new Source(draft, "editor", 201);
        var observations = Channel.CreateUnbounded<FocusObservation>();
        Action<FocusChange>? notify = null;
        using var monitor = new FocusMonitor((Action<FocusChange> signal) =>
        {
            notify = signal;
            return source;
        }, OwnProcess, observation => observations.Writer.TryWrite(observation));
        monitor.Configure(true, []);
        await Expect(observations, FocusState.Captured);
        notify!(FocusChange.Selection);
        source.SetTarget(password, "editor", 201);
        notify(FocusChange.Focus);
        await Expect(observations, FocusState.Protected);
        Assert.AreEqual(0, password.ReadCalls);
        source.SetTarget(draft, "editor", 201);
        notify(FocusChange.Focus);
        await Expect(observations, FocusState.Captured);
        notify(FocusChange.Text);
        monitor.Configure(false, []);
        await Expect(observations, FocusState.Disabled);
        Assert.AreEqual(2, draft.ReadCalls);
        Assert.IsFalse(observations.Reader.TryRead(out _));
    }

    [TestMethod]
    [DataRow("chrome")]
    [DataRow("msedge")]
    public async Task EmptyBrowserCaretRetainsInsetUntilProviderCatchesUp(string browser)
    {
        var field = new Field(200, "draft", "") { Bounds = new(224, 244, 842, 84), Caret = new(270, 265, 1, 25) };
        var source = new Source(field, browser, 201);
        var events = Channel.CreateUnbounded<FocusObservation>();
        var targets = Channel.CreateUnbounded<FocusedTarget?>();
        using var monitor = Open(source, events, showTarget: target => targets.Writer.TryWrite(target));
        monitor.Configure(true, []);
        await Expect(events, FocusState.Captured);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Assert.IsNull((await targets.Reader.ReadAsync(timeout.Token))?.Caret);
        Assert.AreEqual(field.Caret, (await targets.Reader.ReadAsync(timeout.Token))?.Caret);
        int reads = field.ReadCalls;
        field.Bounds = new(149, 244, 842, 84);
        Assert.AreEqual(new Rectangle(195, 265, 1, 25), (await targets.Reader.ReadAsync(timeout.Token))?.Caret);
        field.Bounds = new(130, 239, 843, 84);
        Assert.AreEqual(new Rectangle(176, 260, 1, 25), (await targets.Reader.ReadAsync(timeout.Token))?.Caret);
        // Returning from the writer starts a fresh focus revision. The
        // browser may still report the absolute caret from before resize.
        Assert.AreEqual(reads, field.ReadCalls);
        monitor.Invalidate();
        await Expect(events, FocusState.Captured);
        FocusedTarget? restored;
        do { restored = await targets.Reader.ReadAsync(timeout.Token); } while (restored?.Caret is null);
        Assert.AreEqual(new Rectangle(176, 260, 1, 25), restored.Value.Caret);
        reads = field.ReadCalls;
        field.Caret = new(188, 260, 1, 25);
        Assert.AreEqual(field.Caret, (await targets.Reader.ReadAsync(timeout.Token))?.Caret);
        Assert.AreEqual(reads, field.ReadCalls);
    }

    [TestMethod]
    public async Task EmptyFieldCaretTracksMovementAndFallsBackWithoutReadingTextAgain()
    {
        var field = new Field(200, "draft", "") { Bounds = new(0, 0, 300, 80), Caret = new(12, 8, 1, 21) };
        var source = new Source(field, "editor", 201);
        var events = Channel.CreateUnbounded<FocusObservation>();
        var targets = Channel.CreateUnbounded<FocusedTarget?>();
        using var monitor = Open(source, events, showTarget: target => targets.Writer.TryWrite(target));
        monitor.Configure(true, []);
        await Expect(events, FocusState.Captured);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        Assert.IsNull((await targets.Reader.ReadAsync(timeout.Token))?.Caret);
        Assert.AreEqual(field.Caret, (await targets.Reader.ReadAsync(timeout.Token))?.Caret);
        int reads = field.ReadCalls;
        field.Caret = new(115, 29, 1, 21);
        Assert.AreEqual(field.Caret, (await targets.Reader.ReadAsync(timeout.Token))?.Caret);
        field.Caret = null;
        Assert.AreEqual(field.Bounds, (await targets.Reader.ReadAsync(timeout.Token))?.Bounds);
        Assert.AreEqual(reads, field.ReadCalls);
    }

    [TestMethod]
    public async Task MissedSelectionEventsRecoverAndClearWithoutReadingTheParagraphAgain()
    {
        var draft = new Field(200, "draft", "Selected draft.") { Bounds = new(0, 0, 100, 100) };
        var source = new Source(draft, "editor", 201) { Idle = () => true };
        var observations = Channel.CreateUnbounded<FocusObservation>();
        var anchors = Channel.CreateUnbounded<WritingSelectionAnchor?>();
        using var monitor = new FocusMonitor((Action<FocusChange> signal) =>
        {
            source.Connect(() => signal(FocusChange.Selection));
            return source;
        }, 100, observation => observations.Writer.TryWrite(observation), showSelection: anchor => anchors.Writer.TryWrite(anchor));
        monitor.Configure(true, []);
        var capture = await Expect(observations, FocusState.Captured);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        await draft.InitialSelection.Task.WaitAsync(timeout.Token);
        var line = new Rectangle(1, 2, 65, 15);
        draft.SelectedBounds = [line];
        Assert.AreEqual(new WritingSelectionAnchor(capture.Paragraph!.Field, capture.Revision, line, line),
            await anchors.Reader.ReadAsync(timeout.Token));
        draft.SelectedBounds = [];
        Assert.IsNull(await anchors.Reader.ReadAsync(timeout.Token));
        Assert.AreEqual(1, draft.ReadCalls);
        Assert.IsFalse(observations.Reader.TryRead(out _));
    }

    [TestMethod]
    public async Task WritingSelectionAnchorsStayWithinTheVerifiedFieldAndClearOnProtectedFocus()
    {
        var firstLine = new Rectangle(10, 15, 70, 12);
        var lastLine = new Rectangle(10, 27, 42, 12);
        var draft = new Field(200, "draft", "Selected draft.") { Bounds = new(0, 0, 100, 100), SelectedBounds = [firstLine, lastLine] };
        var password = new Field(200, "secret", "protected") { IsProtected = true, Bounds = draft.Bounds, SelectedBounds = [firstLine] };
        var source = new Source(draft, "editor", 201);
        var observations = Channel.CreateUnbounded<FocusObservation>();
        var anchors = Channel.CreateUnbounded<WritingSelectionAnchor?>();
        using var monitor = new FocusMonitor((Action<FocusChange> signal) =>
        {
            source.Connect(() => signal(FocusChange.Selection));
            return source;
        }, 100, observation => observations.Writer.TryWrite(observation), showSelection: anchor => anchors.Writer.TryWrite(anchor));
        monitor.Configure(true, []);

        var capture = await Expect(observations, FocusState.Captured);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var anchor = await anchors.Reader.ReadAsync(timeout.Token);
        Assert.AreEqual(new WritingSelectionAnchor(capture.Paragraph!.Field, capture.Revision,
            Rectangle.Union(firstLine, lastLine), firstLine), anchor);
        source.Focus(password, "editor", 201);
        await Expect(observations, FocusState.Protected);
        Assert.IsNull(await anchors.Reader.ReadAsync(timeout.Token));
        Assert.AreEqual(0, password.SelectionGeometryCalls);
        Assert.AreEqual(0, password.ReadCalls);
    }

    [TestMethod]
    public async Task OneNoteCapturesEachOutlineSeparatelyAndClearsTheTargetOnPageNavigation()
    {
        var title = new Field(200, "title", "TypeOn Drafts") { SupportsBoundsOnly = true };
        var prose = new Field(200, "outline-a", "We was ready. Left container.")
        {
            IsOneNoteOutline = true,
            Bounds = new(0, 0, 100, 25),
        };
        var list = new Field(200, "outline-b", "• We was ready. List control.")
        {
            IsOneNoteOutline = true,
            Bounds = new(150, 0, 100, 25),
        };
        var control = new Field(200, "control-page", "We was ready. Left container.")
        {
            IsOneNoteOutline = true,
            Bounds = prose.Bounds,
        };
        var source = new Source(title, "ONENOTE", 201);
        var events = Channel.CreateUnbounded<FocusObservation>();
        var targets = Channel.CreateUnbounded<FocusedTarget?>();
        using var monitor = Open(source, events, showTarget: target => targets.Writer.TryWrite(target));
        monitor.Configure(true, []);

        await Expect(events, FocusState.NoEditableField);
        Assert.AreEqual(0, title.ReadCalls);
        Assert.IsFalse(targets.Reader.TryRead(out _));

        source.Focus(prose, "ONENOTE", 201);
        FocusObservation first = await Expect(events, FocusState.Captured);
        Assert.IsTrue(first.Paragraph?.CopyOnly);
        Assert.AreEqual("We was ready. Left container.", first.Paragraph?.Text);
        Assert.IsTrue(targets.Reader.TryRead(out FocusedTarget? leftTarget));
        Assert.AreEqual("outline-a", leftTarget?.Field.RuntimeId);

        source.Focus(list, "ONENOTE", 201);
        FocusObservation second = await Expect(events, FocusState.Captured);
        Assert.IsTrue(second.Paragraph?.CopyOnly);
        Assert.AreEqual("• We was ready. List control.", second.Paragraph?.Text);
        Assert.IsTrue(targets.Reader.TryRead(out FocusedTarget? listTarget));
        Assert.AreEqual("outline-b", listTarget?.Field.RuntimeId);

        source.Focus(title, "ONENOTE", 201);
        await Expect(events, FocusState.NoEditableField);
        Assert.IsTrue(targets.Reader.TryRead(out FocusedTarget? closedTarget));
        Assert.IsNull(closedTarget);
        Assert.IsNull(source.Watched);

        source.Focus(control, "ONENOTE", 201);
        FocusObservation third = await Expect(events, FocusState.Captured);
        Assert.AreEqual(first.Paragraph?.Text, third.Paragraph?.Text);
        Assert.AreNotEqual(first.Paragraph?.Field, third.Paragraph?.Field);
        var dispatched = false;
        monitor.UseCurrentRevision(first.Revision, () => dispatched = true);
        Assert.IsFalse(dispatched);
    }

    [TestMethod]
    public async Task ExcelOnlyShowsCopyReviewForProseInTheFormulaBar()
    {
        var grid = new Field(200, "grid", "We was ready. Keep this neighbor.") { SupportsBoundsOnly = true };
        var formula = new Field(200, "bar", " =\r\n\"We was ready.\"") { IsFormulaBar = true, Bounds = new(0, 0, 100, 25) };
        var value = new Field(200, "bar", "11") { IsFormulaBar = true, Bounds = formula.Bounds };
        var prose = new Field(200, "bar", "We was ready. Formula bar sample.") { IsFormulaBar = true, Bounds = formula.Bounds };
        var source = new Source(grid, "EXCEL", 201);
        var events = Channel.CreateUnbounded<FocusObservation>();
        var targets = Channel.CreateUnbounded<FocusedTarget?>();
        using var monitor = Open(source, events, showTarget: target => targets.Writer.TryWrite(target));
        monitor.Configure(true, []);

        await Expect(events, FocusState.NoEditableField);
        Assert.AreEqual(0, grid.ReadCalls);
        Assert.IsFalse(targets.Reader.TryRead(out _));

        source.Focus(formula, "EXCEL", 201);
        await Expect(events, FocusState.NoEditableField);
        source.Focus(value, "EXCEL", 201);
        await Expect(events, FocusState.NoEditableField);
        Assert.IsFalse(targets.Reader.TryRead(out _));

        source.Focus(prose, "EXCEL", 201);
        FocusObservation observation = await Expect(events, FocusState.Captured);
        Assert.IsTrue(observation.Paragraph?.CopyOnly);
        Assert.AreEqual("We was ready. Formula bar sample.", observation.Paragraph?.Text);
        Assert.IsTrue(targets.Reader.TryRead(out FocusedTarget? target));
        Assert.AreEqual("bar", target?.Field.RuntimeId);
        Assert.AreEqual(0, prose.PrepareCalls);
    }

    [TestMethod]
    [DataRow("=SUM(C2:C3)")]
    [DataRow("  +CONCAT(\"We was ready.\")")]
    [DataRow("-SUM(1, 2)")]
    [DataRow("@CONCAT(\"We was ready.\")")]
    [DataRow("{=\"We was ready.\"}")]
    [DataRow("17.5")]
    public void ExcelRejectsFormulaPrefixesAndNumericValues(string text) =>
        Assert.IsFalse(ExcelFormulaBar.IsProse(text));

    [TestMethod]
    public async Task OutlookFieldsWithoutAConfirmedComposeTargetNeverFallBackToGenericText()
    {
        var incoming = new Field(200, "incoming-mail", "We was in the incoming message.") { SupportsBoundsOnly = true };
        var source = new Source(incoming, "OUTLOOK", 201);
        var events = Channel.CreateUnbounded<FocusObservation>();
        var attempts = new ConcurrentQueue<FieldIdentity>();
        using var monitor = Open(source, events, (_, field) => attempts.Enqueue(field));
        monitor.Configure(true, []);

        await Expect(events, FocusState.NoEditableField);
        Assert.IsEmpty(attempts);
        Assert.IsEmpty(source.Watches);
        Assert.AreEqual(0, incoming.PrepareCalls);
        Assert.AreEqual(0, incoming.ReadCalls);
    }

    [TestMethod]
    public async Task NewOutlookSkipsAllFieldsAndInvalidatesThePreviousDraft()
    {
        var draft = new Field(200, "draft", "This is a synthetic draft.") { Bounds = new(0, 0, 100, 25) };
        var source = new Source(draft, "editor", 201);
        var events = Channel.CreateUnbounded<FocusObservation>();
        var targets = Channel.CreateUnbounded<FocusedTarget?>();
        var attempts = new ConcurrentQueue<FieldIdentity>();
        using var monitor = Open(source, events, (_, field) => attempts.Enqueue(field),
            showTarget: target => targets.Writer.TryWrite(target));
        monitor.Configure(true, []);
        var captured = await Expect(events, FocusState.Captured);
        Assert.IsTrue(targets.Reader.TryRead(out var oldTarget));
        Assert.AreEqual("draft", oldTarget?.Field.RuntimeId);
        int lookups = source.FieldLookups;
        foreach (string control in new[] { "reading-pane", "recipient", "subject", "compose-body" })
        {
            var field = new Field(300, control, "Synthetic Outlook text.");
            source.Focus(field, "oLk", 301);
            await Expect(events, FocusState.UnsupportedHost);
            Assert.AreEqual(lookups, source.FieldLookups);
            Assert.AreEqual(0, field.PrepareCalls);
            Assert.AreEqual(0, field.ReadCalls);
        }
        Assert.IsTrue(targets.Reader.TryRead(out var removed));
        Assert.IsNull(removed);
        Assert.IsFalse(targets.Reader.TryRead(out _));
        Assert.IsNull(source.Watched);
        CollectionAssert.AreEqual(new[] { "draft" }, attempts.Select(item => item.RuntimeId).ToArray());
        monitor.UseCurrentRevision(captured.Revision, () => Assert.Fail("The old draft should be stale."));
    }

    [TestMethod]
    [DataRow("IPM.Note", true, true, true)]
    [DataRow("IPM.Note", false, true, false)]
    [DataRow("IPM.Note", true, false, false)]
    [DataRow("IPM.Note.CustomForm", true, true, false)]
    [DataRow(null, true, true, false)]
    public void ClassicOutlookOnlyAllowsOrdinaryUnsentUnsubmittedMail(
        string? messageClass, bool unsent, bool unsubmitted, bool expected)
    {
        Assert.AreEqual(expected, OutlookDraft.CanReadMail(messageClass, unsent, unsubmitted));
    }

    [TestMethod]
    public async Task FocusSwitchDuringPreparationCancelsTheStaleRead()
    {
        var draft = new Field(200, "draft", "Stale draft.");
        var password = new Field(200, "password", "Synthetic password.") { IsProtected = true };
        var source = new Source(draft, "drafts", 201);
        draft.OnPrepare = () => source.Focus(password, "drafts", 201);
        var events = Channel.CreateUnbounded<FocusObservation>();
        var attempts = new ConcurrentQueue<FieldIdentity>();
        using var monitor = Open(source, events, (_, field) => attempts.Enqueue(field));
        monitor.Configure(true, []);

        await Expect(events, FocusState.Protected);
        Assert.IsEmpty(attempts);
        Assert.IsEmpty(source.Watches);
        Assert.AreEqual(0, draft.ReadCalls);
        Assert.AreEqual(0, password.PrepareCalls);
        Assert.AreEqual(0, password.ReadCalls);
        TestContext.WriteLine("A switch from a draft to a password field before the read produced zero provider reads.");
    }

    [TestMethod]
    public async Task NotepadRecapturesAfterAChangedRangeWithoutAFocusEvent()
    {
        const string restored = "We was ready.";
        var draft = new Field(200, "notepad", restored);
        draft.ReadOverride = () => draft.ReadCalls == 1 ? null : restored;
        var source = new Source(draft, "notepad", 201);
        var events = Channel.CreateUnbounded<FocusObservation>();
        using var monitor = Open(source, events);
        monitor.Configure(true, []);

        var changed = await Expect(events, FocusState.Changed);
        var recovered = await Expect(events, FocusState.Captured);
        Assert.AreEqual(changed.Revision, recovered.Revision);
        Assert.AreEqual(draft.GetIdentity(new(201, 200)), recovered.Paragraph?.Field);
        Assert.AreEqual(restored, recovered.Paragraph?.Text);
        Assert.AreEqual(2, draft.ReadCalls);
        Assert.AreEqual(recovered.Paragraph?.Field, source.Watched);
    }

    [TestMethod]
    public async Task NotepadRetryRechecksProtectionBeforeAnotherRead()
    {
        var draft = new Field(200, "notepad", "A draft.");
        var protectedField = new Field(200, "protected", "Synthetic password.") { IsProtected = true };
        var source = new Source(draft, "notepad", 201);
        draft.ReadOverride = () =>
        {
            source.SetTarget(protectedField, "notepad", 201);
            return null;
        };
        var events = Channel.CreateUnbounded<FocusObservation>();
        using var monitor = Open(source, events);
        monitor.Configure(true, []);

        await Expect(events, FocusState.Changed);
        await Expect(events, FocusState.Protected);
        Assert.AreEqual(1, draft.ReadCalls);
        Assert.AreEqual(0, protectedField.PrepareCalls);
        Assert.AreEqual(0, protectedField.ReadCalls);
    }

    [TestMethod]
    public async Task NativeBrowserDomainGatePreventsReadsAndDropsAnInFlightDraftAfterRevocation()
    {
        var draft = new Field(200, "site", "Synthetic draft.");
        var source = new Source(draft, "chrome", 201) { DocumentHosts = ["private.example"] };
        var exclusions = new DomainExclusions(["private.example", "*.internal.example"]);
        var events = Channel.CreateUnbounded<FocusObservation>();
        using var monitor = Open(source, events, domains: () => Volatile.Read(ref exclusions));
        monitor.Configure(true, []);
        await Expect(events, FocusState.ExcludedDomain);
        Assert.AreEqual(0, draft.PrepareCalls);
        source.DocumentHosts = ["nested.internal.example", "public.example"];
        monitor.Invalidate();
        await Expect(events, FocusState.ExcludedDomain);
        source.DocumentHosts = null;
        monitor.Invalidate();
        await Expect(events, FocusState.ExcludedDomain);
        Assert.AreEqual(0, draft.ReadCalls);

        source.DocumentHosts = ["public.example"];
        monitor.Invalidate();
        await Expect(events, FocusState.Captured);
        Assert.AreEqual(1, draft.ReadCalls);

        draft.OnRead = () => Volatile.Write(ref exclusions, new(["public.example"]));
        monitor.Invalidate();
        await Expect(events, FocusState.Changed);
        Assert.AreEqual(2, draft.ReadCalls);
        monitor.Invalidate();
        await Expect(events, FocusState.ExcludedDomain);
        Assert.AreEqual(2, draft.ReadCalls);
    }

    [TestMethod]
    [DataRow("firefox")]
    [DataRow("chrome")]
    [DataRow("msedge")]
    public async Task FrameNavigationBeforeReadRejectsTheDraftAtTheSameFocus(string browser)
    {
        var draft = new Field(200, "frame-draft", "Synthetic draft.");
        var source = new Source(draft, browser, 201)
        {
            DocumentHosts = ["draft.example", "embed.example", "page.example"],
        };
        var exclusions = new DomainExclusions(["private.example"]);
        draft.OnPrepare = () => source.DocumentHosts = ["draft.example", "private.example", "page.example"];
        var events = Channel.CreateUnbounded<FocusObservation>();
        using var monitor = Open(source, events, domains: () => exclusions);
        monitor.Configure(true, []);

        await Expect(events, FocusState.Changed);
        Assert.AreEqual(1, draft.PrepareCalls);
        Assert.AreEqual(0, draft.ReadCalls);

        monitor.Invalidate();
        await Expect(events, FocusState.ExcludedDomain);
        Assert.AreEqual(1, draft.PrepareCalls);
        Assert.AreEqual(0, draft.ReadCalls);

        draft.OnPrepare = null;
        source.DocumentHosts = ["draft.example", "embed.example", "page.example"];
        monitor.Invalidate();
        await Expect(events, FocusState.Captured);
        Assert.AreEqual(1, draft.ReadCalls);
    }

    [TestMethod]
    public async Task BrowserFieldsWithoutMultilineMetadataAreRejectedBeforeAnyRead()
    {
        var input = new Field(200, "single-line", "Synthetic OTP.") { BrowserDraft = false };
        var draft = new Field(200, "multiline", "Synthetic draft.");
        var source = new Source(input, "chrome", 201);
        var events = Channel.CreateUnbounded<FocusObservation>();
        using var monitor = Open(source, events);
        monitor.Configure(true, []);
        await Expect(events, FocusState.Protected);
        Assert.AreEqual(0, input.PrepareCalls);
        Assert.AreEqual(0, input.ReadCalls);

        draft.OnPrepare = () => draft.BrowserDraft = false;
        source.Focus(draft, "chrome", 201);
        await Expect(events, FocusState.Protected);
        Assert.AreEqual(0, draft.ReadCalls);

        draft.OnPrepare = null;
        draft.BrowserDraft = true;
        monitor.Invalidate();
        await Expect(events, FocusState.Captured);
        Assert.AreEqual(1, draft.ReadCalls);
    }

    [TestMethod]
    [DataRow("readonly=false;multiline=true;required=false", true)]
    [DataRow("readonly=false;multiline=false", false)]
    [DataRow("", false)]
    [DataRow("description=escaped\\;multiline=true", false)]
    [DataRow("multiline=true;multiline=false", false)]
    [DataRow("multiline=true;autocomplete=section-login one-time-code", false)]
    [DataRow("multiline=true;readonly=true", false)]
    public void MultilineBrowserMetadataMustBeExplicitAndUnambiguous(string properties, bool allowed) =>
        Assert.AreEqual(allowed, BrowserWritingField.IsMultiline(properties));

    [TestMethod]
    public void ChromiumFrameIdentityDistinguishesFramesAndRejectsFallbackIds()
    {
        Assert.AreEqual((7, 11), BrowserWritingField.ChromiumFrameId([42, 1000, 4, 7, 11, 32]));
        Assert.AreEqual((7, 11), BrowserWritingField.ChromiumFrameId([42, 1000, 4, 7, 11, 39]));
        Assert.AreEqual((7, 2), BrowserWritingField.ChromiumFrameId([42, 1000, 4, 7, 2, 115]));
        Assert.AreEqual((8, 9), BrowserWritingField.ChromiumFrameId([42, 1000, 4, 8, 9, 1]));
        Assert.IsNull(BrowserWritingField.ChromiumFrameId([42, 1000, 4, 0, 0, 760]));
        Assert.IsNull(BrowserWritingField.ChromiumFrameId([42, 1000, 4, 7, 11]));
        Assert.IsNull(BrowserWritingField.ChromiumFrameId([42, 0, 4, 7, 11, 32]));
        Assert.IsNull(BrowserWritingField.ChromiumFrameId(null));
    }

    [TestMethod]
    public async Task WorkAppPolicyStopsCaptureAheadOfProviderReadAndAfterExpiry()
    {
        var draft = new Field(200, "draft", "Synthetic draft.");
        var source = new Source(draft, "drafts", 201);
        var events = Channel.CreateUnbounded<FocusObservation>();
        int allowed = 0;
        using var monitor = Open(source, events, canAccess: name => name is null || Volatile.Read(ref allowed) != 0);
        monitor.Configure(true, []);
        await Expect(events, FocusState.Excluded);
        Assert.AreEqual(0, draft.PrepareCalls);
        Assert.AreEqual(0, draft.ReadCalls);

        Volatile.Write(ref allowed, 1);
        monitor.Invalidate();
        await Expect(events, FocusState.Captured);
        Assert.AreEqual(1, draft.ReadCalls);

        draft.OnPrepare = () => Volatile.Write(ref allowed, 0);
        monitor.Invalidate();
        await Expect(events, FocusState.Excluded);
        Assert.AreEqual(1, draft.ReadCalls);
    }

    [TestMethod]
    public async Task ExclusionDiscardsAnEarlierReadThatCompletesAfterThePolicyChange()
    {
        var draft = new Field(200, "draft", "Earlier draft.");
        var source = new Source(draft, "drafts", 201);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        draft.OnRead = () =>
        {
            entered.SetResult();
            if (!finish.Task.Wait(WaitLimit))
                throw new InvalidOperationException("Timed out waiting for the policy change.");
        };
        var events = Channel.CreateUnbounded<FocusObservation>();
        using var monitor = Open(source, events);
        monitor.Configure(true, []);

        try
        {
            await entered.Task.WaitAsync(WaitLimit);
            monitor.Configure(true, ["drafts.exe"]);
        }
        finally
        {
            finish.TrySetResult();
        }

        await Expect(events, FocusState.Excluded);
        Assert.AreEqual(1, draft.ReadCalls, "Only the read already in flight before exclusion can finish.");
        Assert.IsNull(source.Watched);
        TestContext.WriteLine("An in-flight provider result was discarded after exclusion and no new read started.");
    }

    [TestMethod]
    public async Task SavedExclusionsBlockTheProviderFromStartupUntilRemoved()
    {
        string file = Path.Combine(Path.GetTempPath(), $"typeon-policy-{Guid.NewGuid():N}.json");
        try
        {
            Assert.IsTrue(new AppExclusions(file).TrySave(["Blocked.EXE"]));
            var reopened = new AppExclusions(file);
            Assert.IsTrue(reopened.TryLoad(out string[] saved));

            var blocked = new Field(200, "blocked-draft", "Unchanged synthetic test text.");
            var other = new Field(300, "other-draft", "Eligible synthetic test text.");
            var source = new Source(blocked, "blocked", 201);
            var events = Channel.CreateUnbounded<FocusObservation>();
            using var monitor = Open(source, events);
            monitor.Configure(true, saved);

            await Expect(events, FocusState.Excluded);
            Assert.AreEqual(0, source.FieldLookups);
            Assert.AreEqual(0, blocked.ReadCalls);

            source.Focus(other, "other-editor", 301);
            Assert.AreEqual(other.Id, (await Expect(events, FocusState.Captured)).Paragraph?.Field.RuntimeId);
            source.Focus(blocked, "BLOCKED", 201);
            await Expect(events, FocusState.Excluded);
            Assert.AreEqual(0, blocked.PrepareCalls);

            Assert.IsTrue(reopened.TrySave([]));
            Assert.IsTrue(new AppExclusions(file).TryLoad(out string[] cleared));
            monitor.Configure(true, cleared);
            Assert.AreEqual(blocked.Id, (await Expect(events, FocusState.Captured)).Paragraph?.Field.RuntimeId);
            Assert.AreEqual(1, blocked.ReadCalls);
        }
        finally { File.Delete(file); }
    }

    [TestMethod]
    public async Task BadgeBoundsFollowTheFocusedFieldWithoutRereadingText()
    {
        var draft = new Field(200, "draft", "A synthetic draft.") { Bounds = new(100, 200, 300, 30) };
        var source = new Source(draft, "drafts", 201);
        var events = Channel.CreateUnbounded<FocusObservation>();
        var targets = Channel.CreateUnbounded<FocusedTarget?>();
        using var monitor = Open(source, events, showTarget: target => targets.Writer.TryWrite(target));
        monitor.Configure(true, []);

        using var timeout = new CancellationTokenSource(WaitLimit);
        Assert.AreEqual(draft.Bounds, (await targets.Reader.ReadAsync(timeout.Token))?.Bounds);
        await Expect(events, FocusState.Captured);
        draft.Bounds = new(500, 350, 300, 30);
        FocusedTarget? moved = await targets.Reader.ReadAsync(timeout.Token);
        Assert.AreEqual(draft.Bounds, moved?.Bounds);
        Assert.AreEqual("drafts", moved?.Executable);
        Assert.AreEqual(1, draft.ReadCalls);

        var password = new Field(200, "password", "Synthetic password.") { IsProtected = true, Bounds = draft.Bounds };
        source.Focus(password, "drafts", 201);
        Assert.IsNull(await targets.Reader.ReadAsync(timeout.Token));
        await Expect(events, FocusState.Protected);
        Assert.AreEqual(0, password.ReadCalls);
    }

    [TestMethod]
    public async Task IdleBoundsPollingSkipsRepeatedFieldLookupsButStillFollowsMovementAndFocus()
    {
        var draft = new Field(200, "draft", "A synthetic draft.") { Bounds = new(100, 200, 300, 30) };
        var source = new Source(draft, "drafts", 201);
        var events = Channel.CreateUnbounded<FocusObservation>();
        var targets = Channel.CreateUnbounded<FocusedTarget?>();
        var polls = Channel.CreateUnbounded<int>();
        source.Idle = () =>
        {
            polls.Writer.TryWrite(source.FieldLookups);
            draft.Bounds = new(500, 350, 300, 30);
            return true;
        };
        using var monitor = Open(source, events, showTarget: target => targets.Writer.TryWrite(target));
        monitor.Configure(true, []);
        using var timeout = new CancellationTokenSource(WaitLimit);
        await Expect(events, FocusState.Captured);
        Assert.AreEqual(new Rectangle(100, 200, 300, 30), (await targets.Reader.ReadAsync(timeout.Token))?.Bounds);
        int initial = await polls.Reader.ReadAsync(timeout.Token);
        Assert.AreEqual(initial, await polls.Reader.ReadAsync(timeout.Token));
        Assert.AreEqual(new Rectangle(500, 350, 300, 30), (await targets.Reader.ReadAsync(timeout.Token))?.Bounds);
        Assert.IsGreaterThan(initial, source.FieldLookups);
        Assert.AreEqual(1, draft.ReadCalls);

        var password = new Field(200, "protected", "Private.") { IsProtected = true };
        source.Focus(password, "drafts", 201);
        await Expect(events, FocusState.Protected);
        Assert.IsNull(await targets.Reader.ReadAsync(timeout.Token));
        Assert.AreEqual(0, password.ReadCalls);
    }

    [TestMethod]
    public async Task WritableBoundsCanPlaceTheBadgeWhenAParagraphIsUnavailable()
    {
        var draft = new Field(200, "draft", "")
        {
            Writable = false, SupportsBoundsOnly = true, Bounds = new(100, 150, 220, 30),
        };
        var source = new Source(draft, "drafts", 201);
        var events = Channel.CreateUnbounded<FocusObservation>();
        var targets = Channel.CreateUnbounded<FocusedTarget?>();
        using var monitor = Open(source, events, showTarget: target => targets.Writer.TryWrite(target));
        monitor.Configure(true, []);

        await Expect(events, FocusState.Editable);
        using var timeout = new CancellationTokenSource(WaitLimit);
        Assert.AreEqual(draft.Bounds, (await targets.Reader.ReadAsync(timeout.Token))?.Bounds);
        Assert.AreEqual(0, draft.ReadCalls);
    }

    [TestMethod]
    public async Task OldFocusRevisionIsRevokedBeforeAReplacementCanBeCaptured()
    {
        var first = new Field(200, "draft-a", "Same text.");
        var second = new Field(200, "draft-b", "Same text.");
        var source = new Source(first, "drafts", 201);
        var events = Channel.CreateUnbounded<FocusObservation>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        second.OnPrepare = () =>
        {
            started.SetResult();
            if (!release.Wait(WaitLimit))
                throw new InvalidOperationException("The next focus capture was not released.");
        };

        int invalidations = 0;
        using var monitor = Open(source, events, invalidated: () => invalidations++);
        monitor.Configure(true, []);
        FocusObservation original = await Expect(events, FocusState.Captured);
        source.Focus(second, "drafts", 201);
        try
        {
            await started.Task.WaitAsync(WaitLimit);
            Assert.AreEqual(2, invalidations);
            monitor.UseCurrentRevision(original.Revision, () => Assert.Fail("An old revision was still current."));
        }
        finally { release.Set(); }

        FocusObservation current = await Expect(events, FocusState.Captured);
        bool delivered = false;
        monitor.UseCurrentRevision(current.Revision, () => delivered = true);
        Assert.IsTrue(delivered);
        Assert.AreEqual("draft-b", current.Paragraph?.Field.RuntimeId);
    }

    [TestMethod]
    public async Task DelayedIdlePollRefreshesVisibleUnderlinesBeforeSkippingAgain()
    {
        var draft = new Field(200, "draft", "We was ready.")
        {
            Bounds = new(0, 0, 200, 100),
            Measure = (_, spans) => [new(spans[0], new(30, 12, 20, 6))],
        };
        int frames = 0;
        int idleCalls = 0;
        var source = new Source(draft, "editor", 201)
        {
            Idle = () =>
            {
                if (frames > 0 && ++idleCalls == 1)
                    Thread.Sleep(310); // Model a worker descheduled during a poll.
                return true;
            }
        };
        var events = Channel.CreateUnbounded<FocusObservation>();
        var second = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var monitor = Open(source, events, showUnderlines: geometry =>
        {
            if (geometry is not null && ++frames == 2)
                second.TrySetResult(idleCalls);
        });
        monitor.Configure(true, []);
        var captured = await Expect(events, FocusState.Captured);
        monitor.TrackUnderlines(captured.Revision, "draft", [new(3, 6, "was")]);
        Assert.AreEqual(1, await second.Task.WaitAsync(WaitLimit));
        Assert.AreEqual(1, draft.ReadCalls);
    }

    [TestMethod]
    public async Task MovingFieldUsesOneViewportForTheTargetAndUnderlinesPerRefresh()
    {
        int left = 0;
        var draft = new Field(200, "draft", "We was ready.")
        {
            MovingBounds = () => new(++left, 0, 200, 100),
            Measure = (_, spans) => [new(spans[0], new(30, 12, 20, 6))],
        };
        var source = new Source(draft, "editor", 201);
        var events = Channel.CreateUnbounded<FocusObservation>();
        var frames = Channel.CreateUnbounded<(Rectangle? Target, Rectangle Marks)>();
        Rectangle? target = null;
        using var monitor = Open(source, events, showTarget: value => target = value?.Bounds,
            showUnderlines: geometry =>
            {
                if (geometry is not null) frames.Writer.TryWrite((target, geometry.FieldBounds));
            });
        monitor.Configure(true, []);
        var captured = await Expect(events, FocusState.Captured);
        monitor.TrackUnderlines(captured.Revision, "draft", [new(3, 6, "was")]);
        using var timeout = new CancellationTokenSource(WaitLimit);
        var first = await frames.Reader.ReadAsync(timeout.Token);
        var second = await frames.Reader.ReadAsync(timeout.Token);
        Assert.AreEqual(first.Target, first.Marks);
        Assert.AreEqual(second.Target, second.Marks);
        Assert.AreNotEqual(first.Marks, second.Marks);
    }

    [TestMethod]
    public async Task ANewUnderlineRequestDoesNotRecaptureTheParagraph()
    {
        var expected = new Rectangle(12, 8, 20, 4);
        var draft = new Field(200, "draft", "We was ready.")
        {
            Bounds = new(0, 0, 100, 100),
            Measure = (_, spans) => [new(spans[0], expected)],
        };
        var source = new Source(draft, "editor", 201);
        var events = Channel.CreateUnbounded<FocusObservation>();
        var geometries = Channel.CreateUnbounded<UnderlineGeometry?>();
        using var monitor = Open(source, events, showUnderlines: geometry => geometries.Writer.TryWrite(geometry));
        monitor.Configure(true, []);
        var captured = await Expect(events, FocusState.Captured);

        monitor.TrackUnderlines(captured.Revision, "draft", [new(3, 6, "was")]);
        using var timeout = new CancellationTokenSource(WaitLimit);
        var geometry = await geometries.Reader.ReadAsync(timeout.Token);
        Assert.IsNotNull(geometry);
        Assert.AreEqual(captured.Revision, geometry.Revision);
        CollectionAssert.AreEqual(new[] { new UnderlineRectangle(new(3, 6, "was"), expected) }, geometry.TextRects);
        Assert.AreEqual(1, draft.ReadCalls);
        Assert.IsFalse(events.Reader.TryRead(out _));
    }

    [TestMethod]
    public async Task ScrollingPastAllMarksKeepsTheVerifiedViewportAvailable()
    {
        const string document = "We was ready.";
        var issue = new UnderlineSpan(3, 6, "was");
        int glyphTop = -1;
        var draft = new Field(200, "draft", document)
        {
            Bounds = new(0, 0, 100, 100),
            Measure = (_, _) =>
            {
                int top = Volatile.Read(ref glyphTop);
                return top >= 0 ? [new(issue, new(12, top, 20, 14))] : [];
            },
        };
        var source = new Source(draft, "editor", 201);
        var events = Channel.CreateUnbounded<FocusObservation>();
        var geometries = Channel.CreateUnbounded<UnderlineGeometry?>();
        using var monitor = Open(source, events, showUnderlines: geometry => geometries.Writer.TryWrite(geometry));
        monitor.Configure(true, []);
        var captured = await Expect(events, FocusState.Captured);
        monitor.TrackUnderlines(captured.Revision, "draft", [issue]);

        using var timeout = new CancellationTokenSource(WaitLimit);
        var offscreen = await geometries.Reader.ReadAsync(timeout.Token);
        Assert.IsNotNull(offscreen);
        Assert.IsEmpty(offscreen.TextRects);

        Volatile.Write(ref glyphTop, 24);
        UnderlineGeometry? onscreen;
        do { onscreen = await geometries.Reader.ReadAsync(timeout.Token); }
        while (onscreen is { TextRects.Length: 0 });

        Assert.IsNotNull(onscreen);
        Assert.AreEqual(offscreen.Field, onscreen.Field);
        Assert.AreEqual(offscreen.Revision, onscreen.Revision);
        Assert.IsGreaterThan(offscreen.MeasuredAt, onscreen.MeasuredAt);
        Assert.AreEqual(new UnderlineRectangle(issue, new(12, 24, 20, 14)), onscreen.TextRects.Single());
        Assert.AreEqual(1, draft.ReadCalls);
    }

    [TestMethod]
    public async Task NotepadDocumentUnderlineUsesTheDocumentRangeOutsideTheCaretParagraph()
    {
        const string document = "Clean first line.\rWe was ready.";
        var outside = new UnderlineSpan(document.IndexOf("was", StringComparison.Ordinal),
            document.IndexOf("was", StringComparison.Ordinal) + 3, "was");
        var rectangle = new UnderlineRectangle(outside, new(12, 48, 20, 4));
        var draft = new Field(200, "draft", "Clean first line.")
        {
            Bounds = new(0, 0, 100, 100),
            Document = new(() => document, (snapshot, spans) => snapshot == document && spans.Single() == outside ? [rectangle] : []),
        };
        var source = new Source(draft, "notepad", 201);
        var events = Channel.CreateUnbounded<FocusObservation>();
        var geometries = Channel.CreateUnbounded<UnderlineGeometry?>();
        using var monitor = Open(source, events, showUnderlines: geometry => geometries.Writer.TryWrite(geometry));
        monitor.Configure(true, []);
        var captured = await Expect(events, FocusState.Captured);

        monitor.TrackUnderlines(captured.Revision, "draft", [outside], document);
        using var timeout = new CancellationTokenSource(WaitLimit);
        var geometry = await geometries.Reader.ReadAsync(timeout.Token);
        Assert.IsNotNull(geometry);
        Assert.IsTrue(geometry.IsDocument);
        CollectionAssert.AreEqual(new[] { rectangle }, geometry.TextRects);
        Assert.AreEqual(1, draft.ReadCalls);
    }

    [TestMethod]
    public async Task NotepadCaretChangeRetainsVerifiedMarksButClearsThemAtAProtectedField()
    {
        const string document = "We was ready.";
        var issue = new UnderlineSpan(3, 6, "was", "grammar");
        var rectangle = new UnderlineRectangle(issue, new(20, 30, 24, 4));
        var draft = new Field(200, "draft", document)
        {
            Bounds = new(0, 0, 100, 100),
            Document = new(() => document, (snapshot, spans) => snapshot == document && spans.Single() == issue ? [rectangle] : []),
        };
        var source = new Source(draft, "notepad", 201);
        var events = Channel.CreateUnbounded<FocusObservation>();
        var geometries = Channel.CreateUnbounded<UnderlineGeometry?>();
        Action<FocusChange>? signal = null;
        using var monitor = new FocusMonitor((Action<FocusChange> change) =>
        {
            signal = change;
            return source;
        }, OwnProcess, observation => events.Writer.TryWrite(observation),
            showUnderlines: geometry => geometries.Writer.TryWrite(geometry));
        monitor.Configure(true, []);
        var first = (await Expect(events, FocusState.Captured)).Paragraph!;
        monitor.TrackUnderlines(first.Revision, first.Field.RuntimeId, [issue], document, notepadEditor: (first.Field, first.NativeWindow));
        using var timeout = new CancellationTokenSource(WaitLimit);
        Assert.IsNotNull(await geometries.Reader.ReadAsync(timeout.Token));

        signal!(FocusChange.Selection);
        var next = await Expect(events, FocusState.Captured);
        var measured = await ReadGeometry(next.Revision);
        Assert.IsNotNull(measured);
        CollectionAssert.AreEqual(new[] { rectangle }, measured.TextRects);

        var popup = new Field(OwnProcess, "popup", "TypeOn card text");
        var popupSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.ForegroundObserved = window =>
        {
            if (window.Handle == 301) popupSeen.TrySetResult();
        };
        monitor.BeginNotepadPointerReview(first.Field);
        monitor.SetNotepadPointerReviewWindow(first.Field, 301, open: true);
        source.SetTarget(popup, "typeon", 301);
        signal(FocusChange.Focus);
        await popupSeen.Task.WaitAsync(timeout.Token);
        Assert.AreEqual(0, popup.ReadCalls);

        Assert.IsFalse(monitor.BeginNotepadPointerReview(first.Field, 302));
        Assert.IsFalse(monitor.BeginNotepadPointerReview(first.Field with { RuntimeId = "other-draft" }, 301));
        Assert.IsTrue(monitor.BeginNotepadPointerReview(first.Field, 301));
        Assert.IsTrue(monitor.BeginNotepadPointerReview(first.Field, 301));
        monitor.SetNotepadPointerReviewWindow(first.Field, 301, open: false);
        Assert.IsTrue(monitor.CanKeepNotepadPointerFrame(first.Field, 201));
        Assert.IsFalse(monitor.BeginNotepadPointerReview(first.Field, 301));

        source.SetTarget(draft, "notepad", 201);
        signal(FocusChange.Focus);
        var returned = await Expect(events, FocusState.Captured);
        Assert.IsNotNull(await ReadGeometry(returned.Revision));

        signal(FocusChange.Text);
        var unchanged = await Expect(events, FocusState.Captured);
        Assert.IsNotNull(await ReadGeometry(unchanged.Revision));
        monitor.SetNotepadPointerReviewWindow(first.Field, 301, open: false);

        var password = new Field(200, "password", "Synthetic protected text") { IsProtected = true };
        source.SetTarget(password, "notepad", 201);
        signal(FocusChange.Selection);
        var rejected = await Expect(events, FocusState.Protected);
        Assert.IsNull(await ReadGeometry(rejected.Revision));
        Assert.AreEqual(0, password.ReadCalls);

        async Task<UnderlineGeometry?> ReadGeometry(long revision)
        {
            UnderlineGeometry? geometry;
            do { geometry = await geometries.Reader.ReadAsync(timeout.Token); }
            while (geometry is { } value && value.Revision < revision);
            return geometry;
        }
    }

    [TestMethod]
    public async Task NotepadRetainsVerifiedDocumentMarksThroughCaretNotificationsAndOneUnstableParagraphRead()
    {
        const string original = "We was ready.\r\nThe next line is clear.";
        string document = original;
        var issue = new UnderlineSpan(3, 6, "was", "grammar");
        var rectangle = new UnderlineRectangle(issue, new(20, 30, 24, 4));
        var draft = new Field(200, "draft", "We was ready.")
        {
            Bounds = new(0, 0, 100, 100),
            Document = new(() => document, (snapshot, _) => snapshot == document ? [rectangle] : []),
        };
        var source = new Source(draft, "notepad", 201);
        var events = Channel.CreateUnbounded<FocusObservation>();
        var geometries = Channel.CreateUnbounded<UnderlineGeometry?>();
        Action<FocusChange>? signal = null;
        using var monitor = new FocusMonitor((Action<FocusChange> change) =>
        {
            signal = change;
            return source;
        }, OwnProcess, observation => events.Writer.TryWrite(observation),
            showUnderlines: geometry => geometries.Writer.TryWrite(geometry));
        monitor.Configure(true, []);
        var first = (await Expect(events, FocusState.Captured)).Paragraph!;
        monitor.TrackUnderlines(first.Revision, first.Field.RuntimeId, [issue], original, notepadEditor: (first.Field, first.NativeWindow));
        using var timeout = new CancellationTokenSource(WaitLimit);
        Assert.IsNotNull(await geometries.Reader.ReadAsync(timeout.Token));

        int reads = 0;
        draft.ReadOverride = () => Interlocked.Increment(ref reads) == 1 ? null : "The next line is clear.";
        signal!(FocusChange.Selection);
        var selection = await Expect(events, FocusState.Captured);
        await ExpectMarks(selection.Revision);

        foreach (var change in new[] { FocusChange.Focus, FocusChange.Text })
        {
            signal(change);
            var updated = await Expect(events, FocusState.Captured);
            await ExpectMarks(updated.Revision);
        }

        document = "We were ready.\r\nThe next line is clear.";
        signal(FocusChange.Text);
        var edited = await Expect(events, FocusState.Captured);
        Assert.IsNull(await ReadGeometry(edited.Revision));

        async Task ExpectMarks(long revision)
        {
            var geometry = await ReadGeometry(revision);
            Assert.IsNotNull(geometry);
            CollectionAssert.AreEqual(new[] { rectangle }, geometry.TextRects);
        }

        async Task<UnderlineGeometry?> ReadGeometry(long revision)
        {
            UnderlineGeometry? geometry;
            do { geometry = await geometries.Reader.ReadAsync(timeout.Token); }
            while (geometry is { } value && value.Revision < revision);
            return geometry;
        }
    }

    [TestMethod]
    public async Task UnderlineGeometryInFlightCannotRepaintAfterFocusChanges()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var draft = new Field(200, "draft", "We was ready.")
        {
            Bounds = new(0, 0, 100, 100),
            Measure = (_, spans) =>
            {
                entered.TrySetResult();
                if (!release.Wait(WaitLimit))
                    throw new InvalidOperationException("The geometry test did not release the provider.");
                return [new UnderlineRectangle(spans[0], new(12, 8, 20, 12))];
            },
        };
        var password = new Field(200, "password", "Synthetic password.") { IsProtected = true };
        var source = new Source(draft, "editor", 201);
        var events = Channel.CreateUnbounded<FocusObservation>();
        var geometries = Channel.CreateUnbounded<UnderlineGeometry?>();
        using var monitor = Open(source, events, showUnderlines: geometry => geometries.Writer.TryWrite(geometry));
        monitor.Configure(true, []);
        FocusObservation captured = await Expect(events, FocusState.Captured);
        monitor.TrackUnderlines(captured.Revision, "draft", [new(3, 6, "was")]);
        try
        {
            await entered.Task.WaitAsync(WaitLimit);
            source.Focus(password, "editor", 201);
        }
        finally { release.Set(); }

        await Expect(events, FocusState.Protected);
        using var timeout = new CancellationTokenSource(WaitLimit);
        Assert.IsNull(await geometries.Reader.ReadAsync(timeout.Token));
        Assert.IsFalse(geometries.Reader.TryRead(out _));
        Assert.AreEqual(0, password.ReadCalls);
    }

    private static FocusMonitor Open(Source source, Channel<FocusObservation> events,
        Action<long, FieldIdentity>? reading = null, Action<FocusedTarget?>? showTarget = null, Action? invalidated = null,
        Action<UnderlineGeometry?>? showUnderlines = null, Func<string?, bool>? canAccess = null,
        Func<DomainExclusions>? domains = null) => new(signal =>
        {
            source.Connect(signal);
            return source;
        }, OwnProcess, observation => events.Writer.TryWrite(observation), reading, showTarget, invalidated, showUnderlines, canAccess, domains);

    private static async Task<FocusObservation> Expect(Channel<FocusObservation> events, FocusState expected)
    {
        using var timeout = new CancellationTokenSource(WaitLimit);
        FocusObservation observation = await events.Reader.ReadAsync(timeout.Token);
        Assert.AreEqual(expected, observation.State);
        if (expected != FocusState.Captured)
            Assert.IsNull(observation.Paragraph);
        return observation;
    }

    private sealed class Source(Field initial, string name, nint hwnd) : IFocusSource
    {
        private Target target = new(initial, name, new(hwnd, initial.ProcessId));
        private Action? changed;
        public int FieldLookups { get; private set; }
        public Func<bool>? Idle { get; set; }
        public bool IsSessionIdle => Idle?.Invoke() == true;
        public ApartmentState WorkerApartment { get; private set; }
        public FieldIdentity? Watched { get; private set; }
        public List<string> Watches { get; } = [];
        public string[]? DocumentHosts { get; set; }
        public Action<HostWindow>? ForegroundObserved { get; set; }
        public HostWindow? Foreground
        {
            get
            {
                var window = Volatile.Read(ref target).Window;
                ForegroundObserved?.Invoke(window);
                return window;
            }
        }

        public Func<bool>? FieldAvailable { get; init; }
        public IFocusField? FocusedField
        {
            get
            {
                FieldLookups++;
                if (FieldAvailable?.Invoke() == false) return null;
                return Volatile.Read(ref target).Field;
            }
        }

        public void Connect(Action signal)
        {
            WorkerApartment = Thread.CurrentThread.GetApartmentState();
            changed = signal;
        }

        public string GetExecutableName(int processId) => Volatile.Read(ref target).Name;
        public string[]? GetBrowserDocumentHosts(HostWindow window, IFocusField field, string executable) => DocumentHosts;

        public void Focus(Field field, string executable, nint window)
        {
            SetTarget(field, executable, window);
            changed?.Invoke();
        }

        public void SetTarget(Field field, string executable, nint window) =>
            Volatile.Write(ref target, new(field, executable, new(window, field.ProcessId)));

        public void Watch(IFocusField? field, FieldIdentity? identity)
        {
            Watched = identity;
            if (identity is { } key)
                Watches.Add(key.RuntimeId);
        }

        public void Dispose() { }

        private sealed record Target(Field Field, string Name, HostWindow Window);
    }

    private sealed class Field(int processId, string id, string text) : IFocusField
    {
        private readonly bool? protection = false;
        private readonly object geometry = new();
        private Rectangle? bounds;

        public string Id => id;
        public int ProcessId => processId;
        public bool? IsProtected
        {
            get
            {
                PasswordChecks++;
                return protection;
            }
            init => protection = value;
        }
        public bool Writable { get; init; } = true;
        public bool BrowserDraft { get; set; } = true;
        public bool AllowsBrowserCapture(HostWindow host, string executable) => BrowserDraft;
        public Func<Rectangle>? MovingBounds { get; init; }
        public Rectangle? Bounds
        {
            get { lock (geometry) return MovingBounds?.Invoke() ?? bounds; }
            set { lock (geometry) bounds = value; }
        }
        public bool SupportsBoundsOnly { get; init; }
        public bool IsFormulaBar { get; init; }
        public bool IsOneNoteOutline { get; init; }
        public Func<string, IReadOnlyList<UnderlineSpan>, UnderlineRectangle[]>? Measure { get; init; }
        public PreparedParagraph? Document { get; init; }
        public PreparedParagraph? Composer { get; init; }
        public PreparedParagraph? PrepareComposer() => Composer;
        public PreparedParagraph? PrepareDocument(int limit) => Document;
        public int PasswordChecks { get; private set; }
        public int PrepareCalls { get; private set; }
        public int ReadCalls { get; private set; }
        public int SelectionGeometryCalls { get; private set; }
        public TaskCompletionSource InitialSelection { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public volatile Rectangle[] SelectedBounds = [];
        public Rectangle? Caret { get; set; }
        public Rectangle? WritingCaret(HostWindow host, Rectangle viewport) => Caret;
        public Rectangle[] WritingSelectionBounds(Rectangle viewport)
        {
            SelectionGeometryCalls++;
            var result = SelectedBounds;
            InitialSelection.TrySetResult();
            return result;
        }
        public Action? OnPrepare { get; set; }
        public Action? OnRead { get; set; }
        public Func<string?>? ReadOverride { get; set; }

        public FieldIdentity GetIdentity(HostWindow host) => new(host, id);

        public Func<bool>? IdentityAvailable { get; init; }
        FieldIdentity? IFocusField.GetIdentity(HostWindow host) =>
            IdentityAvailable?.Invoke() == false ? null : GetIdentity(host);

        public PreparedParagraph? PrepareParagraph()
        {
            PrepareCalls++;
            OnPrepare?.Invoke();
            return Writable ? new(Read, Measure) : null;
        }

        public PreparedParagraph? PrepareExcelFormulaBar() => IsFormulaBar ? new(Read, Measure) : null;
        public PreparedParagraph? PrepareOneNoteOutline() => IsOneNoteOutline ? new(Read, Measure) : null;

        private string? Read()
        {
            ReadCalls++;
            OnRead?.Invoke();
            return ReadOverride is { } read ? read() : text;
        }
    }
}
