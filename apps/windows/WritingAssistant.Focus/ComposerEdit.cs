using System.Runtime.InteropServices;
using Interop.UIAutomationClient;

namespace WritingAssistant.Focus;

// A Chromium edit has no child EDIT handle. Select only the verified range
// and use one native paste, so the editor owns history and its change events.
internal sealed class ComposerEdit(FocusedParagraph snapshot, Func<bool>? permitted = null,
    (int Start, int End)? originalSelection = null) : IReviewHost
{
    private readonly IUIAutomation2 automation = WindowsFocusSource.CreateAutomation();
    private (int Start, int End)? selected;
    private uint? selectionSequence;
    internal bool Dispatched { get; private set; }
    // Keep the exact read used to authorize clipboard restoration. A second
    // cross-process read may observe a later edit or an unavailable provider.
    internal string? ConfirmedText { get; private set; }
    internal string FailureHint { get; private set; } = "Check that the original editor is active.";

    internal static bool IsHost(string name) =>
        name.Equals("T3 Code (Beta)", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("T3 Code", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("t3code", StringComparison.OrdinalIgnoreCase);

    private PreparedParagraph? Current()
    {
        if (!snapshot.UsesComposerPaste || snapshot.CopyOnly || permitted?.Invoke() == false || !NativeEditHost.IsActive(snapshot))
            return null;
        return WindowsFocusSource.FindReviewField(automation, snapshot)?.PrepareComposer();
    }

    public bool IsCurrent => Current() is not null;
    public string? Read() => Current()?.Read();
    internal (int Start, int End)? Selection() => Current()?.SelectionOffsets?.Invoke(snapshot.ComposerText);
    public bool HasSelection(int start, int end) =>
        selected == (0, 0) && start == 0 && end == 0 ? BlankStillFocused() : Selection() == (start, end);

    // TipTap exposes a single structural LF in an untouched T3 composer.
    // Never trim actual whitespace or apply this convention to other fields.
    internal static bool IsBlankSurface(string? className, string text) =>
        text is "" or "\n" && className?.Split(' ').Contains("composer-tiptap", StringComparer.Ordinal) == true;

    // A blank Chromium text area can expose an object replacement character
    // in TextPattern and an empty Value. A contenteditable <br> exposes LF.
    internal static bool IsBlankWebSurface(string text, string? value, bool group) =>
        text is "" or "\uFFFC" or "\n" &&
        (group ? value is null : value == "" || text == "\n" && value == "\n");

    // Chromium can expose just the first letter of a labelled blank textarea
    // through TextPattern. A real keystroke must always win over the label.
    internal static bool IsLabelArtifact(string text, string? value, string? label) =>
        value == "" && text.Length == 1 && char.IsLetter(text[0]) &&
        label is { Length: > 1 } && label[0] == text[0];

    internal static bool IsGmailPlaceholder(string text) => text.Length is > 0 and <= 8 &&
        text.All(c => c is '\u200B' or '\uFEFF' or '\u200E' or '\u200F' or '\uFFFC' or '\n' or '\r') &&
        text.Any(c => c is not ('\n' or '\r'));

    private bool BlankStillFocused() => Current() is { } field &&
        field.MatchesBlankComposer?.Invoke(snapshot.ComposerText) == true &&
        field.SelectionOffsets?.Invoke(snapshot.ComposerText) == (0, 0);

    // A collapsed range has no text to search for. Never move the caret to
    // prepare a blank insert. Selection() verifies the entire composer too.
    internal bool PrepareBlank()
    {
        if (!BlankStillFocused()) return false;
        selected = (0, 0);
        return true;
    }

    public bool Select(int start, int end)
    {
        // A zero sequence cannot establish ownership, even on an apparently
        // empty clipboard. Do not move the caret for a paste we must refuse.
        selectionSequence = GetClipboardSequenceNumber();
        if (!ClipboardStillCurrent(selectionSequence.Value)) return false;
        FailureHint = "The editor did not confirm the selected passage.";
        string draft = snapshot.ComposerText;
        var span = new UnderlineSpan(start, end, draft[start..end]);
        bool Active() => permitted?.Invoke() != false && NativeEditHost.IsActive(snapshot) &&
            ClipboardStillCurrent(GetClipboardSequenceNumber());
        if (!ConfirmRange(originalSelection, (start, end), Active, Selection,
            () => Current()?.PrepareSelection?.Invoke(draft, span), Thread.Sleep))
            return false;
        selected = (start, end);
        return true;
    }

    private bool ClipboardStillCurrent(uint current)
    {
        if (current != 0 && (selectionSequence is null || selectionSequence == current)) return true;
        FailureHint = current == 0
            ? "Windows could not verify the clipboard."
            : "The clipboard changed during selection.";
        return false;
    }

    internal static bool ConfirmRange((int Start, int End)? original, (int Start, int End) target,
        Func<bool> active, Func<(int Start, int End)?> read, Func<PreparedSelection?> prepare, Action<int> wait,
        TimeProvider? clock = null)
    {
        // Chromium can restore the caret asynchronously after the popup yields
        // focus. Only repeat a range request from the verified original caret.
        // Both prepare and read validate the full document against the snapshot.
        clock ??= TimeProvider.System;
        long started = clock.GetTimestamp();
        bool Expired() => clock.GetElapsedTime(started).TotalSeconds >= 1;
        // Some browser editors expose the current selection but cannot create
        // an equivalent writable range. Never disturb an exact user selection.
        // read validates the complete draft. Replace checks it again before paste.
        if (original == target && target.Start < target.End)
            return active() && read() == target && active() && !Expired();
        for (int request = 0; request < 2; request++)
        {
            if (Expired()) return false;
            if (!active() || prepare() is not { } range || !active())
                return false;
            // Preparing a UIA range can yield to a caret move. Recheck the
            // saved selection even on the first request, before changing it.
            if (original is not null && (read() != original || !active()))
                return false;
            if (Expired()) return false;
            range.Select();
            // Inline corrections have no saved selection and cannot reselect.
            // Allow a slow browser to acknowledge the one range request. Stop
            // as soon as we observe an intervening selection or lost access.
            int polls = original is null ? 24 : 8;
            (int Start, int End)? observed = null;
            for (int attempt = 0; attempt < polls; attempt++)
            {
                if (Expired() || !active()) return false;
                var current = read();
                if (Expired()) return false;
                if (original is null)
                {
                    if (current is null || observed is not null && current != observed && current != target)
                        return false;
                    observed = current;
                }
                if (current == target && range.IsSelected() && active())
                    return !Expired();
                // A later acknowledgement must not override an intervening
                // user selection. Inline suggestions have no saved caret.
                if (original is not null && current != original && current != target)
                    return false;
                // Keep the first checks quick. A fast UIA provider can still
                // take most of the budget to acknowledge an inline selection.
                if (attempt + 1 < polls || original is { } point && point.Start == point.End && request == 0)
                    wait(original is null && attempt >= 6 ? 50 : 15);
            }
            if (original is not { } caret || caret.Start != caret.End)
                return false;
        }
        return false;
    }

    public void Replace(string replacement)
    {
        uint before = GetClipboardSequenceNumber();
        if (!ClipboardStillCurrent(before)) return;
        FailureHint = "Check the selection and release any shortcut keys.";
        if (Dispatched || selected is not { } range || !HasSelection(range.Start, range.End) || !ModifiersReleased())
            return;
        FailureHint = "Check that the clipboard is available.";
        using var backup = PasteBackup.Capture(before, out bool blocked);
        if (blocked)
        {
            FailureHint = "TypeOn couldn’t back up the clipboard safely.";
            return;
        }
        var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
        data.SetText(replacement);
        var options = new Windows.ApplicationModel.DataTransfer.ClipboardContentOptions
            { IsAllowedInHistory = false, IsRoamable = false };
        // UIA selection checks can block. Do not overwrite a newer clipboard
        // item copied while validating this range.
        if (permitted?.Invoke() == false || !NativeEditHost.IsActive(snapshot) || GetClipboardSequenceNumber() != before ||
            !Windows.ApplicationModel.DataTransfer.Clipboard.SetContentWithOptions(data, options))
            return;
        Windows.ApplicationModel.DataTransfer.Clipboard.Flush();
        uint copiedSequence = GetClipboardSequenceNumber();
        if (copiedSequence == 0 || !ClipboardMatches(replacement, copiedSequence))
            return;
        backup?.RestoreOnDispose(copiedSequence);
        FailureHint = "Check that the selection and clipboard have not changed.";
        if (!HasSelection(range.Start, range.End) ||
            !ModifiersReleased() || permitted?.Invoke() == false || GetClipboardSequenceNumber() != copiedSequence ||
            !NativeEditHost.IsActive(snapshot))
            return;
        // Never type the replacement or send Enter into a message composer.
        Input[] paste = [new(0x11), new(0x56), new(0x56, 2), new(0x11, 2)];
        FailureHint = "Windows did not accept the paste shortcut.";
        ConfirmedText = DispatchOnce((uint)paste.Length,
            () => SendInput((uint)paste.Length, paste, Marshal.SizeOf<Input>()),
            sent => Dispatched = sent, sequence => backup?.RestoreOnDispose(sequence), copiedSequence,
            snapshot.ComposerText, range, replacement, Read, Thread.Sleep);
    }

    // Zero events means no paste can be pending. A partial send is ambiguous.
    // Never resend input, and never restore over a newer clipboard sequence.
    internal static string? DispatchOnce(uint count, Func<uint> send, Action<bool> dispatched,
        Action<uint> restore, uint sequence, string draft, (int Start, int End) range,
        string replacement, Func<string?> read, Action<int> wait, TimeProvider? clock = null)
    {
        restore(0);
        dispatched(true);
        uint sent = send();
        if (sent == 0)
        {
            dispatched(false);
            restore(sequence);
            return null;
        }
        if (sent != count) return null;
        // Each UI Automation read is cross-process. Limit elapsed polling
        // as well as attempts so a slow editor cannot multiply 24 timeouts.
        clock ??= TimeProvider.System;
        long started = clock.GetTimestamp();
        for (int i = 0; i < 24 && clock.GetElapsedTime(started).TotalSeconds < 1; i++)
        {
            // Fast UIA reads previously exhausted all 24 polls in 480 ms.
            // Keep common edits responsive and spread the rest across the budget.
            wait(i < 6 ? 20 : 48);
            if (clock.GetElapsedTime(started).TotalSeconds >= 1) return null;
            string? actual = read();
            if (actual == draft) continue;
            if (!ConfirmedPaste(draft, range, replacement, actual)) return null;
            restore(sequence);
            return actual;
        }
        return null;
    }

    internal static bool ConfirmedPaste(string draft, (int Start, int End) range, string replacement, string? actual)
    {
        if (actual is null || actual == draft) return false;
        // PrepareBlank verifies the whole surface. Its structural LF, object
        // marker or Gmail placeholder is not a suffix of the inserted draft.
        if (range == (0, 0))
            return actual.ReplaceLineEndings("\n") == replacement.ReplaceLineEndings("\n");
        // The browser can convert CRLF to LF or vice versa. Only the pasted
        // range can change representation. Both neighbors must match exactly.
        var prefix = draft.AsSpan(0, range.Start);
        var suffix = draft.AsSpan(range.End);
        var text = actual.AsSpan();
        if (text.Length < prefix.Length + suffix.Length || !text.StartsWith(prefix) || !text.EndsWith(suffix))
            return false;
        var inserted = text[prefix.Length..(text.Length - suffix.Length)];
        if (inserted.SequenceEqual(replacement)) return true;
        return replacement.Contains('\n') &&
            inserted.ToString().Replace("\r\n", "\n") == replacement.Replace("\r\n", "\n");
    }

    // Another application can replace the data before Flush returns. A
    // sequence number alone cannot tell whether we still own that text.
    private static bool ClipboardMatches(string expected, uint copiedSequence)
    {
        // Clipboard listeners can briefly hold the lock immediately after Flush.
        // Only retry acquiring the read lock on the paste worker, never the paste.
        for (int attempt = 0; !OpenClipboard(0); attempt++)
        {
            if (attempt >= 5 || GetClipboardSequenceNumber() != copiedSequence)
                return false;
            Thread.Sleep(10);
        }
        try
        {
            nint handle = GetClipboardData(13); // CF_UNICODETEXT
            if (handle == 0 || GlobalSize(handle) < (nuint)((expected.Length + 1) * sizeof(char)))
                return false;
            nint pointer = GlobalLock(handle);
            if (pointer == 0)
                return false;
            try
            {
                return Marshal.ReadInt16(pointer, expected.Length * sizeof(char)) == 0 &&
                    Marshal.PtrToStringUni(pointer, expected.Length) == expected;
            }
            finally { GlobalUnlock(handle); }
        }
        finally { CloseClipboard(); }
    }

    private static bool ModifiersReleased() => GetAsyncKeyState(0x10) >= 0 && GetAsyncKeyState(0x11) >= 0 &&
        GetAsyncKeyState(0x12) >= 0 && GetAsyncKeyState(0x5B) >= 0 && GetAsyncKeyState(0x5C) >= 0;

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct Input(ushort key, uint flags = 0)
    {
        [FieldOffset(0)] public uint Type = 1;
        [FieldOffset(8)] public ushort Key = key;
        [FieldOffset(12)] public uint Flags = flags;
    }

    [DllImport("user32.dll")] private static extern bool OpenClipboard(nint owner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern nint GetClipboardData(uint format);
    [DllImport("kernel32.dll")] private static extern nuint GlobalSize(nint handle);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint handle);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint handle);
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] inputs, int size);
}
