# Called only by opt-in offline UI tests. Never write snapshots to disk.
param([string]$ButtonId, [string]$StatusId, [string]$Expected, [string]$Failure, [string]$Success = 'Response copied.',
    [switch]$Floating, [switch]$Panel)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
if (-not ('ResponseClipboard' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

public sealed class ResponseClipboard {
    [DllImport("user32.dll")] static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")] public static extern bool CloseClipboard();
    [DllImport("user32.dll")] static extern bool EmptyClipboard();
    [DllImport("user32.dll")] static extern uint EnumClipboardFormats(uint previous);
    [DllImport("user32.dll")] static extern int CountClipboardFormats();
    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] static extern IntPtr GetClipboardData(uint format);
    [DllImport("user32.dll")] static extern IntPtr SetClipboardData(uint format, IntPtr data);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern uint RegisterClipboardFormat(string name);
    [DllImport("kernel32.dll")] static extern UIntPtr GlobalSize(IntPtr data);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr data);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr data);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalFree(IntPtr data);

    readonly Dictionary<uint,byte[]> original = new Dictionary<uint,byte[]>();
    readonly IntPtr owner;
    readonly uint sequence;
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
    public ResponseClipboard(IntPtr window) {
        owner = window;
        var supported = new HashSet<uint> { 1, 7, 13, 16,
            RegisterClipboardFormat("Chromium internal source RFH token"),
            RegisterClipboardFormat("Chromium internal source URL") };
        Lock();
        try {
            for (uint id = EnumClipboardFormats(0); id != 0; id = EnumClipboardFormats(id)) {
                if (!supported.Contains(id)) throw new InvalidOperationException("Use an empty or text-only clipboard.");
                original.Add(id, Read(id));
            }
            if (original.Count != CountClipboardFormats()) throw new InvalidOperationException("Incomplete clipboard snapshot.");
            sequence = GetClipboardSequenceNumber();
        } finally { CloseClipboard(); }
    }
    public void CheckUnchanged() {
        if (sequence != GetClipboardSequenceNumber()) throw new InvalidOperationException("Clipboard changed before retry.");
    }
    public int VerifyAndRestore(string expected) {
        Lock();
        var buffers = new Dictionary<uint,IntPtr>();
        try {
            if (sequence == GetClipboardSequenceNumber() ||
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
            if (!EmptyClipboard()) throw new InvalidOperationException("Cannot restore clipboard.");
            foreach (var id in original.Keys) {
                if (SetClipboardData(id, buffers[id]) == IntPtr.Zero) throw new InvalidOperationException("Restore failed.");
                buffers.Remove(id);
            }
            foreach (var pair in original)
                if (!System.Linq.Enumerable.SequenceEqual(pair.Value, Read(pair.Key)))
                    throw new InvalidOperationException("Clipboard restore mismatch.");
            return original.Count;
        } finally {
            foreach (var h in buffers.Values) GlobalFree(h);
            CloseClipboard();
        }
    }
}
'@
}
function Invoke-CopyCheck([string]$message) {
    if (!$Floating -and !$Panel) {
        Invoke-ReviewControl $ButtonId
        Find-ReviewControl $StatusId $message | Out-Null
        return
    }
    if ($Panel) { Invoke-PanelButton $ButtonId }
    else { Invoke-TestButton (Wait-InlineResult $ButtonId { Find-OwnedElement $assistant $ButtonId }) }
    if ($message) {
        Wait-InlineResult $message { Find-OwnedElement $assistant $message -TextBlock } | Out-Null
    } else {
        Wait-InlineResult 'closed suggestion after Copy' { !(Find-OwnedElement $assistant $ButtonId) } | Out-Null
    }
}
$owner = New-Object System.Windows.Forms.Control
try {
    $saved = [ResponseClipboard]::new($owner.Handle)
    $saved.Lock()
    try {
        Invoke-CopyCheck $Failure
    } finally { [ResponseClipboard]::CloseClipboard() | Out-Null }
    $saved.CheckUnchanged()
    try {
        Invoke-CopyCheck $Success
    } finally {
        $count = $saved.VerifyAndRestore($Expected)
    }
    Write-Output "Passed $ButtonId lock failure and exact retry. Restored $count clipboard formats."
} finally { $owner.Dispose() }
