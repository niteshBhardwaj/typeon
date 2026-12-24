using System.Text.RegularExpressions;
using TypeOn.Inference;

namespace WritingAssistant.Focus;

public sealed record RewriteSelection(FocusedParagraph Snapshot, int Start, int End, bool CanApply, bool IsSelection)
{
    private const string LineBreaks = "\r\n\u2028\u2029";
    private static readonly Regex NotepadParagraphBreak = new("\r(?!\n)", RegexOptions.CultureInvariant);
    internal (int Start, int End)? EditorSelection { get; init; }
    private string? RawCopySelection { get; init; }
    private string? CopySelectionPreview { get; init; }
    private string? CapturedParagraph { get; init; }
    private bool WholeNotepadDocument { get; init; }
    public bool IsMultiline => !WholeNotepadDocument && !Snapshot.UsesComposerPaste &&
        Snapshot.NativeParagraphStart is null && CapturedParagraph is not null;
    public string FocusText => CapturedParagraph ?? Snapshot.Text;
    public string Passage => CopySelectionPreview ?? Snapshot.Text[Start..End];
    public bool RequiresCopyForFormatting => !CanApply && Snapshot.Formatting is not null;
    public bool CanReplace(string text) => CanApply && !ReviewEdit.NeedsCopy(Snapshot, Start, End, text);

    public static RewriteSelection? CaptureWritingSelection(FocusedParagraph snapshot)
    {
        if (!NativeEditHost.IsActive(snapshot))
            return null;
        var selected = NativeEditHost.IsNotepadEditor(snapshot.Field, snapshot.NativeWindow)
            ? CaptureReviewedParagraph(snapshot with { NotepadCaret = null })
            : Capture(snapshot, allowCopyOnly: true, allowMultiline: true);
        return selected is { IsSelection: true } ? selected : null;
    }

    public static RewriteSelection? CaptureReviewedParagraph(FocusedParagraph snapshot)
    {
        bool notepad = snapshot.NotepadCaret is not null || NativeEditHost.IsNotepadEditor(snapshot.Field, snapshot.NativeWindow);
        bool focused = notepad ? NativeEditHost.WaitForNotepadEditorFocus(snapshot) : NativeEditHost.WaitForEditorFocus(snapshot);
        if (!focused) return null;
        try
        {
            if (snapshot.UsesComposerPaste)
                return CaptureComposer(snapshot);
            if (notepad && snapshot.NotepadCaret is null)
            {
                var host = new NativeEditHost(snapshot, allowMultiline: false, notepadDocument: true);
                if (host.ReadNotepadDocumentSelection() is { } selected &&
                    CreateNotepadSelection(snapshot, selected.Text, selected.Span) is { } editable)
                    return editable;
                return ReadCopySelection(snapshot) is { } text ? CreateCopySelection(snapshot, text, isNotepadEditor: true) : null;
            }
            if (snapshot.NativeParagraphStart is int offset)
            {
                var host = new NativeEditHost(snapshot, allowMultiline: true);
                if (((IReviewHost)host).Read() is not { } draft ||
                    !NativeEditHost.ParagraphMatches(snapshot, draft, host.ReadSimpleSelection()))
                    return null;
                if (snapshot.Excerpt is not { } excerpt)
                {
                    var passage = Create(snapshot, 0, snapshot.Text.Length, snapshot.Formatting is null, selected: false);
                    if (passage is null || snapshot.Formatting is null)
                        return passage;
                    // Trim first so the paragraph mark and surrounding whitespace
                    // keep their own styles. Require one live, editable TOM run.
                    // NativeEditHost rechecks it before selection and replacement.
                    return RichEditRuns.Verify(snapshot, offset + passage.Start, offset + passage.End)
                        ? passage with { CanApply = true } : passage;
                }
                var full = snapshot with { Text = excerpt.Draft, Excerpt = null };
                var source = Create(full, 0, full.Text.Length, true, selected: false);
                return source is null ? null : source with { CapturedParagraph = snapshot.Text };
            }
            // The shortcut can run before the selection toolbar appears. An
            // active selection must never broaden into a whole-field rewrite.
            bool canApply = NativeEditHost.Supports(snapshot) && snapshot.Outlook is null;
            if (canApply && !notepad && snapshot.Text.Length < NativeEditHost.MaxLength)
                return Capture(snapshot, allowCopyOnly: false);
            if (!notepad && snapshot.Outlook is null &&
                new NativeEditHost(snapshot, allowMultiline: true).ReadSimpleSelection() is { } range &&
                range.Start != range.End)
            {
                if (ReadCopySelection(snapshot) is not { } selectedText)
                    return null;
                return CaptureMultiline(snapshot, selectedText) ?? CreateCopySelection(snapshot, selectedText, false);
            }
            if (!canApply && !notepad && snapshot.Outlook is null && ReadCopySelection(snapshot) is { } selectedCopy)
                return CaptureMultiline(snapshot, selectedCopy) ?? CreateCopySelection(snapshot, selectedCopy, false);
            string? current = canApply ? ((IReviewHost)new NativeEditHost(snapshot)).Read() :
                WindowsFocusSource.FindReviewField(WindowsFocusSource.CreateAutomation(), snapshot)?.PrepareParagraph()?.Read();
            return current == snapshot.Text && NativeEditHost.IsActive(snapshot)
                ? Create(snapshot, 0, snapshot.Text.Length, canApply, selected: false)
                : null;
        }
        catch (Exception error) when (FocusMonitor.IsProviderFailure(error)) { return null; }
    }

