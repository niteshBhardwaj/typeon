namespace WritingAssistant.Focus;

public sealed class SnippetInsertion
{
    private readonly int selectionStart;
    private readonly int selectionEnd;
    private readonly int start;
    private readonly Func<bool>? permitted;
    private int used;
    private int revoked;

    internal SnippetInsertion(FocusedParagraph snapshot, int selectionStart, int selectionEnd, bool literal, Func<bool>? permitted = null)
    {
        this.permitted = permitted;
        Snapshot = snapshot;
        this.selectionStart = selectionStart;
        this.selectionEnd = selectionEnd;
        start = literal ? selectionStart - 1 : selectionStart;
    }

    public FocusedParagraph Snapshot { get; }

    public void Revoke() => Volatile.Write(ref revoked, 1);

    public static Task<SnippetInsertion?> CaptureAsync(FocusedParagraph snapshot, Func<bool> permitted,
        FocusedParagraph? preceding = null, Action<string>? unavailable = null) => Task.Run(() =>
    {
        try
        {
            if (!permitted()) return null;
            var result = Capture(snapshot, preceding, unavailable, permitted);
            return permitted() ? result : null;
        }
        catch (Exception error) when (FocusMonitor.IsProviderFailure(error)) { return null; }
    });

    private static SnippetInsertion? Capture(FocusedParagraph snapshot, FocusedParagraph? preceding, Action<string>? unavailable,
        Func<bool> permitted)
    {
        // Only the existing native plain EDIT route is certified for snippet insertion.
        var host = new NativeEditHost(snapshot);
        if (host.ReadSimpleSelection() is not { } range)
            return Reject("Native selection unavailable");
        if (range.End > snapshot.Text.Length)
            return Reject("Selection outside the captured text");
        if (preceding is not null && (preceding.Field != snapshot.Field || range.Start != range.End ||
            !WasLiteralTrigger(preceding.Text, snapshot.Text, range.Start)))
            return Reject("Literal trigger not at the current caret");
        if (!permitted() || ((IReviewHost)host).Read() != snapshot.Text || !permitted() || host.ReadSimpleSelection() != range)
            return Reject("Native text or selection differs from the captured draft");
        return new(snapshot, range.Start, range.End, preceding is not null, permitted);

        SnippetInsertion? Reject(string reason)
        {
            unavailable?.Invoke(reason);
            return null;
        }
    }

    public static bool CouldTrigger(string before, string after)
    {
        if (after.Length != before.Length + 1 || !after.Contains('\\')) return false;
        int offset = before.AsSpan().CommonPrefixLength(after);
        // Inserting before an existing backslash is indistinguishable from
        // appending to its run until the native caret has been checked.
        while (offset > 0 && after[offset - 1] == '\\') offset--;
        return WasLiteralTrigger(before, after, offset + 1);
    }

    internal static bool WasLiteralTrigger(string before, string after, int caret) =>
        after.Length == before.Length + 1 && caret > 0 && caret <= after.Length && after[caret - 1] == '\\' &&
        (caret == 1 || char.IsWhiteSpace(after[caret - 2])) &&
        after.AsSpan(0, caret - 1).SequenceEqual(before.AsSpan(0, caret - 1)) &&
        after.AsSpan(caret).SequenceEqual(before.AsSpan(caret - 1));

    public async Task<EditOutcome> ApplyFromPickerAsync(string replacement, nint picker, Func<bool> canRestore)
    {
        if (!Allowed || !canRestore()) return EditOutcome.Stale;
        var host = new NativeEditHost(Snapshot);
        bool verified = start != selectionStart && await Task.Run(() => Allowed && host.HasWinFormsCaret(picker, selectionStart));
        if (!Allowed || !canRestore() || !NativeEditHost.TryRestore(Snapshot, picker)) return EditOutcome.Stale;
        return await Task.Run(() => Allowed && NativeEditHost.WaitForEditorFocus(Snapshot)
            ? Apply(host, replacement, verified) : EditOutcome.Stale);
    }

    public EditOutcome Apply(string replacement)
    {
        if (!Allowed || !NativeEditHost.WaitForEditorFocus(Snapshot))
            return EditOutcome.Stale;
        return Apply(new NativeEditHost(Snapshot), replacement);
    }

    internal EditOutcome Apply(IReviewHost host, string replacement, bool verifiedLiteralCaret = false)
    {
        if (Interlocked.Exchange(ref used, 1) != 0)
            return EditOutcome.AlreadyUsed;
        if (replacement.Length == 0 || replacement.IndexOfAny(['\r', '\n', '\t', '\0']) >= 0 ||
            Snapshot.Text.Length - (selectionEnd - start) + replacement.Length > 4096)
            return EditOutcome.Unavailable;
        if (!IsCurrent() || host.Read() != Snapshot.Text)
            return EditOutcome.Stale;
        if (!host.HasSelection(selectionStart, selectionEnd) &&
            !(verifiedLiteralCaret && start != selectionStart && host.HasSelection(0, Snapshot.Text.Length)))
            return EditOutcome.Stale;
        if (!IsCurrent())
            return EditOutcome.Stale;
        if (start != selectionStart && !host.Select(start, selectionEnd))
            return EditOutcome.Unavailable;
        if (!IsCurrent() || host.Read() != Snapshot.Text || !host.HasSelection(start, selectionEnd) || !IsCurrent())
            return EditOutcome.Stale;
        string expected = string.Concat(Snapshot.Text.AsSpan(0, start), replacement, Snapshot.Text.AsSpan(selectionEnd));
        host.Replace(replacement);
        return host.Read() == expected ? EditOutcome.Applied : EditOutcome.Unconfirmed;

        bool IsCurrent() => Allowed && host.IsCurrent;
    }

    private bool Allowed => Volatile.Read(ref revoked) == 0 && (permitted?.Invoke() ?? true);
}
