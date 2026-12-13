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
                Check(form, field);
                await CheckMultiline(form, field);
                Console.WriteLine("Passed native correction, multiline, UTF-16 selection, Undo, duplicate, stale and protected field checks.");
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

    private static async Task CheckMultiline(Form form, TextBox field)
    {
        const string draft = "We was ready.\r\nWe was ready.\r\nLast line.";
        const int second = 15;
        field.PasswordChar = '\0';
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
        Require(result == EditOutcome.Applied && field.Text == "We was ready.\r\nWe were ready.\r\nLast line.",
            $"Multiline replacement failed ({result}).");
        field.Undo();
        Require(field.Text == draft, "One native Undo must restore all lines.");
        field.Select(second + 4, 0);
        var selection = await Task.Run(() => RewriteSelection.CaptureReviewedParagraph(snapshot));
        Require(selection is { CanApply: true, Passage: "We was ready." }, "Cannot improve the active paragraph.");
        var improve = await selection!.Replacement("We were ready.").ApplyFromReviewAsync();
        Require(improve == EditOutcome.Applied && field.Text == "We was ready.\r\nWe were ready.\r\nLast line.",
            "Improving one paragraph changed an adjacent line.");
        field.Undo();
        field.Select(4, 0);
        Require(await Correction().ApplyFromReviewAsync() == EditOutcome.Stale && field.Text == draft,
            "A caret move to an identical paragraph allowed an outdated correction.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