    internal static RewriteSelection? CreateNotepadSelection(FocusedParagraph snapshot, string draft, UnderlineSpan span)
    {
        if (snapshot.CopyOnly || draft.Length > NotepadDocument.MaximumLength || span.Start < 0 || span.End <= span.Start ||
            span.End > draft.Length || !IsBoundary(draft, span.Start) || !IsBoundary(draft, span.End) ||
            !draft.AsSpan(span.Start, span.End - span.Start).SequenceEqual(span.Original))
            return null;
        var source = Create(snapshot with { Text = draft }, span.Start, span.End, canApply: true, selected: true,
            allowParagraphBreaks: true);
        return source is null ? null : source with
        {
            EditorSelection = (span.Start, span.End), CapturedParagraph = snapshot.Text, WholeNotepadDocument = true,
        };
    }

    public static RewriteSelection? Capture(FocusedParagraph snapshot, bool allowCopyOnly, bool allowMultiline = false)
    {
        if (!NativeEditHost.IsActive(snapshot))
            return null;
        if (snapshot.UsesComposerPaste)
            return CaptureComposer(snapshot);
        var host = new NativeEditHost(snapshot);
        if (snapshot.NativeParagraphStart is null && snapshot.Text.Length is > 0 and <= NativeEditHost.MaxLength &&
            !(allowMultiline && allowCopyOnly && snapshot.Text.Length == NativeEditHost.MaxLength) &&
            host.ReadSimpleSelection() is { } selection)
        {
            if (selection.Start < 0 || selection.End < selection.Start || selection.End > snapshot.Text.Length ||
                ((IReviewHost)host).Read() != snapshot.Text || host.ReadSimpleSelection() != selection)
                return null;
            bool selected = selection.Start != selection.End;
            var source = Create(snapshot, selected ? selection.Start : 0, selected ? selection.End : snapshot.Text.Length, true, selected);
            return source is null ? null : source with { EditorSelection = selection };
        }
        if (!allowCopyOnly)
            return null;
        if (snapshot.Outlook is null && ReadCopySelection(snapshot) is { } selectedText)
        {
            bool notepad = NativeEditHost.IsNotepadEditor(snapshot.Field, snapshot.NativeWindow);
            return (allowMultiline && !notepad ? CaptureMultiline(snapshot, selectedText) : null) ??
                CreateCopySelection(snapshot, selectedText, notepad);
        }
        if (snapshot.NativeParagraphStart is not null && allowMultiline)
            return CaptureReviewedParagraph(snapshot);
        return snapshot.Text.Length is > 0 and < 4096 &&
            (snapshot.NotepadCaret is not null || snapshot.Outlook is not null || !NativeEditHost.Supports(snapshot))
            ? Create(snapshot, 0, snapshot.Text.Length, false, false)
            : null;
    }

    private static RewriteSelection? CaptureComposer(FocusedParagraph snapshot)
    {
        try
        {
            return new ComposerEdit(snapshot).Selection() is { } selection
                ? ForComposerRange(snapshot, selection) : null;
        }
        catch (Exception error) when (FocusMonitor.IsProviderFailure(error)) { return null; }
    }

