namespace WritingAssistant.Focus;

// A one-use capability for a verified, empty writing destination. Never derive
// this from an empty UIA paragraph alone or from a previously focused field.
public sealed class DraftInsertion
{
    private readonly Func<bool> permitted;
    private readonly string? tab;
    private int revoked, consumed;
    public FocusedParagraph Snapshot { get; }
    public bool Multiline { get; }
    public bool Paste => Snapshot.UsesComposerPaste;
    public string? ComposerFailureHint { get; private set; }
    public bool RightToLeft => Snapshot.IsVideoComposer && Snapshot.VideoRightToLeft is bool rtl
        ? rtl : NativeEditHost.RightToLeft(Snapshot.NativeWindow);
    public int Limit { get; }
    private bool Allowed => Volatile.Read(ref revoked) == 0 && permitted();

    internal DraftInsertion(FocusedParagraph snapshot, Func<bool> permitted, bool multiline, int limit, string? tab = null)
    {
        (Snapshot, this.permitted, Multiline, Limit, this.tab) = (snapshot, permitted, multiline, limit, tab);
    }

    public static bool IsCandidate(FocusedParagraph p) =>
        p is { CopyOnly: false, Formatting: null, Outlook: null, Excerpt: null,
            NativeParagraphStart: null or 0, NotepadCaret: null or 0 } &&
        (p.UsesComposerPaste
            ? p.Text is "" or "\n" || p.IsChromeComposer && p.Text == "\uFFFC" ||
                p.IsGmailComposer && ComposerEdit.IsGmailPlaceholder(p.Text)
            : p.NativeWindow != 0 && p.Text.Length == 0);

    public static Task<DraftInsertion?> CaptureAsync(FocusedParagraph snapshot, Func<bool> permitted) => Task.Run(() =>
    {
        try
        {
            if (!IsCandidate(snapshot) || !permitted() || !NativeEditHost.IsActive(snapshot)) return null;
            if (snapshot.UsesComposerPaste)
                return new ComposerEdit(snapshot, permitted).PrepareBlank() && permitted()
                    ? new DraftInsertion(snapshot, permitted, true, NativeEditHost.MaxLength) : null;

            var host = NativeEditHost.ForDraft(snapshot);
            if (host.BlankDetails(permitted) is not { } info || !permitted()) return null;
            return new DraftInsertion(snapshot, permitted, info.Multiline, info.Limit, info.Tab);
        }
        catch (Exception error) when (FocusMonitor.IsProviderFailure(error)) { return null; }
    });

    public IDisposable? Watch(Action changed) => NativeEditHost.Watch(Snapshot, changed, true, tab is not null);
    public void Revoke() => Volatile.Write(ref revoked, 1);

    // On Chromium the losing field can stop reporting its UIA properties
    // before the writer's own focus notification arrives. This is only a
    // dismissal decision. It grants no access and never authorizes a paste.
    public bool IsOpeningHandoff(FocusObservation observation, bool writerForeground) =>
        writerForeground && observation.Paragraph is null && observation.Window == Snapshot.Field.Window &&
        (observation.State == FocusState.NoEditableField ||
         observation.State == FocusState.Unavailable && Snapshot.IsChromeComposer);

