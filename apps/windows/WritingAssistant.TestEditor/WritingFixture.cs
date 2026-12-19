using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WritingAssistant.TestEditor;

internal sealed class WritingFixture : Form
{
    internal const string Passage = "Mira will send 12 copies of the Atlas Pro guide by 17:00. The file includes a color chart. See https://example.test/atlas";
    private const string Heading = "Unselected heading";
    private const string Footer = "Unselected footer";
    private const string Second = "We are ready.";
    private const string MultilinePrefix = "Keep thsi prefix. ";
    private const string MultilineSelection = "This is an test.\r\n\r\nWe was ready.";
    private const string MultilineSuffix = " Keep thsi suffix.";
    private readonly RichTextBox rich = new()
    {
        AccessibleName = "Formatted draft", Dock = DockStyle.Fill, HideSelection = false, Font = new Font("Segoe UI", 12)
    };
    private readonly TextBox plain = new() { AccessibleName = "Plain draft", Dock = DockStyle.Fill };
    private readonly TextBox paste = new() { AccessibleName = "Copied preview", Dock = DockStyle.Fill, Multiline = true };
    private readonly string path;
    private readonly bool multilineAccept;
    private string initialRtf = "";
    private string? clipboardTextAtPaste;

    public WritingFixture(string path, bool multilineAccept, bool rtl, bool atEdge)
    {
        this.path = path;
        this.multilineAccept = multilineAccept;
        if (rtl) paste.RightToLeft = RightToLeft.Yes;
        Text = multilineAccept ? "TypeOn Multiline Accept Fixture" : "TypeOn Multilingual Writing Fixture";
        ClientSize = new Size(760, 440);
        StartPosition = FormStartPosition.CenterScreen;
        if (atEdge)
        {
            Load += (_, _) =>
            {
                var work = Screen.FromControl(this).WorkingArea;
                Left = rtl ? work.Right - Width : work.Left;
            };
        }
        rich.Text = $"{Heading}\n{Passage}\n\n{Second}\n{Footer}";
        plain.Text = Passage;
        if (multilineAccept)
        {
            paste.AccessibleName = "Multiline draft";
            paste.HideSelection = false;
            paste.Text = MultilinePrefix + MultilineSelection + MultilineSuffix;
            paste.ClearUndo();
        }
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(16), RowCount = 5, ColumnCount = 1 };
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 70));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 30));
        layout.Controls.Add(new Label { Text = multilineAccept ? "Ctrl+4 selects the two sentences in the multiline draft." :
            "Ctrl+1 selects formatted text. Ctrl+2 selects both paragraphs. Ctrl+3 selects the plain draft.", AutoSize = true });
        layout.Controls.Add(rich);
        layout.Controls.Add(plain);
        layout.Controls.Add(new Label { Text = paste.AccessibleName, AutoSize = true });
        layout.Controls.Add(paste);
        Controls.Add(layout);
        Shown += (_, _) =>
        {
            rich.Select(0, Heading.Length);
            using var bold = new Font(rich.Font, FontStyle.Bold);
            rich.SelectionFont = bold;
            int product = rich.Text.IndexOf("Atlas Pro", StringComparison.Ordinal);
            rich.Select(product, "Atlas Pro".Length);
            using var italic = new Font(rich.Font, FontStyle.Italic);
            rich.SelectionFont = italic;
            rich.SelectionColor = Color.DarkBlue;
            int footer = rich.Text.IndexOf(Footer, StringComparison.Ordinal);
            rich.Select(footer, Footer.Length);
            rich.SelectionColor = Color.DarkGreen;
            rich.Select(0, 0);
            rich.ClearUndo();
            plain.ClearUndo();
            initialRtf = Digest(rich.Rtf);
            rich.TextChanged += (_, _) => Save();
            plain.TextChanged += (_, _) => Save();
            paste.TextChanged += (_, _) => Save();
            paste.KeyDown += (_, key) =>
            {
                if (key.KeyData != (Keys.Control | Keys.V)) return;
                try { clipboardTextAtPaste = Clipboard.GetText(TextDataFormat.UnicodeText); }
                catch (System.Runtime.InteropServices.ExternalException) { clipboardTextAtPaste = null; }
            };
            rich.SelectionChanged += (_, _) => Save();
            SelectFixture(multilineAccept ? 4 : 1);
        };
    }

    protected override bool ProcessCmdKey(ref Message message, Keys key)
    {
        int digit = (int)(key & Keys.KeyCode) - (int)Keys.D0;
        if ((key & Keys.Modifiers) == Keys.Control && digit >= 1 && digit <= (multilineAccept ? 4 : 3))
        {
            SelectFixture(digit);
            return true;
        }
        return base.ProcessCmdKey(ref message, key);
    }

    private void SelectFixture(int selection)
    {
        if (selection == 4)
        {
            paste.Focus();
            paste.Select(MultilinePrefix.Length, MultilineSelection.Length);
        }
        else if (selection == 3)
        {
            plain.Focus();
            plain.SelectAll();
        }
        else
        {
            rich.Focus();
            rich.Select(Heading.Length + 1, selection == 1 ? Passage.Length : Passage.Length + Second.Length + 2);
        }
        Save();
    }

    private void Save()
    {
        if (initialRtf.Length == 0) return;
        var result = new
        {
            RichText = rich.Text,
            SelectedRichText = rich.SelectedText,
            PlainText = plain.Text,
            CopiedPreview = paste.Text,
            ClipboardTextAtPaste = clipboardTextAtPaste,
            MultilineDraft = multilineAccept ? paste.Text : null,
            MultilineSelectionStart = multilineAccept ? paste.SelectionStart : (int?)null,
            MultilineSelectedText = multilineAccept ? paste.SelectedText : null,
            MultilineCanUndo = multilineAccept ? paste.CanUndo : (bool?)null,
            OriginalRtfSha256 = initialRtf,
            CurrentRtfSha256 = Digest(rich.Rtf),
        };
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(path + ".tmp", path, overwrite: true);
    }

    private static string Digest(string? text) => Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(text ?? throw new InvalidOperationException("The RichEdit control did not return RTF."))));
}