    internal static RewriteSelection? ForComposerRange(FocusedParagraph snapshot, (int Start, int End) range)
    {
        string text = snapshot.ComposerText;
        var (start, end) = range;
        if (!snapshot.UsesComposerPaste || snapshot.CopyOnly || text.Length > NativeEditHost.MaxDocumentLength ||
            start < 0 || end < start || end > text.Length || !IsBoundary(text, start) || !IsBoundary(text, end))
            return null;
        bool selected = start < end;
        if (!selected)
        {
            while (start > 0 && !LineBreaks.Contains(text[start - 1])) start--;
            while (end < text.Length && !LineBreaks.Contains(text[end])) end++;
        }
        var full = snapshot.Excerpt is null ? snapshot : snapshot with { Text = text, Excerpt = null };
        var source = Create(full, start, end, true, selected, allowParagraphBreaks: selected);
        return source is null ? null : source with { EditorSelection = range, CapturedParagraph = snapshot.Excerpt?.Text };
    }

    private static RewriteSelection? CaptureMultiline(FocusedParagraph snapshot, string selectedText)
    {
        try
        {
            snapshot = NativeEditHost.BindRichSelection(snapshot, selectedText) ?? snapshot;
            var host = new NativeEditHost(snapshot, allowMultiline: true);
            if (host.ReadSimpleSelection() is { } range && ((IReviewHost)host).Read() is { } draft &&
                host.ReadSimpleSelection() == range)
                return CreateMultiline(snapshot, draft, range, selectedText);
        }
        catch (Exception error) when (FocusMonitor.IsProviderFailure(error)) { }
        return null;
    }

    internal static RewriteSelection? CreateMultiline(FocusedParagraph snapshot, string draft,
        (int Start, int End) range, string selectedText)
    {
        var (start, end) = range;
        if (snapshot.Formatting is { } runs && (snapshot.NativeParagraphStart is not null || !runs.Includes(start, end)) ||
            draft.Length > NativeEditHost.MaxDocumentLength ||
            start < 0 || end <= start || end > draft.Length ||
            end - start > WritingLanguages.SelectionLimit || !IsBoundary(draft, start) || !IsBoundary(draft, end) ||
            !draft.AsSpan(start, end - start).SequenceEqual(selectedText))
            return null;
        // UI Automation tracks the focused paragraph. Native EDIT offsets address the whole field.
        return new(snapshot with { Text = draft, Excerpt = null, NativeParagraphStart = null }, start, end, true, true)
            { EditorSelection = range, CapturedParagraph = snapshot.Text };
    }

    internal static bool IsBoundary(string text, int index) => index == 0 || index == text.Length ||
        !(char.IsHighSurrogate(text[index - 1]) && char.IsLowSurrogate(text[index]) ||
            text[index - 1] == '\r' && text[index] == '\n');

    internal static RewriteSelection CreateCopySelection(FocusedParagraph snapshot, string selection, bool isNotepadEditor)
    {
        string preview = selection;
        if (isNotepadEditor)
        {
            // Notepad's text provider uses bare CRs for paragraph breaks and can append a terminal CR.
            if (preview.EndsWith('\r'))
                preview = preview[..^1];
            preview = NotepadParagraphBreak.Replace(preview, "\r\n");
        }
        return new(snapshot, 0, 0, false, true) { RawCopySelection = selection, CopySelectionPreview = preview };
    }

    internal static RewriteSelection? Create(FocusedParagraph snapshot, int start, int end, bool canApply, bool selected,
        bool allowParagraphBreaks = false)
    {
        if (start < 0 || end <= start || end > snapshot.Text.Length)
            return null;
        while (start < end && char.IsWhiteSpace(snapshot.Text[start]))
            start++;
        while (end > start && char.IsWhiteSpace(snapshot.Text[end - 1]))
            end--;
        if (start == end || char.IsLowSurrogate(snapshot.Text[start]) || char.IsHighSurrogate(snapshot.Text[end - 1]) ||
            !allowParagraphBreaks && snapshot.Text.AsSpan(start, end - start).IndexOfAny(LineBreaks) >= 0)
            return null;
        return new(snapshot, start, end, canApply, selected);
    }

