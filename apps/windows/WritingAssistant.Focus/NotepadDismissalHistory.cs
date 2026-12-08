using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using TypeOn.Preferences;
using static WritingAssistant.Focus.DismissedOccurrences;

namespace WritingAssistant.Focus;

public sealed class NotepadDismissalHistory
{
    private const int MaxTabs = 32;
    private readonly string path;
    private readonly string mutexName;
    private readonly Func<int, long?> startedAt;
    private readonly Func<nint, int, bool> editorIsLive;

    public NotepadDismissalHistory(string path) : this(path, ProcessStartedAt) { }

    internal NotepadDismissalHistory(string path, Func<int, long?> startedAt, Func<nint, int, bool>? editorIsLive = null)
    {
        this.path = Path.GetFullPath(path);
        this.startedAt = startedAt;
        this.editorIsLive = editorIsLive ?? NativeEditHost.WindowBelongsToProcess;
        mutexName = @"Local\TypeOnNotepadDismissals-" + Digest(this.path.ToUpperInvariant());
    }

    public void Clear() => WithLock(() => PreferenceFiles.Save(path, Array.Empty<Entry>()));

    public (HashSet<string> Hidden, HashSet<string> Batch) Read(FocusedParagraph snapshot, string scope, IEnumerable<string> occurrenceIds)
    {
        var hidden = new HashSet<string>(StringComparer.Ordinal);
        var batch = new HashSet<string>(StringComparer.Ordinal);
        if (Keys(snapshot, scope) is not { } keys)
            return (hidden, batch);

        WithLock(() =>
        {
            var entries = ReadEntries();
            if (FindEntry(entries, keys, snapshot.Text) is not { } current)
                return;
            string key = current.Key;
            if (current.Draft != Digest(key + snapshot.Text))
            {
                entries.Remove(current);
                PreferenceFiles.Save(path, entries);
                return;
            }

            var storedHidden = current.Hidden.ToHashSet(StringComparer.Ordinal);
            var storedBatch = current.Batch.ToHashSet(StringComparer.Ordinal);
            foreach (string id in occurrenceIds)
            {
                string encoded = Digest(key + id);
                if (storedHidden.Contains(encoded))
                    hidden.Add(id);
                if (storedBatch.Contains(encoded))
                    batch.Add(id);
            }
            if (batch.Count != storedBatch.Count)
                batch.Clear();

            var bound = BindToEditor(current, keys);
            if (bound != current)
            {
                entries[entries.IndexOf(current)] = bound;
                PreferenceFiles.Save(path, entries);
            }
        });
        return (hidden, batch);
    }

    public bool Dismiss(FocusedParagraph snapshot, string scope, IReadOnlyCollection<string> ids, bool rememberBatch) =>
        Change(snapshot, scope, (key, dismissal) =>
        {
            dismissal.Add(ids.Select(id => Digest(key + id)).ToArray(), rememberBatch);
            return true;
        });

    public bool DismissInline(FocusedParagraph snapshot, string scope, string occurrence) =>
        Change(snapshot, scope, (key, dismissal) =>
        {
            string id = Digest(key + occurrence);
            if (!dismissal.Occurrences.Add(id))
                return false;
            dismissal.LastInline = id;
            return true;
        });

    public bool HasInlineDismissal(FocusedParagraph snapshot, string scope)
    {
        if (Keys(snapshot, scope) is not { } keys)
            return false;

        bool hasDismissal = false;
        WithLock(() => hasDismissal = FindEntry(ReadEntries(), keys, snapshot.Text) is { LastInline: { } last } entry &&
            entry.Hidden.Contains(last, StringComparer.Ordinal));
        return hasDismissal;
    }

    public string? UndoInline(FocusedParagraph snapshot, string scope, IEnumerable<string> occurrences)
    {
        string? restored = null;
        bool saved = Change(snapshot, scope, (key, dismissal) =>
        {
            if (dismissal.LastInline is not { } id || !dismissal.Occurrences.Contains(id))
                return false;
            restored = occurrences.FirstOrDefault(occurrence => Digest(key + occurrence) == id);
            if (restored is null)
                return false;
            dismissal.Occurrences.Remove(id);
            dismissal.LastInline = null;
            return true;
        });
        return saved ? restored : null;
    }

    public bool Undo(FocusedParagraph snapshot, string scope, IReadOnlyCollection<string> expectedBatch) =>
        Change(snapshot, scope, (key, dismissal) =>
        {
            if (dismissal.Batch.Length == 0 ||
                !dismissal.Batch.ToHashSet(StringComparer.Ordinal).SetEquals(expectedBatch.Select(id => Digest(key + id))))
                return false;
            dismissal.Restore();
            return true;
        });

