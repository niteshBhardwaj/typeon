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
        form.Shown += (_, _) => form.BeginInvoke(() =>
        {
            try
            {
                form.Activate();
                field.Focus();
                Check(form, field);
                Console.WriteLine("Passed native correction, UTF-16 selection, Undo, duplicate, stale and protected field checks.");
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

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