    public bool SelectionStillMatches()
    {
        if (RawCopySelection is not null)
            return ReadCopySelection(Snapshot) == RawCopySelection;
        if (EditorSelection is not { } previous)
            return true;
        try
        {
            if (Snapshot.UsesComposerPaste)
                return new ComposerEdit(Snapshot).Selection() == previous;
            var host = new NativeEditHost(Snapshot, IsMultiline, WholeNotepadDocument);
            if (WholeNotepadDocument)
                return ((IReviewHost)host).HasSelection(previous.Start, previous.End);
            return host.ReadSimpleSelection() == previous && ((IReviewHost)host).Read() == Snapshot.Text;
        }
        catch (Exception error) when (FocusMonitor.IsProviderFailure(error)) { return false; }
    }

    public bool WaitForMatchingSelection()
    {
        bool notepad = WholeNotepadDocument || NativeEditHost.IsNotepadEditor(Snapshot.Field, Snapshot.NativeWindow);
        if (!notepad)
            return NativeEditHost.WaitForEditorFocus(Snapshot) && SelectionStillMatches();
        if (!NativeEditHost.WaitForNotepadEditorFocus(Snapshot))
            return false;

        // Notepad can restore the editor before its text provider reports the retained selection.
        for (int attempt = 0; attempt < 4 && NativeEditHost.IsActive(Snapshot); attempt++)
        {
            if (SelectionStillMatches())
                return true;
            if (attempt < 3)
                Thread.Sleep(50);
        }
        return false;
    }

    public IDisposable? Watch(Action changed) => CanApply ? NativeEditHost.Watch(Snapshot, changed, IsMultiline, WholeNotepadDocument) : null;

    public ReviewEdit Replacement(string text)
    {
        if (EditorSelection is { } selection && (WholeNotepadDocument || ReuseComposerSelection(selection, text)))
        {
            // Check only the passage, then put the selected padding back into
            // the same edit. Only Notepad can include a paragraph terminator.
            string replacement = string.Concat(Snapshot.Text.AsSpan(selection.Start, Start - selection.Start), text,
                Snapshot.Text.AsSpan(End, selection.End - End));
            return new(Snapshot, selection.Start, selection.End, Snapshot.Text[selection.Start..selection.End], replacement, selection)
                { WholeNotepadDocument = this.WholeNotepadDocument };
        }
        return new(Snapshot with { CopyOnly = !CanApply }, Start, End, Passage, text, EditorSelection)
            { AllowMultiline = IsMultiline };
    }

    private bool ReuseComposerSelection((int Start, int End) selection, string replacement)
    {
        if (!Snapshot.UsesComposerPaste || !IsSelection || !CanApply || Snapshot.Formatting is not null ||
            Snapshot.CopyOnly || string.IsNullOrEmpty(replacement) || selection == (Start, End) ||
            selection.Start < 0 || selection.Start > Start || selection.End < End || selection.End > Snapshot.Text.Length)
            return false;
        // A browser may include the following space on double click. Preserve
        // horizontal padding without pasting structural breaks across blocks.
        return !Snapshot.Text.AsSpan(selection.Start, Start - selection.Start).ContainsAnyExcept(" \t\u00a0") &&
            !Snapshot.Text.AsSpan(End, selection.End - End).ContainsAnyExcept(" \t\u00a0");
    }

    public static string? ReadSelectedText(FocusedParagraph snapshot, int limit) =>
        ReadCopySelection(snapshot, limit + 1) is { } selected && selected.Length <= limit ? selected : null;

    private static string? ReadCopySelection(FocusedParagraph snapshot, int count = WritingLanguages.SelectionLimit + 1)
    {
        try
        {
            var automation = WindowsFocusSource.CreateAutomation();
            var field = WindowsFocusSource.FindReviewField(automation, snapshot);
            string? selection = field?.ReadWritingSelection(count);
            return selection is { Length: > 0 } && !string.IsNullOrWhiteSpace(selection) &&
                NativeEditHost.IsActive(snapshot) && WindowsFocusSource.FindReviewField(automation, snapshot) is not null
                ? selection : null;
        }
        catch (Exception error) when (FocusMonitor.IsProviderFailure(error)) { return null; }
    }
}
