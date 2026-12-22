using System.Runtime.InteropServices;

namespace WritingAssistant.Focus;

// A short-lived snapshot for an explicit composer Paste on the STA worker.
// Never request data from an unknown format or keep clipboard text in a string.
internal sealed partial class PasteBackup : IDisposable
{
    private readonly Dictionary<uint, nint> copies = [];
    private uint ownedSequence;
    private const uint Unicode = 13;

    // Format names are session metadata. Resolving one never opens the clipboard.
    private static string? FormatName(uint id)
    {
        var name = new System.Text.StringBuilder(256);
        return GetClipboardFormatNameW(id, name, name.Capacity) > 0 ? name.ToString() : null;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetClipboardFormatNameW(uint format, System.Text.StringBuilder name, int capacity);

    internal static PasteBackup? Capture(uint sequence, out bool blocked)
    {
        // Only deliberately unsupported formats may use the warned paste
        // path without a backup. A failed read of supported data must stop.
        blocked = true;
        if (sequence == 0) return null;
        for (int attempt = 0; !OpenClipboard(0); attempt++)
        {
            if (attempt >= 5 || GetClipboardSequenceNumber() != sequence) return null;
            Thread.Sleep(10);
        }
        var backup = new PasteBackup();
        bool complete = false;
        try
        {
            if (sequence != GetClipboardSequenceNumber()) return null;
            int count = CountClipboardFormats();
            if (count > 6) { blocked = false; return null; }
            for (uint id = EnumClipboardFormats(0); id != 0; id = EnumClipboardFormats(id))
            {
                // Registered IDs vary by session. Only accept known HGLOBAL
                // text formats, never parse the HTML or RTF payload.
                if (id is not (1 or 7 or Unicode or 16))
                {
                    if (id < 0xC000) { blocked = false; return null; }
                    string? name = FormatName(id);
                    if (name is null) return null;
                    if (name is not ("HTML Format" or "Rich Text Format")) { blocked = false; return null; }
                }
                if (!backup.copies.TryAdd(id, 0)) return null;
            }
            if (count != backup.copies.Count) return null;
            if (count != 0 && !backup.copies.ContainsKey(Unicode)) { blocked = false; return null; }
            foreach (uint id in backup.copies.Keys)
            {
                nint data = GetClipboardData(id);
                if (data == 0 || GlobalSize(data) is 0 or > 1048576) return null;
                if ((backup.copies[id] = OleDuplicateData(data, id, 2)) == 0) return null;
            }
            complete = sequence == GetClipboardSequenceNumber();
            blocked = !complete;
            return complete ? backup : null;
        }
        finally
        {
            CloseClipboard();
            if (!complete) backup.Dispose();
        }
    }

    // Arm only after checking the actual published text. Disarm while the
    // browser might still consume Ctrl+V, including an unconfirmed dispatch.
    internal void RestoreOnDispose(uint sequence) => ownedSequence = sequence;

    private void Restore()
    {
        if (ownedSequence == 0 || GetClipboardSequenceNumber() != ownedSequence) return;
        // EmptyClipboard with a null owner prevents SetClipboardData.
        nint owner = CreateWindowExW(0, "STATIC", "", 0, 0, 0, 0, 0, -3, 0, 0, 0);
        if (owner == 0) return;
        try
        {
            for (int attempt = 0; !OpenClipboard(owner); attempt++)
            {
                if (attempt >= 5 || GetClipboardSequenceNumber() != ownedSequence) return;
                Thread.Sleep(10);
            }
            try
            {
                // Validate and replace under the same lock. Never roll back a newer copy.
                if (GetClipboardSequenceNumber() != ownedSequence || !EmptyClipboard()) return;
                // Keep the source's preferred representation first for the
                // next application that chooses among rich and plain text.
                foreach (uint id in copies.Keys)
                {
                    // A rejected handle is still ours. Retry just this format
                    // once under the same lock, without replaying the paste.
                    nint handle = copies[id];
                    if (SetClipboardData(id, handle) != 0 || SetClipboardData(id, handle) != 0)
                        copies[id] = 0;
                }
            }
            finally { CloseClipboard(); }
        }
        finally { DestroyWindow(owner); }
    }

    public void Dispose()
    {
        try { Restore(); }
        finally
        {
            ownedSequence = 0;
            foreach (nint copy in copies.Values)
                if (copy != 0) GlobalFree(copy);
            copies.Clear();
        }
    }

    [DllImport("ole32.dll")] private static extern nint OleDuplicateData(nint source, uint format, uint flags);
    [DllImport("kernel32.dll")] private static extern nuint GlobalSize(nint handle);
    [DllImport("kernel32.dll")] private static extern nint GlobalFree(nint handle);
}
