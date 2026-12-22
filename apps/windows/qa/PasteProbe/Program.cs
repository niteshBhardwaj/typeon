using System.Runtime.InteropServices;
using System.Text;

namespace WritingAssistant.Focus;

// The clipboard is in memory. Only format registration, format lookup and
// memory operations use Windows. Never open the desktop clipboard.
internal sealed partial class PasteBackup
{
    private static readonly Dictionary<uint, nint> data = [];
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint RegisterClipboardFormatW(string name);
    private static readonly uint HtmlId = RegisterClipboardFormatW("HTML Format");
    private static readonly uint RtfId = RegisterClipboardFormatW("Rich Text Format");
    private static uint serial = 1;
    private static bool locked;
    private static bool race;
    private static int denied;
    private static uint rejectOnce;
    private static uint GetClipboardSequenceNumber() => serial;
    private static bool incomplete;
    private static uint unavailable;
    private static int CountClipboardFormats() => data.Count;
    private static uint EnumClipboardFormats(uint previous) =>
        previous == 0 ? data.Keys.FirstOrDefault() : incomplete ? 0 :
            data.Keys.SkipWhile(id => id != previous).Skip(1).FirstOrDefault();
    private static nint GetClipboardData(uint id)
    {
        if (id >= 0xC000 && id != HtmlId && id != RtfId) throw new Exception("Read unknown clipboard payload");
        return id == unavailable ? 0 : data[id];
    }
    private static bool OpenClipboard(nint owner)
    {
        if (locked) throw new Exception("Leaked clipboard lock");
        if (denied > 0) { denied--; return false; }
        if (race) { serial++; race = false; }
        return locked = true;
    }
    private static void CloseClipboard() => locked = false;
    private static bool EmptyClipboard()
    {
        if (!locked) throw new Exception("Unlocked clear");
        foreach (var item in data.Values) GlobalFree(item);
        data.Clear();
        serial++;
        return true;
    }
    private static nint SetClipboardData(uint id, nint handle)
    {
        if (!locked) throw new Exception("Unlocked write");
        if (id == rejectOnce) { rejectOnce = 0; return 0; }
        serial++;
        data.Add(id, handle);
        return handle;
    }
    private static nint CreateWindowExW(params object[] args) => 1;
    private static void DestroyWindow(nint owner) { }
    [DllImport("kernel32.dll")] private static extern nint GlobalAlloc(uint flags, nuint size);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint handle);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint handle);

    private static void Put(uint id, byte[] value)
    {
        nint handle = GlobalAlloc(0x42, (nuint)value.Length);
        Marshal.Copy(value, 0, GlobalLock(handle), value.Length);
        GlobalUnlock(handle);
        SetClipboardData(id, handle);
    }
    private static void Write(string text, bool extra = false)
    {
        OpenClipboard(1);
        EmptyClipboard();
        Put(13, Encoding.Unicode.GetBytes(text + "\0"));
        if (extra)
        {
            Put(1, [65, 0]);
            Put(7, [65, 0]);
            Put(16, BitConverter.GetBytes(1033));
        }
        CloseClipboard();
    }
    private static void Expect(string text)
    {
        string? actual = Marshal.PtrToStringUni(GlobalLock(data[13]));
        GlobalUnlock(data[13]);
        if (actual != text) throw new Exception("Unexpected clipboard contents");
    }
    private static void ExpectBytes(uint id, byte[] expected)
    {
        byte[] actual = new byte[expected.Length];
        Marshal.Copy(GlobalLock(data[id]), actual, 0, actual.Length);
        GlobalUnlock(data[id]);
        if (!actual.SequenceEqual(expected)) throw new Exception("Changed rich clipboard bytes");
    }
    private static PasteBackup Save() => Capture(serial, out _) ?? throw new Exception("Failed to capture clipboard");
    static void Main()
    {
        if (HtmlId == RtfId || FormatName(HtmlId) != "HTML Format" || FormatName(RtfId) != "Rich Text Format")
            throw new Exception("Windows format resolution failed");
        Console.WriteLine("PASS native Windows HTML and RTF format lookup");
        try
        {
            using (var backup = Save())
            {
                Write("temporary");
                backup.RestoreOnDispose(serial);
            }
            if (data.Count != 0) throw new Exception("Empty restore failed");
            Console.WriteLine("PASS empty clipboard");
            const string original = "first line\r\ncafé 🎬";
            Write(original, true);
            uint stale = serial;
            using (var backup = Save())
            {
                Write("replacement");
                backup.RestoreOnDispose(serial);
            }
            Expect(original);
            if (data.Count != 4 || Capture(stale, out _) != null) throw new Exception("Format or stale check failed");
            denied = 3;
            using (var backup = Save())
            {
                Write("temporary");
                backup.RestoreOnDispose(serial);
                denied = 2;
            }
            Expect(original);
            denied = 6;
            if (Capture(serial, out bool blocked) != null || !blocked) throw new Exception("Missed clipboard contention");
            Expect(original);
            Console.WriteLine("PASS bounded retries on capture and restore, persistent lock reported");
            Console.WriteLine("PASS Unicode, text formats, stale capture");
            incomplete = true;
            if (Capture(serial, out blocked) != null || !blocked) throw new Exception("Incomplete enumeration permitted overwrite");
            incomplete = false;
            unavailable = 13;
            if (Capture(serial, out blocked) != null || !blocked) throw new Exception("Failed Unicode read permitted overwrite");
            unavailable = 0;
            Expect(original);
            using (Save()) { }
            Console.WriteLine("PASS incomplete enumeration and unavailable Unicode data block overwrite and release lock");
            using (var backup = Save())
            {
                Write("temporary");
                backup.RestoreOnDispose(serial);
                Write("new copy");
            }
            Expect("new copy");
            using (var backup = Save())
            {
                Write("temporary");
                backup.RestoreOnDispose(serial);
                race = true;
            }
            Expect("temporary");
            using (var backup = Save())
            {
                Write("pending");
                backup.RestoreOnDispose(serial);
                backup.RestoreOnDispose(0);
            }
            Expect("pending");
            OpenClipboard(1);
            Put(RegisterClipboardFormatW("HTML Format Extra"), [1, 2, 3]);
            CloseClipboard();
            if (Capture(serial, out blocked) != null || blocked) throw new Exception("Accepted unknown data");
            Console.WriteLine("PASS concurrent copy, lock race, pending paste, unsupported formats");
            string large = new('x', 524288);
            Write(large);
            if (Capture(serial, out blocked) != null || !blocked) throw new Exception("Oversized text permitted overwrite");
            Expect(large);
            Console.WriteLine("PASS text above backup limit remains intact");
            byte[] html = Encoding.UTF8.GetBytes("<b>café 🎬</b>\0");
            byte[] rtf = Encoding.ASCII.GetBytes("{\\rtf1\\b hello}\0");
            OpenClipboard(1);
            EmptyClipboard();
            Put(RtfId, rtf);
            Put(HtmlId, html);
            Put(13, Encoding.Unicode.GetBytes(original + "\0"));
            Put(16, BitConverter.GetBytes(1033));
            Put(1, [65, 0]);
            Put(7, [65, 0]);
            CloseClipboard();
            uint[] order = data.Keys.ToArray();
            using (var backup = Save())
            {
                Write("temporary");
                backup.RestoreOnDispose(serial);
                rejectOnce = HtmlId;
            }
            if (rejectOnce != 0 || !order.SequenceEqual(data.Keys)) throw new Exception("Clipboard priority changed");
            Console.WriteLine("PASS transient HTML restore rejection recovered in place");
            Expect(original);
            ExpectBytes(HtmlId, html);
            ExpectBytes(RtfId, rtf);
            unavailable = HtmlId;
            if (Capture(serial, out blocked) != null || !blocked) throw new Exception("Missing HTML allowed overwrite");
            unavailable = 0;
            using (var backup = Save())
            {
                Write("temporary");
                backup.RestoreOnDispose(serial);
                Write("user copy");
            }
            Expect("user copy");
            OpenClipboard(1);
            Put(uint.MaxValue, [1]);
            CloseClipboard();
            if (Capture(serial, out blocked) != null || !blocked) throw new Exception("Failed format lookup allowed overwrite");
            Console.WriteLine("PASS six formats, HTML and RTF bytes, format priority, missing rich data and newer copy");
        }
        finally { OpenClipboard(1); EmptyClipboard(); CloseClipboard(); }
    }
}
