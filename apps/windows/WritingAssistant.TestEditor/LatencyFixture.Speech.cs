using System.Runtime.InteropServices;
using System.Text.Json;

namespace WritingAssistant.TestEditor;

internal sealed partial class LatencyFixture
{
    private async Task RunSpeechFixture(string output, int owner, bool reviewKeyboard)
    {
        const string original = "We was ready. Use teh other box.";
        const string corrected = "We were ready. Use teh other box.";
        const string otherDraft = "In draft B: We was ready.";
        using var draftB = new TextBox { Text = otherDraft, AccessibleName = "Draft B", Dock = DockStyle.Bottom };
        Controls.Add(draftB);
        Text = "TypeOn Screen Reader Test Editor";
        editor.AccessibleName = "Draft A";
        editor.Text = original;
        Activate();
        editor.Focus();
        editor.Select(editor.TextLength, 0);
        nint host = Handle;
        await WaitForReviewTarget(host, owner, requireLauncher: !reviewKeyboard);
        GetCursorPos(out Point cursor);
        try
        {
            OpenReview(host, owner, reviewKeyboard);
            nint card = await WaitForReview(owner);
            await Task.Delay(1700);
            byte[][]? initialRows = reviewKeyboard ? null : ReadLauncherRows(card);
            SendKey(card, 0x28); // Down to the spelling issue.
            await Task.Delay(1500);
            if (initialRows is not null)
            {
                var changed = ReadLauncherRows(card);
                if (MatchesColors(initialRows[0], changed[0]) || MatchesColors(initialRows[1], changed[1]))
                    throw new InvalidOperationException("Moving the selection did not update both suggestion rows.");
            }
            SendKey(card, 0x09); // Tab to its alternatives.
            await Task.Delay(1200);
            SendKey(card, 0x28, 0x12); // Alt+Down opens the list.
            await Task.Delay(1500);
            SendKey(card, 0x28);
            await Task.Delay(1500);
            SendEscape(card);
            await Task.Delay(700);
            SendEscape(card);
            await WaitForEditor(host);
            string dismissed = editor.Text;
            await WaitForReviewTarget(host, owner, requireLauncher: !reviewKeyboard);
            await Task.Delay(200);
            OpenReview(host, owner, reviewKeyboard);
            card = await WaitForReview(owner);
            await Task.Delay(1200);
            SendKey(card, 0x09); // Tab from the first issue to Accept.
            await Task.Delay(1100);
            SendKey(card, 0x20);
            await WaitForEditor(host);
            await Task.Delay(2300);
            string applied = editor.Text;
            if (!reviewKeyboard)
            {
                // The launcher rechecks after acceptance and focuses the
                // remaining spelling issue. Return to the draft before Undo.
                SendEscape(await WaitForReview(owner));
                await WaitForEditor(host);
            }
            SendKey(host, 0x5a, 0x11); // Ctrl+Z in the native editor.
            await Task.Delay(1000);
            string undone = editor.Text;
            if (dismissed != original || applied != corrected || undone != original || draftB.Text != otherDraft || !editor.Focused)
                throw new InvalidOperationException($"Unexpected fixture state. Dismissed: {dismissed}, applied: {applied}, undone: {undone}, other draft: {draftB.Text}.");
            File.WriteAllText(output, JsonSerializer.Serialize(new
            {
                timestamp = DateTimeOffset.Now, original, dismissed, applied, undone, draftB = draftB.Text,
                focusRestored = editor.Focused,
            }, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
        }
        finally
        {
            if (GetForegroundWindow() == host || ForegroundRoot() == ReviewWindow(owner))
                SetCursorPos(cursor.X, cursor.Y);
        }
    }

    private static byte[][] ReadLauncherRows(nint card)
    {
        var rows = new byte[2][];
        for (int index = 0; index < rows.Length; index++)
        {
            EnsureForeground(card);
            var area = ReviewContentArea(card, index);
            rows[index] = CopyGlyph(area);
            FindTextBoundaries(area.Width, rows[index]);
        }
        return rows;
    }

    private static void OpenReview(nint host, int owner, bool keyboard)
    {
        if (!keyboard)
        {
            ClickLauncher(host, owner);
            return;
        }
        EnsureForeground(host);
        const ushort control = 0x11, shift = 0x10, f7 = 0x76;
        Input[] keys =
        [
            new() { Type = 1, KeyCode = control }, new() { Type = 1, KeyCode = shift }, new() { Type = 1, KeyCode = f7 },
            new() { Type = 1, KeyCode = f7, Flags = 2 }, new() { Type = 1, KeyCode = shift, Flags = 2 },
            new() { Type = 1, KeyCode = control, Flags = 2 },
        ];
        if (SendInput((uint)keys.Length, keys, Marshal.SizeOf<Input>()) != keys.Length)
            throw new InvalidOperationException("The synthetic review shortcut was not delivered.");
    }

    private static void SendKey(nint window, ushort key, ushort? modifier = null)
    {
        EnsureForeground(window);
        // NVDA uses the numeric keypad for navigation. Send dedicated arrow keys.
        uint extended = key is >= 0x25 and <= 0x28 ? 1u : 0u;
        var down = new Input { Type = 1, KeyCode = key, Flags = extended };
        var up = new Input { Type = 1, KeyCode = key, Flags = extended | 2 };
        Input[] keys = modifier is ushort code
            ? [new() { Type = 1, KeyCode = code }, down, up, new() { Type = 1, KeyCode = code, Flags = 2 }]
            : [down, up];
        if (SendInput((uint)keys.Length, keys, Marshal.SizeOf<Input>()) != keys.Length)
            throw new InvalidOperationException("Windows declined the fixture keystroke.");
    }
}
