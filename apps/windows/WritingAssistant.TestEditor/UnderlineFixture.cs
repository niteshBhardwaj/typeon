namespace WritingAssistant.TestEditor;

internal sealed class UnderlineFixture : Form
{
    private readonly RichTextBox draft = new()
    {
        AccessibleName = "Underline test draft",
        Dock = DockStyle.Left,
        WordWrap = true,
        ScrollBars = RichTextBoxScrollBars.Vertical,
        Font = new Font("Segoe UI", 13),
        Text = "😀 A note for the next meeting. We was ready. I was ready." +
               string.Concat(Enumerable.Repeat(" Ordinary fixture text for the scroll check.", 32)),
    };

    private readonly Label status = new() { AutoSize = true };
    private bool narrow;

    public UnderlineFixture()
    {
        Text = "TypeOn Underline Fixture";
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(14) };
        body.Controls.Add(draft);
        var header = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(12, 8, 12, 0) };
        header.Controls.Add(status);
        Controls.Add(body);
        Controls.Add(header);
        Load += (_, _) =>
        {
            ClientSize = LogicalToDeviceUnits(new Size(550, 280));
            ResizeDraft();
            draft.Select(0, 0);
            ActiveControl = draft;
        };
        body.Resize += (_, _) => ResizeDraft();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Control | Keys.W:
                narrow = !narrow;
                ResizeDraft();
                return true;
            case Keys.Control | Keys.Oemplus:
            case Keys.Control | Keys.Add:
                draft.ZoomFactor = 1.5f;
                ResizeDraft();
                return true;
            case Keys.Control | Keys.D0:
                draft.ZoomFactor = 1;
                ResizeDraft();
                return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void ResizeDraft()
    {
        draft.Width = Math.Min(LogicalToDeviceUnits(narrow ? 226 : 515), Math.Max(1, ClientSize.Width - LogicalToDeviceUnits(28)));
        status.Text = $"{(narrow ? "Narrow" : "Wide")} draft · {draft.ZoomFactor:P0} · Ctrl+W wraps · Ctrl++ zooms · Ctrl+0 resets";
    }
}
