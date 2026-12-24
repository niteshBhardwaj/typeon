using System.Runtime.InteropServices;

namespace WritingAssistant.Focus;

internal sealed partial class ComposerEdit
{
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
            // A new copy can have identical text. Check the sequence under
            // the read lock before reading data or arming restoration.
            if (copiedSequence == 0 || GetClipboardSequenceNumber() != copiedSequence)
                return false;
            nint handle = GetClipboardData(13); // CF_UNICODETEXT
            if (handle == 0 || GlobalSize(handle) < (nuint)((expected.Length + 1) * sizeof(char)))
                return false;
            nint pointer = GlobalLock(handle);
            if (pointer == 0)
                return false;
            try
            {
                return Marshal.ReadInt16(pointer, expected.Length * sizeof(char)) == 0 &&
                    Marshal.PtrToStringUni(pointer, expected.Length) == expected &&
                    GetClipboardSequenceNumber() == copiedSequence;
            }
            finally { GlobalUnlock(handle); }
        }
        finally { CloseClipboard(); }
    }
}
