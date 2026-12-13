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
                await CheckMultiline(form, field, "");
                await CheckMultiline(form, field, prefix);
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
                Console.WriteLine("Passed EDIT and plain RichEdit correction, long drafts, UTF-16, Undo, duplicate, stale and protected field checks.");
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
            return captured with { NativeParagraphStart = NativeEditHost.LocateParagraph(captured, paragraph) };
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
