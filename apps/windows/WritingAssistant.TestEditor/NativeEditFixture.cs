using System.Runtime.InteropServices;
using Interop.UIAutomationClient;
using WritingAssistant.Engine;
using WritingAssistant.Focus;

namespace WritingAssistant.TestEditor;

// Use the real EDIT control and its own Windows Undo buffer. No global keys,
// clipboard access, window searches or reads from another application.
internal static class NativeEditFixture
{
    private const string Draft = "😀 We was ready. We was ready.";

    public static void Run()
    {
        using var form = new Form { Text = "TypeOn native edit check", Width = 480, Height = 120 };
        var field = new TextBox { Text = Draft, Dock = DockStyle.Top, AccessibleName = "Fixture draft" };
        form.Controls.Add(field);
        Environment.ExitCode = 1;
        form.Shown += (_, _) => form.BeginInvoke(async () =>
        {
            try
            {
                form.Activate();
                field.Focus();
                var fixture = new HostWindow(form.Handle, Environment.ProcessId);
                if (!NativeEditHost.IsEditorActive(fixture, field.Handle))
                {
                    await Task.Run(() => WindowsFocusSource.CreateAutomation().ElementFromHandle(fixture.Handle).SetFocus());
                    form.Activate();
                    field.Focus();
                }
                await CheckTextRanges(form, field);
                CheckMixedCorrections(form, field);
                await CheckSnippetCapture(form, field);
                await CheckChatCapture(form, field);
                Check(form, field);
                field.PasswordChar = '\0';
                string prefix = string.Concat(Enumerable.Repeat("😀 First paragraph.\r\n", 300));
                await CheckLongParagraph(form, field);
                await CheckMultiline(form, field, "");
                await CheckMultiline(form, field, prefix);
                await CheckLongParagraph(form, field);
                await CheckBlankWriting(form, field);
                field.Hide();
                await CheckFormattedParagraph(form);
                await CheckUniformFormattedParagraph(form);
                using var rich = new RichTextBox { Dock = DockStyle.Fill, DetectUrls = false };
                form.Controls.Add(rich);
                rich.Focus();
                var formatted = new FocusedParagraph(new(new(form.Handle, Environment.ProcessId), "formatted"), 3, "", rich.Handle);
                Require(NativeEditHost.Watch(formatted, () => { }, allowMultiline: true) is null,
                    "A formatted RichEdit field was offered plain-text replacement.");
                Require(SendMessage(rich.Handle, 0x0459, 1, 0) == 0, "Cannot initialize plain-text RichEdit.");
                await CheckMultiline(form, rich, "");
                await CheckMultiline(form, rich, prefix);
                await CheckLongParagraph(form, rich);
                Console.WriteLine("Passed EDIT and RichEdit correction, formatting preservation, long drafts, selections, UTF-16, Undo, duplicate, stale and protected field checks.");
                Environment.ExitCode = 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
            }
            finally
            {
                form.Close();
            }
        });
        Application.Run(form);
    }

    private static async Task CheckTextRanges(Form form, TextBox field)
    {
        const string repeated = "😀 We was ready. We was ready. We was ready. We was ready.";
        field.Text = repeated;
        var window = new HostWindow(form.Handle, Environment.ProcessId);
        nint edit = field.Handle;
        await Task.Run(() =>
        {
            var automation = WindowsFocusSource.CreateAutomation();
            if (!NativeEditHost.IsEditorActive(window, edit) || automation.GetFocusedElement() is not { } target ||
                target.CurrentNativeWindowHandle != edit ||
                target.GetCurrentPattern(UIA_PatternIds.UIA_TextPatternId) is not IUIAutomationTextPattern pattern)
                throw new InvalidOperationException("No text range on the fixture field.");
            var document = pattern.DocumentRange;
            for (int i = 0; (i = repeated.IndexOf("was", i, StringComparison.Ordinal)) >= 0; i += 3)
            {
                var range = UnderlineRanges.FindRange(document, repeated, new(i, i + 3, "was"), searchText: true);
                Require(range?.GetText(4) == "was", $"Missing UI Automation match at {i}.");
                var prefix = document.Clone();
                prefix.MoveEndpointByRange(TextPatternRangeEndpoint.TextPatternRangeEndpoint_End, range!,
                    TextPatternRangeEndpoint.TextPatternRangeEndpoint_Start);
                Require(prefix.GetText(i + 1) == repeated[..i], $"Wrong occurrence at {i}.");
            }
        });
        field.Text = Draft;
    }

