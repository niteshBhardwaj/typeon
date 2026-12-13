using System.Runtime.InteropServices;
using Interop.UIAutomationClient;

namespace WritingAssistant.Focus;

// A Chromium edit has no child EDIT handle. Select only the verified range
// and use one native paste, so the editor owns history and its change events.
internal sealed class ComposerEdit(FocusedParagraph snapshot, Func<bool>? permitted = null) : IReviewHost
{
    private readonly IUIAutomation2 automation = WindowsFocusSource.CreateAutomation();
    private (int Start, int End)? selected;
    internal bool Dispatched { get; private set; }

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
    public bool HasSelection(int start, int end) => Selection() == (start, end);

    public bool Select(int start, int end)
    {
        string draft = snapshot.ComposerText;
        if (Current()?.PrepareSelection?.Invoke(draft, new(start, end, draft[start..end])) is not { } exact ||
            !NativeEditHost.IsActive(snapshot))
            return false;
        exact.Select();
        for (int attempt = 0; attempt < 8 && NativeEditHost.IsActive(snapshot); attempt++)
        {
            if (exact.IsSelected() && HasSelection(start, end))
            {
                selected = (start, end);
                return true;
            }
            Thread.Sleep(15);
        }
        return false;
    }

    public void Replace(string replacement)
    {
        if (Dispatched || selected is not { } range || !HasSelection(range.Start, range.End) || !ModifiersReleased())
            return;
        var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
        data.SetText(replacement);
        var options = new Windows.ApplicationModel.DataTransfer.ClipboardContentOptions
            { IsAllowedInHistory = false, IsRoamable = false };
        if (permitted?.Invoke() == false || !NativeEditHost.IsActive(snapshot) ||
            !Windows.ApplicationModel.DataTransfer.Clipboard.SetContentWithOptions(data, options))
            return;
        Windows.ApplicationModel.DataTransfer.Clipboard.Flush();
        uint copiedSequence = GetClipboardSequenceNumber();
        if (copiedSequence == 0 || !ClipboardMatches(replacement) || !HasSelection(range.Start, range.End) ||
            !ModifiersReleased() || permitted?.Invoke() == false || GetClipboardSequenceNumber() != copiedSequence ||
            !NativeEditHost.IsActive(snapshot))
            return;
        // Never type the replacement or send Enter into a message composer.
        Input[] paste = [new(0x11), new(0x56), new(0x56, 2), new(0x11, 2)];
        Dispatched = true;
        if (SendInput((uint)paste.Length, paste, Marshal.SizeOf<Input>()) != paste.Length)
            return;
        for (int i = 0; i < 24; i++)
        {
            Thread.Sleep(20);
            if (Read() != snapshot.ComposerText)
                break;
        }
    }

    // Another application can replace the data before Flush returns. A
    // sequence number alone cannot tell whether we still own that text.
    private static bool ClipboardMatches(string expected)
    {
        if (!OpenClipboard(0))
            return false;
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
