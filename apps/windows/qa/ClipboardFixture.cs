#if TYPEON_CLIPBOARD_FIXTURE
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

// No user32 clipboard entry points are compiled into this test executable.
public sealed partial class ResponseClipboard
{
    static readonly SortedDictionary<uint, IntPtr> data = new SortedDictionary<uint, IntPtr>();
    static bool locked;
    static uint serial = 1;
    static uint GetClipboardSequenceNumber() { return serial; }
    static int CountClipboardFormats() { return data.Count; }
    static uint RegisterClipboardFormat(string name) { return name.EndsWith("URL") ? 50001u : 50002u; }
    static uint EnumClipboardFormats(uint previous) {
        foreach (uint id in data.Keys) if (id > previous) return id;
        return 0;
    }
    static bool OpenClipboard(IntPtr owner) {
        if (locked) return false;
        locked = true;
        return true;
    }
    public static bool CloseClipboard() { locked = false; return true; }
    static bool EmptyClipboard() {
        if (!locked) throw new Exception("Unlocked clear.");
        foreach (var handle in data.Values) GlobalFree(handle);
        data.Clear();
        serial++;
        return true;
    }
    static IntPtr GetClipboardData(uint id) { return data.ContainsKey(id) ? data[id] : IntPtr.Zero; }
    static IntPtr SetClipboardData(uint id, IntPtr handle) {
        if (!locked) throw new Exception("Unlocked write.");
        data.Add(id, handle);
        serial++;
        return handle;
    }
    static void Put(uint id, byte[] bytes) {
        var handle = GlobalAlloc(0x42, (UIntPtr)bytes.Length);
        Marshal.Copy(bytes, 0, GlobalLock(handle), bytes.Length);
        GlobalUnlock(handle);
        SetClipboardData(id, handle);
    }
    static void Write(string text, bool extraFormats) {
        if (!OpenClipboard((IntPtr)1)) throw new Exception("Leaked clipboard lock.");
        EmptyClipboard();
        Put(13, Encoding.Unicode.GetBytes(text + "\0"));
        if (extraFormats) {
            Put(1, new byte[] {65, 0});
            Put(7, new byte[] {65, 0});
            Put(16, BitConverter.GetBytes(1033));
        }
        CloseClipboard();
    }
    static void Reject(Action action) {
        uint before = serial;
        try { action(); }
        catch (InvalidOperationException) {
            if (!locked && serial == before) return;
        }
        throw new Exception("Unsafe clipboard operation.");
    }
    static int Main() {
        try {
            var window = (IntPtr)1;
            var empty = new ResponseClipboard(window, false);
            empty.SeedEmpty("sample");
            Reject(() => empty.SeedEmpty("again"));
            if (empty.VerifyAndRestore("sample") != 0 || data.Count != 0) throw new Exception("Expected empty clipboard.");
            const string original = "Caf\u00e9 \ud83d\udcdd\r\nSecond line";
            Write(original, true);
            Reject(() => new ResponseClipboard(window, false));
            var saved = new ResponseClipboard(window, true);
            if (saved.WasRestored()) throw new Exception("Unchanged clipboard counted as a restore.");
            Write("different", true);
            if (saved.WasRestored()) throw new Exception("Different text counted as a restore.");
            Write(original, false);
            if (saved.WasRestored()) throw new Exception("Lost formats counted as a restore.");
            Write(original, true);
            if (!saved.WasRestored()) throw new Exception("Missed exact clipboard restore.");
            Reject(() => saved.SeedEmpty("overwrite"));
            Reject(() => saved.VerifyAndRestore(original));
            for (int i = 0; i < 8; i++) {
                saved.CheckUnchanged();
                string sample = "sample " + i;
                Write(sample, false);
                if (saved.VerifyAndRestore(sample) != 4 || data.Count != 4 ||
                    Encoding.Unicode.GetString(Read(13)).Split('\0')[0] != original)
                    throw new Exception("Lost original clipboard formats.");
            }
            if (!OpenClipboard(window)) throw new Exception("Leaked clipboard lock.");
            Put(50001, Encoding.UTF8.GetBytes("https://example.invalid/\0"));
            Put(50002, new byte[] { 0, 1, 255, 0, 7, 0, 0, 0 });
            CloseClipboard();
            saved = new ResponseClipboard(window, true);
            Write("replacement", false);
            if (saved.VerifyAndRestore("replacement") != 6 || data.Count != 6 ||
                Read(50002)[2] != 255 || Read(50002)[4] != 7 ||
                Encoding.UTF8.GetString(Read(50001)).TrimEnd('\0') != "https://example.invalid/")
                throw new Exception("Lost Chromium source metadata.");
            Write("other application", false);
            Reject(saved.CheckUnchanged);
            Reject(() => saved.VerifyAndRestore("sample"));
            OpenClipboard(window);
            EmptyClipboard();
            Put(49161, new byte[] {1});
            Put(49171, new byte[] {2});
            CloseClipboard();
            Reject(() => new ResponseClipboard(window, true));
            Reject(() => new ResponseClipboard(window, false));
            Console.WriteLine("Passed empty default, eight four-format Unicode restores, six-format Chromium restore, concurrent change and OLE metadata rejection.");
            return 0;
        } catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        finally { if (!locked) OpenClipboard((IntPtr)1); EmptyClipboard(); CloseClipboard(); }
    }
}
#endif