    private bool Change(FocusedParagraph snapshot, string scope, Func<string, Dismissal, bool> apply)
    {
        if (Keys(snapshot, scope) is not { } keys)
            return false;

        bool saved = false;
        WithLock(() =>
        {
            var entries = ReadEntries();
            var old = FindEntry(entries, keys, snapshot.Text);
            string key = old?.Key ?? keys.Legacy;
            string digest = Digest(key + snapshot.Text);
            var dismissal = new Dismissal(digest);
            if (old?.Draft == digest)
            {
                dismissal.Occurrences.UnionWith(old.Hidden);
                dismissal.Batch = old.Batch;
                dismissal.LastInline = old.LastInline;
            }
            if (!apply(key, dismissal))
                return;

            if (old is not null)
                entries.Remove(old);
            if (dismissal.Occurrences.Count > 0)
                entries.Add(BindToEditor(new(key, digest, dismissal.Occurrences.ToArray(), dismissal.Batch,
                    dismissal.LastInline is { } last && dismissal.Occurrences.Contains(last) ? last : null,
                    ReopenKey: old?.Draft == digest ? old.ReopenKey : null), keys));
            PreferenceFiles.Save(path, entries.TakeLast(MaxTabs).ToArray());
            saved = true;
        });
        return saved;
    }

    private List<Entry> ReadEntries() => (PreferenceFiles.Read<Entry[]>(path) ?? [])
        .Where(entry => entry is { Key.Length: 64, Draft.Length: 64, Hidden: not null, Batch: not null })
        .TakeLast(MaxTabs).ToList();

    private Entry? FindEntry(List<Entry> entries, DraftKeys keys, string text)
    {
        bool SameDocument(Entry entry) => keys.Reopen is null || entry.ReopenKey is null || entry.ReopenKey == keys.Reopen;
        var native = entries.Find(entry => entry.TabKey == keys.Tab && SameDocument(entry)) ??
            entries.Find(entry => entry.TabKey is null && entry.Key == keys.Legacy);
        if (native is not null || keys.Reopen is null)
            return native;

        // An old entry must match the full draft. An editor that is still open owns its dismissal history.
        var matches = entries.Where(entry => entry.ReopenKey == keys.Reopen && entry.Draft == Digest(entry.Key + text)).Take(2).ToArray();
        return matches is [Entry candidate] && candidate.Editor is { } editor &&
            (startedAt(editor.ProcessId) != editor.StartedAt || !editorIsLive((nint)editor.Window, editor.ProcessId)) ? candidate : null;
    }

    private static Entry BindToEditor(Entry entry, DraftKeys keys) => entry with
    {
        TabKey = keys.Tab,
        ReopenKey = keys.Reopen ?? entry.ReopenKey,
        Editor = keys.Reopen is not null || entry.ReopenKey is not null ? keys.Editor : null,
    };

    private DraftKeys? Keys(FocusedParagraph snapshot, string scope)
    {
        var field = snapshot.Field;
        if (snapshot.NativeWindow == 0 || startedAt(field.Window.ProcessId) is not { } start)
            return null;

        // The native editor identifies the open Notepad tab across TypeOn sessions.
        // Keep the legacy hash so previously stored dismissals can retain their original hashes.
        string identity = string.Create(CultureInfo.InvariantCulture,
            $"{scope}|{start}|{field.Window.ProcessId}|{field.Window.Handle}|{snapshot.NativeWindow}");
        string? reopen = snapshot.NotepadReopenIdentity is { } file ? Digest($"{scope}|{file}") : null;
        return new(Digest(identity), Digest($"{identity}|{field.RuntimeId}"), reopen,
            new(field.Window.ProcessId, start, snapshot.NativeWindow));
    }

    private void WithLock(Action action)
    {
        using var mutex = new Mutex(false, mutexName);
        try
        {
            if (!mutex.WaitOne(500))
                throw new IOException("The Notepad dismissal history is busy.");
        }
        catch (AbandonedMutexException) { }
        try { action(); }
        finally { mutex.ReleaseMutex(); }
    }

    private static long? ProcessStartedAt(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return process.StartTime.ToUniversalTime().Ticks;
        }
        catch (Exception error) when (error is Win32Exception or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private readonly record struct DraftKeys(string Tab, string Legacy, string? Reopen, EditorOwner Editor);
    private sealed record EditorOwner(int ProcessId, long StartedAt, long Window);
    private sealed record Entry(string Key, string Draft, string[] Hidden, string[] Batch, string? LastInline = null,
        string? TabKey = null, string? ReopenKey = null, EditorOwner? Editor = null);
}
