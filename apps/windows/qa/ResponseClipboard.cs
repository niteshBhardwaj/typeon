using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

public sealed partial class ResponseClipboard {
#if !TYPEON_CLIPBOARD_FIXTURE
    [DllImport("user32.dll")] static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")] public static extern bool CloseClipboard();
    [DllImport("user32.dll")] static extern bool EmptyClipboard();
    [DllImport("user32.dll")] static extern uint EnumClipboardFormats(uint previous);
    [DllImport("user32.dll")] static extern int CountClipboardFormats();
    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] static extern IntPtr GetClipboardData(uint format);
    [DllImport("user32.dll")] static extern IntPtr SetClipboardData(uint format, IntPtr data);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern uint RegisterClipboardFormat(string name);
#endif
    [DllImport("kernel32.dll")] static extern UIntPtr GlobalSize(IntPtr data);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr data);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr data);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalFree(IntPtr data);

    readonly Dictionary<uint,byte[]> original = new Dictionary<uint,byte[]>();
    readonly IntPtr owner;
    uint sequence;
    public void Lock() {
        for (int i=0; i<50; i++) {
            if (OpenClipboard(owner)) return;
            Thread.Sleep(10);
        }
        throw new InvalidOperationException("Clipboard is busy.");
    }
    static byte[] Read(uint id) {
        var data = GetClipboardData(id);
        ulong size = GlobalSize(data).ToUInt64();
        if (size == 0 || size > 1048576) throw new InvalidOperationException("Unsupported clipboard payload.");
        var bytes = new byte[size];
        var p = GlobalLock(data);
        if (p == IntPtr.Zero) throw new InvalidOperationException("Cannot read clipboard.");
        try { Marshal.Copy(p, bytes, 0, bytes.Length); }
        finally { GlobalUnlock(data); }
        return bytes;
    }
    public ResponseClipboard(IntPtr window) : this(window, true) {}
    public ResponseClipboard(IntPtr window, bool allowText) {
        if (window == IntPtr.Zero) throw new ArgumentException("Missing clipboard owner.");
        owner = window;
        var supported = new HashSet<uint> { 1, 7, 13, 16,
            RegisterClipboardFormat("Chromium internal source RFH token"),
            RegisterClipboardFormat("Chromium internal source URL") };
        Lock();
        try {
            if (!allowText && CountClipboardFormats() != 0)
                throw new InvalidOperationException("Test requires an empty clipboard.");
            for (uint id = EnumClipboardFormats(0); id != 0; id = EnumClipboardFormats(id)) {
                if (!supported.Contains(id)) throw new InvalidOperationException("Use an empty or text-only clipboard.");
                original.Add(id, Read(id));
            }
            if (original.Count != CountClipboardFormats()) throw new InvalidOperationException("Incomplete clipboard snapshot.");
            if (original.Count > 0 && !original.ContainsKey(13))
                throw new InvalidOperationException("Missing Unicode clipboard text.");
            sequence = GetClipboardSequenceNumber();
        } finally { CloseClipboard(); }
    }
    public void CheckUnchanged() {
        if (sequence != GetClipboardSequenceNumber()) throw new InvalidOperationException("Clipboard changed before retry.");
    }
    // Only seed a previously empty clipboard. Keep the check and write under one lock.
    public void SeedEmpty(string sample) {
        if (String.IsNullOrEmpty(sample) || sample.Contains("\0")) throw new ArgumentException("Expected test text.");
        var bytes = System.Text.Encoding.Unicode.GetBytes(sample + "\0");
        Lock();
        IntPtr handle = IntPtr.Zero;
        try {
            CheckUnchanged();
            if (original.Count != 0 || CountClipboardFormats() != 0)
                throw new InvalidOperationException("Fixture requires an empty clipboard.");
            handle = GlobalAlloc(0x42, (UIntPtr)bytes.Length);
            var pointer = GlobalLock(handle);
            if (pointer == IntPtr.Zero) throw new InvalidOperationException("Cannot allocate test text.");
            try { Marshal.Copy(bytes, 0, pointer, bytes.Length); }
            finally { GlobalUnlock(handle); }
            if (!EmptyClipboard() || SetClipboardData(13, handle) == IntPtr.Zero)
                throw new InvalidOperationException("Cannot seed test text.");
            handle = IntPtr.Zero;
        } finally {
            if (handle != IntPtr.Zero) GlobalFree(handle);
            CloseClipboard();
        }
    }
    // The application can restore plain text itself. Verify every format
    // before accepting that outcome, without rewriting an identical clipboard.
    public bool WasRestored() {
        Lock();
        try {
            uint current = GetClipboardSequenceNumber();
            if (current == 0 || sequence == current || CountClipboardFormats() != original.Count) return false;
            int verified = 0;
            for (uint id = EnumClipboardFormats(0); id != 0; id = EnumClipboardFormats(id)) {
                if (!original.ContainsKey(id) || !System.Linq.Enumerable.SequenceEqual(original[id], Read(id))) return false;
                verified++;
            }
            if (verified != original.Count || GetClipboardSequenceNumber() != current) return false;
            sequence = current;
            return true;
        } finally { CloseClipboard(); }
    }
    public int VerifyAndRestore(string expected) {
        if (String.IsNullOrEmpty(expected) || expected.Contains("\0")) throw new ArgumentException("Expected a test phrase.");
        Lock();
        var buffers = new Dictionary<uint,IntPtr>();
        try {
            uint current = GetClipboardSequenceNumber();
            if (sequence == current || current == 0 ||
                System.Text.Encoding.Unicode.GetString(Read(13)).Split('\0')[0] != expected)
                throw new InvalidOperationException("Unexpected clipboard. Leaving it untouched.");
            foreach (var pair in original) {
                var h = GlobalAlloc(2, (UIntPtr)pair.Value.Length);
                buffers.Add(pair.Key, h);
                var p = GlobalLock(h);
                if (p == IntPtr.Zero) throw new InvalidOperationException("Cannot allocate restore buffer.");
                try { Marshal.Copy(pair.Value, 0, p, pair.Value.Length); }
                finally { GlobalUnlock(h); }
            }
            if (current != GetClipboardSequenceNumber() || !EmptyClipboard())
                throw new InvalidOperationException("Cannot restore clipboard.");
            foreach (var id in original.Keys) {
                if (SetClipboardData(id, buffers[id]) == IntPtr.Zero) throw new InvalidOperationException("Restore failed.");
                buffers.Remove(id);
            }
            foreach (var pair in original)
                if (!System.Linq.Enumerable.SequenceEqual(pair.Value, Read(pair.Key)))
                    throw new InvalidOperationException("Clipboard restore mismatch.");
            sequence = GetClipboardSequenceNumber();
            return original.Count;
        } finally {
            foreach (var h in buffers.Values) GlobalFree(h);
            CloseClipboard();
        }
    }
}
