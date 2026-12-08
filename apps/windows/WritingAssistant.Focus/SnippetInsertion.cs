namespace WritingAssistant.Focus;

public sealed class SnippetInsertion
{
    private readonly int selectionStart;
    private readonly int selectionEnd;
    private readonly int start;
    private int used;
    private int revoked;

    internal SnippetInsertion(FocusedParagraph snapshot, int selectionStart, int selectionEnd, bool literal)
    {
        Snapshot = snapshot;
        this.selectionStart = selectionStart;
        this.selectionEnd = selectionEnd;
        start = literal ? selectionStart - 1 : selectionStart;
    }

    public FocusedParagraph Snapshot { get; }

    public void Revoke() => Volatile.Write(ref revoked, 1);

    public static SnippetInsertion? Capture(FocusedParagraph snapshot, FocusedParagraph? preceding = null, Action<string>? unavailable = null)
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
        if (((IReviewHost)host).Read() != snapshot.Text || host.ReadSimpleSelection() != range)
            return Reject("Native text or selection differs from the captured draft");
        return new(snapshot, range.Start, range.End, preceding is not null);

        SnippetInsertion? Reject(string reason)
        {
            unavailable?.Invoke(reason);
            return null;
        }
    }

    internal static bool WasLiteralTrigger(string before, string after, int caret) =>
        after.Length == before.Length + 1 && caret > 0 && caret <= after.Length && after[caret - 1] == '\\' &&
        (caret == 1 || char.IsWhiteSpace(after[caret - 2])) &&
        after.AsSpan(0, caret - 1).SequenceEqual(before.AsSpan(0, caret - 1)) &&
        after.AsSpan(caret).SequenceEqual(before.AsSpan(caret - 1));

    public EditOutcome Apply(string replacement)
    {
        if (!NativeEditHost.WaitForEditorFocus(Snapshot))
            return EditOutcome.Stale;
        return Apply(new NativeEditHost(Snapshot), replacement);
    }

    internal EditOutcome Apply(IReviewHost host, string replacement)
    {
        if (Interlocked.Exchange(ref used, 1) != 0)
            return EditOutcome.AlreadyUsed;
        if (replacement.Length == 0 || replacement.IndexOfAny(['\r', '\n', '\t', '\0']) >= 0 ||
            Snapshot.Text.Length - (selectionEnd - start) + replacement.Length > 4096)
            return EditOutcome.Unavailable;
        if (!IsCurrent() || host.Read() != Snapshot.Text || !host.HasSelection(selectionStart, selectionEnd))
            return EditOutcome.Stale;
        if (start != selectionStart && !host.Select(start, selectionEnd))
            return EditOutcome.Unavailable;
        if (!IsCurrent() || host.Read() != Snapshot.Text || !host.HasSelection(start, selectionEnd) || !IsCurrent())
            return EditOutcome.Stale;
        string expected = string.Concat(Snapshot.Text.AsSpan(0, start), replacement, Snapshot.Text.AsSpan(selectionEnd));
        host.Replace(replacement);
        return host.Read() == expected ? EditOutcome.Applied : EditOutcome.Unconfirmed;

        bool IsCurrent() => Volatile.Read(ref revoked) == 0 && host.IsCurrent;
    }
}