    private static void CheckMixedCorrections(Form form, TextBox field)
    {
        const string message = "😀 I am try to fixed teh popup in order to continue.";
        field.Text = message;
        field.ClearUndo();
        var snapshot = new FocusedParagraph(new(new(form.Handle, Environment.ProcessId), "mixed"), 1, message, field.Handle);
        using var checker = new CheckerClient();
        var result = checker.Analyze(new(CheckerClient.SupportedSchemaVersion, "fixture", "mixed", 1, "en-US", message, 1));
        (string Original, string Replacement)[] expected =
            [("try", "trying"), ("fixed", "fix"), ("teh", "the"), ("in order to", "to")];
        Require(result.Suggestions.Length == expected.Length, "The checker lost a mixed correction.");
        foreach (var (original, replacement) in expected)
        {
            var issue = result.Suggestions.Single(item => item.Original == original);
            Require(message[issue.Start..issue.End] == original && issue.Replacements[0] == replacement,
                $"Wrong UTF-16 range or replacement for {original}.");
            var correction = new ReviewEdit(snapshot, issue.Start, issue.End, issue.Original, issue.Replacements[0]);
            Require(correction.Apply() == EditOutcome.Applied &&
                field.Text == message[..issue.Start] + replacement + message[issue.End..],
                $"Applying {original} changed neighboring text.");
            field.Undo();
            Require(field.Text == message, $"Undo did not restore {original}.");
        }
        field.Text = Draft;
    }

    // Drive revisions explicitly while reading the real EDIT control. Do not
    // subscribe to other windows or require a Chat account for this check.
    private sealed class FixtureFocus : IFocusSource
    {
        public HostWindow? Foreground => null;
        public IFocusField? FocusedField => null;
        public string? GetExecutableName(int processId) => null;
        public void Watch(IFocusField? field, FieldIdentity? identity) { }
        public void Dispose() { }
    }

    private static async Task CheckBlankWriting(Form form, TextBox field)
    {
        var window = new HostWindow(form.Handle, Environment.ProcessId);
        field.Multiline = true;
        field.Text = "";
        field.Focus();
        var handle = field.Handle;
        var id = await Task.Run(() => WindowsFocusSource.CreateAutomation().GetFocusedElement().GetRuntimeId());
        var snapshot = new FocusedParagraph(new(window, string.Join('.', id)), 1, "", handle);
        for (int i = 0; i < 100; i++)
        {
            var target = await DraftInsertion.CaptureAsync(snapshot, () => true)
                ?? throw new InvalidOperationException($"Blank editor was unavailable on cycle {i}.");
            string value = $"Draft {i} 📘\r\nمرحبا";
            Require(await target.ApplyAsync(value) == EditOutcome.Applied && field.Text == value,
                $"Incorrect draft insertion on cycle {i}.");
            Require(field.CanUndo, "Draft was not undoable.");
            field.Undo();
            Require(field.Text == "", $"One Undo did not clear draft {i}.");
        }
        var stale = await DraftInsertion.CaptureAsync(snapshot, () => true);
        field.Text = "Earlier paragraph.\r\n";
        field.Select(field.Text.Length, 0);
        Require(await DraftInsertion.CaptureAsync(snapshot, () => true) is null, "Treated a blank line as an empty document.");
        Require(stale is not null && await stale.ApplyAsync("unsafe") == EditOutcome.Stale && field.Text == "Earlier paragraph.\r\n",
            "Stale blank-field draft overwrote a document.");
        Console.WriteLine("Passed 100 blank multiline insertions and single-step Undo, plus stale and nonempty document checks.");
    }