    public bool Fits(string text) => Prepare(text) is not null;
    private string? Prepare(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > Limit ||
            text.Any(c => char.IsControl(c) && c is not ('\r' or '\n'))) return null;
        var result = text.ReplaceLineEndings(Paste ? "\n" : "\r\n");
        // ReplaceLineEndings also converts Unicode line and paragraph separators.
        return result.Length <= Limit && (Multiline || !result.Contains('\n')) ? result : null;
    }

    public Task<EditOutcome> ApplyAsync(string text)
    {
        if (!Allowed || !Fits(text)) return Task.FromResult(EditOutcome.Unavailable);
        return Paste ? ReviewEdit.RunPasteAsync(ApplyToEditor) : Task.Run(ApplyToEditor);

        EditOutcome ApplyToEditor()
        {
            ComposerEdit? composer = null;
            NativeEditHost? editor = null;
            try
            {
                if (!Allowed || !(tab is null ? NativeEditHost.WaitForEditorFocus(Snapshot) :
                    NativeEditHost.WaitForNotepadEditorFocus(Snapshot)) || !Allowed) return EditOutcome.Stale;
                if (Paste)
                {
                    composer = new(Snapshot, () => Allowed);
                    return Commit(text, () => composer.PrepareBlank(), value =>
                    {
                        composer.Replace(value);
                        return composer.Dispatched;
                    }, () => composer.ConfirmedText);
                }
                editor = NativeEditHost.ForDraft(Snapshot);
                return Commit(text, () => editor.BlankDetails(() => Allowed) == (Multiline, Limit, tab),
                    value => editor.InsertBlank(value, () => Allowed), () => ((IReviewHost)editor).Read());
            }
            catch (Exception error) when (FocusMonitor.IsProviderFailure(error))
            {
                return composer?.Dispatched == true || editor?.ReplaceDispatched == true
                    ? EditOutcome.Unconfirmed : EditOutcome.Unavailable;
            }
            finally
            {
                if (composer is { Dispatched: false })
                    ComposerFailureHint = composer.FailureHint;
            }
        }
    }

    internal EditOutcome Commit(string text, Func<bool> verifyBlank, Func<string, bool> insert, Func<string?> read)
    {
        if (Interlocked.Exchange(ref consumed, 1) != 0) return EditOutcome.AlreadyUsed;
        if (Prepare(text) is not { } value) return EditOutcome.Unavailable;
        if (!Allowed || !verifyBlank() || !Allowed) return EditOutcome.Stale;
        if (!insert(value)) return EditOutcome.Unavailable;
        if (!Allowed || read() is not { } result || !Allowed ||
            result.ReplaceLineEndings("\n") != value.ReplaceLineEndings("\n")) return EditOutcome.Unconfirmed;
        return EditOutcome.Applied;
    }
}

public sealed partial class NativeEditHost
{
    internal static bool RightToLeft(nint handle) => handle != 0 &&
        (GetWindowLongPtr(handle, -20).ToInt64() & (0x2000 | 0x400000)) != 0;
    internal static NativeEditHost ForDraft(FocusedParagraph snapshot) =>
        new(snapshot, allowMultiline: true, notepadDocument: snapshot.NotepadCaret is not null);

    internal (bool Multiline, int Limit, string? Tab)? BlankDetails(Func<bool> permitted)
    {
        if (!permitted() || !IsCurrent || !DraftEmpty() || !permitted()) return null;
        long style = GetWindowLongPtr(Edit, -16).ToInt64();
        // Never offer free-form writing to number, auto-case or password controls.
        if (!notepadDocument && (style & (0x2000 | 0x0018 | 0x0020)) != 0) return null;
        string? tab = null;
        if (notepadDocument)
        {
            if (ReadDocument()?.Read() != "" || !permitted()) return null;
            tab = NotepadTabIdentity.ActiveTab(automation!, snapshot.Field.Window);
            if (tab is null) return null;
        }
        if (!Send(0x00d5 /* EM_GETLIMITTEXT */, 0, 0, out nuint limit) || limit == 0 ||
            !permitted() || !IsCurrent || !DraftEmpty()) return null;
        return (notepadDocument || (style & 4) != 0, (int)Math.Min(limit, (nuint)MaxLength), tab);
    }

    private bool DraftEmpty() => Send(GetSelection, 0, 0, out nuint selection) && selection == 0 &&
        Send(GetTextLength, 0, 0, out nuint length) && length == 0;

    internal bool InsertBlank(string value, Func<bool> permitted)
    {
        if (!permitted() || !IsCurrent || !DraftEmpty() || !permitted() || !IsActive(snapshot)) return false;
        replaceDispatched = true;
        SendMessageTimeoutString(Edit, ReplaceSelection, 1, value, AbortIfHung, Timeout, out _);
        return true;
    }
}
