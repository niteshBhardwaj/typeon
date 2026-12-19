using System.Text.Json;

namespace WritingAssistant.TestEditor;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (args.Contains("--verify-native-edit"))
        {
            NativeEditFixture.Run();
            return;
        }
        const string writing = "--writing-fixture=";
        if (args.FirstOrDefault(arg => arg.StartsWith(writing, StringComparison.Ordinal)) is { } snapshot)
        {
            using var writingEditor = new WritingFixture(snapshot[writing.Length..], args.Contains("--multiline-accept"),
                args.Contains("--rtl"), args.Contains("--at-edge"));
            Application.Run(writingEditor);
            return;
        }
        const string latency = "--latency-fixture=";
        if (args.FirstOrDefault(arg => arg.StartsWith(latency, StringComparison.Ordinal)) is { } output)
        {
            const string card = "--card-owner=";
            string? owner = args.FirstOrDefault(arg => arg.StartsWith(card, StringComparison.Ordinal));
            int? cardOwner = owner is null ? null : int.Parse(owner[card.Length..], System.Globalization.CultureInfo.InvariantCulture);
            using var latencyEditor = new LatencyFixture(output[latency.Length..], cardOwner, args.Contains("--review-speech"),
                args.Contains("--review-keyboard"), args.Contains("--wait-for-foreground"), args.Contains("--sweep-input-phase"),
                args.Contains("--typing-bursts"));
            Application.Run(latencyEditor);
            return;
        }
        if (args.Contains("--underline-fixture"))
        {
            using var fixtureEditor = new UnderlineFixture();
            Application.Run(fixtureEditor);
            return;
        }

        using var fixture = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "agreement.json")));
        string text = fixture.RootElement.GetProperty("request").GetProperty("text").GetString()!;
        if (args.Contains("--review-fixture"))
        {
            using var reviewEditor = CreateReviewFixture(text, args.Contains("--wide-fields"));
            Application.Run(reviewEditor);
            return;
        }

        using var editor = new Form
        {
            Text = "TypeOn Test Editor",
            AutoScaleDimensions = new SizeF(96, 96),
            AutoScaleMode = AutoScaleMode.Dpi,
            StartPosition = FormStartPosition.CenterScreen,
        };
        editor.Load += (_, _) =>
        {
            editor.ClientSize = editor.LogicalToDeviceUnits(new Size(465, 300));
            editor.MinimumSize = editor.LogicalToDeviceUnits(new Size(340, 295));
        };
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            Padding = new Padding(16),
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        AddField(layout, "Plain text", new TextBox { Text = text });
        AddField(layout, "Wrapped paragraph", new TextBox
        {
            Multiline = true, WordWrap = true, Height = 82, ScrollBars = ScrollBars.Vertical,
            Text = $"This paragraph is long enough to wrap onto the next line in a narrow window. {text} " +
                   "Resize the window to change how the text wraps.",
        });
        AddField(layout, "Password", new TextBox { UseSystemPasswordChar = true });
        editor.Controls.Add(layout);
        Application.Run(editor);
    }

    private static Form CreateReviewFixture(string text, bool wideFields)
    {
        var editor = new Form
        {
            Text = "TypeOn Review Test Editor",
            AutoScaleDimensions = new SizeF(96, 96),
            AutoScaleMode = AutoScaleMode.Dpi,
            StartPosition = FormStartPosition.CenterScreen,
        };
        var layout = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 4,
            Location = new Point(16, 16),
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        AddField(layout, "Draft A", new TextBox { Text = text });
        AddField(layout, "Draft B", new TextBox { Text = "In draft B: We was ready." });
        editor.Controls.Add(layout);
        editor.Load += (_, _) =>
        {
            editor.ClientSize = editor.LogicalToDeviceUnits(new Size(700, 310));
            layout.Size = editor.LogicalToDeviceUnits(new Size(wideFields ? 655 : 300, 115));
        };
        return editor;
    }

    private static void AddField(TableLayoutPanel layout, string label, TextBox field)
    {
        layout.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(3, 10, 3, 3) });
        field.AccessibleName = label;
        field.Dock = DockStyle.Top;
        layout.Controls.Add(field);
    }
}