    private static async Task CheckSnippetCapture(Form form, TextBox field)
    {
        var draft = new FocusedParagraph(new(new(form.Handle, Environment.ProcessId), "snippet"), 1, @"Hello \", field.Handle);
        field.Text = draft.Text;
        field.Select(field.Text.Length, 0);
        field.ClearUndo();
        var previous = draft with { Text = "Hello " };
        var literal = await SnippetInsertion.CaptureAsync(draft, () => true, previous)
            ?? throw new InvalidOperationException("Could not capture the literal trigger.");
        Require(await Task.Run(() => literal.Apply("there")) == EditOutcome.Applied && field.Text == "Hello there",
            "Snippet did not replace the trigger.");
        field.Undo();
        Require(field.Text == draft.Text, "One Undo did not restore the trigger.");
        field.Select(0, 5);
        var selected = await SnippetInsertion.CaptureAsync(draft, () => true)
            ?? throw new InvalidOperationException("Could not capture the selected text.");
        field.Select(1, 3);
        Require(await Task.Run(() => selected.Apply("Hi")) == EditOutcome.Stale && field.Text == draft.Text,
            "A snippet overwrote a changed selection.");
        field.Text = "";
        bool allowed = true;
        var empty = await SnippetInsertion.CaptureAsync(draft with { Text = "" }, () => allowed)
            ?? throw new InvalidOperationException("Could not capture the blank editor.");
        allowed = false;
        Require(await Task.Run(() => empty.Apply("Hello")) == EditOutcome.Stale && field.Text == "",
            "An insertion survived access revocation.");
        field.Text = Draft;
        Console.WriteLine("Passed literal snippet, one Undo, selection change and blank-field revocation.");
    }

    private static async Task CheckChatCapture(Form form, TextBox field)
    {
        using var monitor = new FocusMonitor((Action _) => new FixtureFocus(), Environment.ProcessId, _ => { });
        monitor.Configure(true, []);
        var snapshot = new FocusedParagraph(new(new(form.Handle, Environment.ProcessId), "chat"), 1, Draft, field.Handle);
        int start = Draft.LastIndexOf("was", StringComparison.Ordinal);
        field.Select(start, 3);
        var selected = await monitor.CaptureChatAsync(snapshot, () => true, out long revision);
        Require(selected is { IsSelection: true, Passage: "was" } && selected.Start == start &&
            monitor.IsCurrent(revision), "Chat did not capture the second selected occurrence.");
        monitor.Invalidate();
        Require(!monitor.IsCurrent(revision), "Chat retained a stale selection.");
        field.Select(start, 0);
        var paragraph = await monitor.CaptureChatAsync(snapshot, () => true, out _);
        Require(paragraph is { IsSelection: false, Passage: Draft } && field.Text == Draft &&
            field.SelectionStart == start && field.SelectionLength == 0, "Chat changed the draft or missed the paragraph.");
        field.Text = Draft + " Updated.";
        Require(await monitor.CaptureChatAsync(snapshot, () => true, out _) is null,
            "Chat offered stale text after the document changed.");
        field.Text = Draft;
        Console.WriteLine("Passed native Chat selection, paragraph, caret preservation and stale draft rejection.");
    }

    private static void Check(Form form, TextBox field)
    {
        var window = new HostWindow(form.Handle, Environment.ProcessId);
        var snapshot = new FocusedParagraph(new(window, "fixture"), 1, Draft, field.Handle);
        using var checker = new CheckerClient();
        var result = checker.Analyze(new(CheckerClient.SupportedSchemaVersion, "fixture", "draft", 1, "en-US", Draft, 1));
        var issue = result.Suggestions.Single(item => item.Start == Draft.LastIndexOf("was", StringComparison.Ordinal));
        ReviewEdit Correction() => new(snapshot, issue.Start, issue.End, issue.Original, issue.Replacements[0]);

        Require(NativeEditHost.IsActive(snapshot), "The fixture editor did not receive focus.");
        field.ClearUndo();
        var edit = Correction();
        Require(edit.Apply() == EditOutcome.Applied && field.Text == "😀 We was ready. We were ready.",
            "Only the second occurrence should change.");
        Require(edit.Apply() == EditOutcome.AlreadyUsed, "The same correction was dispatched twice.");
        Require(field.CanUndo, "Windows did not record an undoable edit.");
        field.Undo();
        Require(field.Text == Draft, "One native Undo must restore the complete draft.");

        field.Text = Draft + " More text.";
        Require(Correction().Apply() == EditOutcome.Stale && field.Text == Draft + " More text.",
            "An outdated correction changed the field.");
        field.Text = Draft;
        field.ReadOnly = true;
        Require(!NativeEditHost.Supports(snapshot), "The read-only field allowed edits.");
        field.ReadOnly = false;
        field.PasswordChar = '*';
        Require(!NativeEditHost.Supports(snapshot with { NativeWindow = field.Handle }), "The password field allowed edits.");
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint handle, uint message, nuint wParam, nint lParam);

    private static async Task CheckFormattedParagraph(Form form)
    {
        const string lead = "😀 Heading\n";
        const string line = "We was ready. Use teh box in order to go. We was ready.";
        const string draft = lead + line + "\nFooter";
        using var field = new RichTextBox { Dock = DockStyle.Fill, DetectUrls = false, Text = draft };
        form.Controls.Add(field);
        field.Focus();
        int target = lead.Length + 3;
        field.Select(0, lead.Length - 1);
        field.SelectionColor = Color.DarkGreen;
        field.Select(target, 3);
        using var emphasis = new Font(field.Font, FontStyle.Bold | FontStyle.Italic);
        field.SelectionFont = emphasis;
        field.SelectionColor = Color.DarkBlue;
        int spelling = line.IndexOf("teh", StringComparison.Ordinal);
        field.Select(lead.Length + spelling, 1);
        using var underline = new Font(field.Font, FontStyle.Underline);
        field.SelectionFont = underline;
        int locked = line.LastIndexOf("was", StringComparison.Ordinal);
        field.Select(lead.Length + locked, 3);
        field.SelectionProtected = true;
        field.Select(target + 1, 0);
        field.ClearUndo();
        string? original = field.Rtf;
        var window = new HostWindow(form.Handle, Environment.ProcessId);
        nint edit = field.Handle;
        var snapshot = await Task.Run(() =>
        {
            using var source = new WindowsFocusSource(_ => { });
            var control = source.FocusedField!;
            var range = control.PrepareParagraph()!;
            var current = new FocusedParagraph(control.GetIdentity(window)!.Value, 8, range.Read()!, edit);
            return NativeEditHost.CaptureParagraph(current, range).Snapshot;
        });
        Require(snapshot.Formatting is not null && snapshot.NativeParagraphStart == lead.Length,
            $"Missing RichEdit format map at {snapshot.NativeParagraphStart}, length {snapshot.Text.Length}.");
        ReviewEdit Correction() => new(snapshot, 3, 6, "was", "were");
        Require(!Correction().RequiresCopy, "A single editable format run should allow correction.");
        foreach (var blocked in new[]
        {
            new ReviewEdit(snapshot, spelling, spelling + 3, "teh", "the"),
            new ReviewEdit(snapshot, locked, locked + 3, "was", "were"),
            new ReviewEdit(snapshot, 3, 6, "was", "new\nparagraph")
        })
            Require(blocked.RequiresCopy && await blocked.ApplyFromReviewAsync() == EditOutcome.Unavailable &&
                field.Rtf == original && !field.CanUndo, "An unsafe rich-text edit was allowed.");
        var preview = await Task.Run(() => RewriteSelection.CaptureReviewedParagraph(snapshot));
        Require(preview is { CanApply: false, RequiresCopyForFormatting: true, Passage: line },
            "A mixed-format paragraph must stay copy-only.");
        var applied = await Correction().ApplyFromReviewAsync();
        Require(applied == EditOutcome.Applied && field.Text == draft.Remove(target, 3).Insert(target, "were"),
            $"Formatted replacement failed ({applied}).");
        field.Select(target, 4);
        Require(field.SelectionFont?.Style == emphasis.Style && field.SelectionColor.ToArgb() == Color.DarkBlue.ToArgb(),
            "Replacement lost its formatting.");
        field.Select(0, lead.Length - 1);
        Require(field.SelectionColor.ToArgb() == Color.DarkGreen.ToArgb(), "The heading changed style.");
        field.Select(lead.Length + spelling + 1, 1);
        Require(field.SelectionFont?.Underline == true, "An unrelated underline was lost.");
        field.Select(lead.Length + locked + 1, 3);
        Require(field.SelectionProtected, "The neighboring protected run was unlocked.");
        field.Undo();
        Require(field.Text == draft && field.Rtf == original, "One Undo did not restore the original RTF.");

        async Task<RewriteSelection?> SelectForReview(int start, int length)
        {
            field.Select(start, length);
            return await Task.Run(() =>
            {
                using var source = new WindowsFocusSource(_ => { });
                var range = source.FocusedField!.PrepareParagraph()!;
                var focused = new FocusedParagraph(snapshot.Field, 9, range.Read()!, edit);
                return RewriteSelection.CaptureWritingSelection(NativeEditHost.CaptureParagraph(focused, range).Snapshot);
            });
        }

        var mixed = await SelectForReview(lead.Length + spelling, 3);
        Require(mixed is { CanApply: false, Passage: "teh" }, "A mixed selection must stay copy-only.");
        var protectedText = await SelectForReview(lead.Length + locked, 3);
        Require(protectedText is { CanApply: false, Passage: "was" }, "A protected selection must stay copy-only.");
        var selected = await SelectForReview(target, 3);
        Require(selected is { CanApply: true, Passage: "was" } && selected.CanReplace("were") &&
            !selected.CanReplace("new\nline"), "Formatted selection had incorrect replacement options.");
        field.Select(lead.Length + locked, 3);
        Require(await selected!.Replacement("were").ApplyFromReviewAsync() == EditOutcome.Stale &&
            field.Rtf == original, "Moving to an identical word allowed a stale selection change.");
        field.Select(target, 3);
        Require(await selected.Replacement("were").ApplyFromReviewAsync() == EditOutcome.Applied &&
            field.Text == draft.Remove(target, 3).Insert(target, "were"), "Rich selection replacement failed.");
        field.Select(target, 4);
        Require(field.SelectionFont?.Style == emphasis.Style && field.SelectionColor.ToArgb() == Color.DarkBlue.ToArgb(),
            "Selected text lost its formatting.");
        field.Undo();
        Require(field.Rtf == original, "Selected text Undo did not restore the original RTF.");
        field.Select(target + 1, 1);
        field.SelectionColor = Color.Red;
        field.Select(target + 1, 0);
        string? reformatted = field.Rtf;
        Require(await Correction().ApplyFromReviewAsync() == EditOutcome.Unavailable && field.Rtf == reformatted,
            "Changing style without editing text allowed a stale correction.");
    }

    private static async Task CheckUniformFormattedParagraph(Form form)
    {
        const string lead = "😀 Heading\n  ";
        const string line = "We was ready. Use teh box in order to go.";
        const string fixedLine = "We were ready. Use the box to go.";
        const string after = "  \n" + line + "\nFooter";
        using var field = new RichTextBox { Dock = DockStyle.Fill, DetectUrls = false, Text = lead + line + after };
        form.Controls.Add(field);
        field.Focus();
        using var emphasis = new Font(field.Font, FontStyle.Bold | FontStyle.Italic);
        field.Select(lead.Length, line.Length);
        field.SelectionFont = emphasis;
        field.SelectionColor = Color.DarkBlue;
        field.Select(lead.Length + 2, 0);
        field.ClearUndo();
        string? original = field.Rtf;
        var window = new HostWindow(form.Handle, Environment.ProcessId);
        nint edit = field.Handle;
        var snapshot = await Task.Run(() =>
        {
            using var source = new WindowsFocusSource(_ => { });
            var control = source.FocusedField!;
            var range = control.PrepareParagraph()!;
            var current = new FocusedParagraph(control.GetIdentity(window)!.Value, 10, range.Read()!, edit);
            return NativeEditHost.CaptureParagraph(current, range).Snapshot;
        });
        var preview = await Task.Run(() => RewriteSelection.CaptureReviewedParagraph(snapshot));
        Require(snapshot.Formatting is not null && preview is { CanApply: true, IsSelection: false, Passage: line } &&
            preview.CanReplace(fixedLine), "A uniformly styled editable paragraph was offered only Copy.");
        Require(!preview!.CanReplace("line\nbreak") && !preview.CanReplace("https://example.invalid") &&
            !preview.CanReplace("embedded\ufffcobject"), "Unsafe formatted replacement was allowed.");
        field.Select(lead.Length + line.Length + 4, 0);
        Require(await preview.Replacement(fixedLine).ApplyFromReviewAsync() == EditOutcome.Stale &&
            field.Rtf == original && !field.CanUndo, "Moving to an identical paragraph allowed a stale rewrite.");
        field.Select(lead.Length + 2, 0);
        Require(await preview.Replacement(fixedLine).ApplyFromReviewAsync() == EditOutcome.Applied &&
            field.Text == lead + fixedLine + after, "A paragraph edit changed whitespace or a neighboring paragraph.");
        field.Select(lead.Length, fixedLine.Length);
        Require(field.SelectionFont?.Style == emphasis.Style && field.SelectionColor.ToArgb() == Color.DarkBlue.ToArgb(),
            "The paragraph lost its font style or color.");
        field.Select(lead.Length + fixedLine.Length, 2);
        Require(field.SelectionFont?.Style == FontStyle.Regular, "The replacement restyled surrounding whitespace.");
        field.Undo();
        Require(field.Rtf == original, "One Undo did not restore the exact formatted paragraph.");

        field.Select(lead.Length + 5, 2);
        field.SelectionColor = Color.Red;
        field.Select(lead.Length + 2, 0);
        string? changed = field.Rtf;
        var rechecked = await Task.Run(() => RewriteSelection.CaptureReviewedParagraph(snapshot));
        Require(rechecked is { CanApply: false } &&
            await preview.Replacement(fixedLine).ApplyFromReviewAsync() == EditOutcome.Unavailable && field.Rtf == changed,
            "A formatting change after analysis allowed an unsafe paragraph edit.");
    }

    private static async Task CheckLongParagraph(Form form, TextBoxBase field)
    {
        string separator = field is RichTextBox ? "\n" : "\r\n";
        string before = field.Multiline ? "Earlier." + separator : "";
        string after = field.Multiline ? separator + "Later." : "";
        string padding = string.Concat(Enumerable.Repeat("😀 This is correct. ", 280));
        string paragraph = padding + "We was ready.";
        string draft = before + paragraph + after;
        string corrected = before + padding + "We were ready." + after;
        field.Text = draft;
        field.Focus();
        int caret = before.Length + padding.Length + 5;
        field.Select(caret, 0);
        field.ScrollToCaret();
        field.ClearUndo();
        var window = new HostWindow(form.Handle, Environment.ProcessId);
        nint edit = field.Handle;
        var snapshot = await Task.Run(() =>
        {
            using var source = new WindowsFocusSource(_ => { });
            if (source.Foreground != window || source.FocusedField is not { IsProtected: false } control ||
                control.NativeWindow != edit || control.GetIdentity(window) is not { } identity ||
                control.PrepareParagraph() is not { } range || range.Read() is not { } text)
                throw new InvalidOperationException("Missing long paragraph.");
            var captured = new FocusedParagraph(identity, 3, text, edit);
            var (active, measured) = NativeEditHost.CaptureParagraph(captured, range);
            int index = active.Text.LastIndexOf("was", StringComparison.Ordinal);
            Require(index >= 0 && active.Text.Length <= 4096 && active.NativeParagraphStart == before.Length,
                $"Caret paragraph unavailable in {field.GetType().Name}, length {active.Text.Length}, start {active.NativeParagraphStart}.");
            var marks = measured.Measure?.Invoke(active.Text, [new(index, index + 3, "was")]);
            Require(marks is { Length: > 0 } && marks[0].Span.Start == index, "Long paragraph underline missing.");
            return active;
        });
        int start = snapshot.Text.LastIndexOf("was", StringComparison.Ordinal);
        ReviewEdit Correction() => new(snapshot, start, start + 3, "was", "were");
        Require(await Correction().ApplyFromReviewAsync() == EditOutcome.Applied && field.Text == corrected,
            "Correction within the long paragraph did not preserve the surrounding text.");
        field.Undo();
        Require(field.Text == draft, "Long paragraph Undo failed.");
        field.Select(caret, 0);
        var rewrite = await Task.Run(() => RewriteSelection.CaptureReviewedParagraph(snapshot));
        Require(rewrite is { CanApply: true, IsSelection: false } && rewrite.Passage == paragraph &&
            rewrite.FocusText == snapshot.Text, "Improve did not capture the full long paragraph.");
        Require(await rewrite!.Replacement(padding + "We were ready.").ApplyFromReviewAsync() == EditOutcome.Applied &&
            field.Text == corrected, "Full paragraph replacement affected an adjacent line.");
        field.Undo();
        Require(field.Text == draft, "Long paragraph Improve Undo failed.");
        field.Select(before.Length + padding.Length, "We was ready.".Length);
        var (selected, shortcut) = await Task.Run(() =>
        {
            using var source = new WindowsFocusSource(_ => { });
            var range = source.FocusedField!.PrepareParagraph()!;
            var current = new FocusedParagraph(snapshot.Field, 4, range.Read()!, edit);
            var focused = NativeEditHost.CaptureParagraph(current, range).Snapshot;
            return (RewriteSelection.CaptureWritingSelection(focused), RewriteSelection.CaptureReviewedParagraph(focused));
        });
        Require(selected is { CanApply: true, IsSelection: true, Passage: "We was ready." },
            "The selection tools missed text beyond the live paragraph limit.");
        Require(shortcut is { CanApply: true, IsSelection: true, Passage: "We was ready." },
            "Improve did not respect the selected text beyond the live paragraph limit.");
        Require(await shortcut!.Replacement("We were ready.").ApplyFromReviewAsync() == EditOutcome.Applied &&
            field.Text == corrected, "Improving the selection changed surrounding content.");
        field.Undo();
        Require(field.Text == draft, "Selected text Undo failed.");
        field.Select(before.Length, 0);
        Require(await Correction().ApplyFromReviewAsync() == EditOutcome.Stale && field.Text == draft,
            "Moving the caret outside the checked text allowed a stale correction.");
        field.Select(before.Length + 3, 1);
        field.SelectedText = "X";
        field.Select(caret, 0);
        Require(await Correction().ApplyFromReviewAsync() == EditOutcome.Stale && field.Text != corrected,
            "An earlier change in the long paragraph allowed a stale correction.");
    }

    private static async Task CheckMultiline(Form form, TextBoxBase field, string prefix)
    {
        string draft = prefix + "We was ready.\r\nWe was ready.\r\nLast line.";
        string expected = prefix + "We was ready.\r\nWe were ready.\r\nLast line.";
        string LineEndings(string value) => field is RichTextBox ? value.ReplaceLineEndings("\n") : value;
        draft = LineEndings(draft);
        expected = LineEndings(expected);
        int second = LineEndings(prefix + "We was ready.\r\n").Length;
        field.Multiline = true;
        field.Height = 70;
        field.Text = draft;
        field.Focus();
        field.Select(second + 4, 0);
        field.ClearUndo();
        var window = new HostWindow(form.Handle, Environment.ProcessId);
        nint edit = field.Handle;
        var snapshot = await Task.Run(() =>
        {
            using var source = new WindowsFocusSource(_ => { });
            if (source.Foreground != window || source.FocusedField is not { IsProtected: false } control ||
                control.NativeWindow != edit || control.GetIdentity(window) is not { } identity ||
                control.PrepareParagraph() is not { } paragraph || paragraph.Read() is not { } text)
                throw new InvalidOperationException("The fixture multiline editor was unavailable.");
            var captured = new FocusedParagraph(identity, 2, text, edit);
            return NativeEditHost.CaptureParagraph(captured, paragraph).Snapshot;
        });
        Require(snapshot.NativeParagraphStart == second && snapshot.Text.TrimEnd() == "We was ready.",
            $"Wrong paragraph mapping at {snapshot.NativeParagraphStart} with length {snapshot.Text.Length}.");
        ReviewEdit Correction() => new(snapshot, 3, 6, "was", "were");
        var result = await Correction().ApplyFromReviewAsync();
        Require(result == EditOutcome.Applied && field.Text == expected,
            $"Multiline replacement failed ({result}).");
        field.Undo();
        Require(field.Text == draft, "One native Undo must restore all lines.");
        field.Select(second + 4, 0);
        var selection = await Task.Run(() => RewriteSelection.CaptureReviewedParagraph(snapshot));
        Require(selection is { CanApply: true, Passage: "We was ready." }, "Cannot improve the active paragraph.");
        var improve = await selection!.Replacement("We were ready.").ApplyFromReviewAsync();
        Require(improve == EditOutcome.Applied && field.Text == expected,
            "Improving one paragraph changed an adjacent line.");
        field.Undo();
        field.Select(LineEndings(prefix).Length + 4, 0);
        Require(await Correction().ApplyFromReviewAsync() == EditOutcome.Stale && field.Text == draft,
            "A caret move to an identical paragraph allowed an outdated correction.");

        field.Select(second, draft.Length - second);
        var selected = await Task.Run(() => RewriteSelection.CaptureWritingSelection(snapshot with { NativeParagraphStart = null }));
        Require(selected is { CanApply: true, IsSelection: true } &&
            selected.Passage.ReplaceLineEndings("\n") == "We was ready.\nLast line.",
            $"Multiline selection was unavailable in {field.GetType().Name}.");
        var changed = await selected!.Replacement("We were ready.\r\nLast line.").ApplyFromReviewAsync();
        Require(changed == EditOutcome.Applied && field.Text == expected,
            $"Multiline selection changed an adjacent line in {field.GetType().Name} ({changed}).");
        field.Undo();
        Require(field.Text == draft, "One native Undo must restore the selected lines.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
