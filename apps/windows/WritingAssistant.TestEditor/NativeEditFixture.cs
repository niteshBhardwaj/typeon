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
                await CheckTextRanges(form, field);
                Check(form, field);
                field.PasswordChar = '\0';
                string prefix = string.Concat(Enumerable.Repeat("😀 First paragraph.\r\n", 300));
                await CheckLongParagraph(form, field);
                await CheckMultiline(form, field, "");
                await CheckMultiline(form, field, prefix);
                await CheckLongParagraph(form, field);
                field.Hide();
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
                Console.WriteLine("Passed EDIT and plain RichEdit correction, long drafts and paragraphs, selections, UTF-16, Undo, duplicate, stale and protected field checks.");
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
