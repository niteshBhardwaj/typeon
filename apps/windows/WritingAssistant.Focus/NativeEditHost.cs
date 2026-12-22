using System.Runtime.InteropServices;
using System.Text;
using Interop.UIAutomationClient;
using Microsoft.Win32.SafeHandles;

namespace WritingAssistant.Focus;

public sealed partial class NativeEditHost : IReviewHost
{
    private const uint GetText = 0x000d;
    private const uint GetTextLength = 0x000e;
    private const uint GetSelection = 0x00b0;
    private const uint SetSelection = 0x00b1;
    private const uint ReplaceSelection = 0x00c2;
    private const uint GetTextMode = 0x045a;
    private const uint PlainTextMode = 0x0001;
    private const uint RichTextMode = 0x0002;
    private const uint AbortIfHung = 0x0002;
    private const uint Timeout = 200;
    internal const int MaxLength = 4096;
    // EM_GETSEL packs two 16-bit positions. Leave room below its 0xffff sentinel.
    internal const int MaxDocumentLength = 32_768;
    private const string NotepadFamily = "Microsoft.WindowsNotepad_8wekyb3d8bbwe";
    private const string NotepadClass = "RichEditD2DPT";
    private readonly FocusedParagraph snapshot;
    private readonly bool allowMultiline;
    private readonly bool notepadDocument;
    private readonly bool plainTextOnly;
    private readonly (int Start, int End)? existingNotepadSelection;
    private IUIAutomation2? automation;
    private PreparedParagraph? notepadParagraph;
    private PreparedSelection? notepadSelection;
    private (int Start, int End)? formattedSelection;
    private bool replaceDispatched;
    private nint Edit => snapshot.NativeWindow;
    internal bool ReplaceDispatched => replaceDispatched;
    internal bool IsPlainText => Send(GetTextMode, 0, 0, out nuint format) && (format & PlainTextMode) != 0;

    public NativeEditHost(FocusedParagraph snapshot) : this(snapshot, false) { }

    internal NativeEditHost(FocusedParagraph snapshot, bool allowMultiline, bool notepadDocument = false, bool plainTextOnly = false,
        (int Start, int End)? existingNotepadSelection = null) =>
        (this.snapshot, this.allowMultiline, this.notepadDocument, this.plainTextOnly, this.existingNotepadSelection) =
            (snapshot, allowMultiline, notepadDocument, plainTextOnly, existingNotepadSelection);

    public bool IsCurrent => IsActive(snapshot) && Supports(snapshot, allowMultiline, notepadDocument) && (!plainTextOnly || IsPlainText) &&
        (!allowMultiline && automation is null ||
            WindowsFocusSource.FindReviewField(automation ??= WindowsFocusSource.CreateAutomation(), snapshot) is not null);

    public static bool IsActive(FocusedParagraph paragraph) =>
        IsEditorActive(paragraph.Field.Window, paragraph.NativeWindow);

    public static bool IsEditorActive(HostWindow window, nint nativeWindow) =>
        GetForegroundWindow() == window.Handle && HasEditorFocus(window, nativeWindow);

    internal static bool WindowBelongsToProcess(nint window, int processId) =>
        GetWindowThreadProcessId(window, out int owner) != 0 && owner == processId;

    public static (HostWindow Window, nint Editor)? GetFocusedNotepadEditor()
    {
        return GetForegroundEditor() is { } focused && IsNotepadEditor(focused.Window, focused.Editor) &&
            GetForegroundWindow() == focused.Window.Handle ? focused : null;
    }

    public static (HostWindow Window, nint Editor)? GetForegroundEditor()
    {
        nint handle = GetForegroundWindow();
        uint thread = GetWindowThreadProcessId(handle, out int process);
        var window = new HostWindow(handle, process);
        nint editor = GetFocusedChild(thread);
        return editor != 0 && GetAncestor(editor, 2) == handle && GetForegroundWindow() == handle ? (window, editor) : null;
    }

    public static bool Supports(FocusedParagraph paragraph) => Supports(paragraph, false);

    private static bool Supports(FocusedParagraph paragraph, bool allowMultiline, bool notepadDocument = false)
    {
        if (paragraph.CopyOnly)
            return false;

        if (notepadDocument)
            return IsNotepadEditor(paragraph.Field, paragraph.NativeWindow);

        if (paragraph.Outlook is not null)
            return HasEditorFocus(paragraph.Field.Window, paragraph.NativeWindow);

        if (paragraph.NotepadCaret is not null)
            return paragraph.Text.Length < MaxLength && IsNotepadEditor(paragraph.Field, paragraph.NativeWindow);

        var expected = paragraph.Formatting is null ? EditMode.Plain : EditMode.Formatted;
        return GetEditMode(paragraph, allowMultiline) == expected;
    }

    private enum EditMode { Unsupported, Plain, Formatted }

    private static EditMode GetEditMode(FocusedParagraph paragraph, bool allowMultiline)
    {
        nint edit = paragraph.NativeWindow;
        if (!IsEditableWindow(paragraph.Field.Window, edit) || (!allowMultiline && (GetWindowLongPtr(edit, -16).ToInt64() & 0x0004) != 0))
            return EditMode.Unsupported;

        string windowClass = WindowClass(edit);
        if (IsRichEdit50(windowClass))
        {
            if (!allowMultiline || (GetWindowLongPtr(edit, -16).ToInt64() & 4) == 0 ||
                SendMessageTimeout(edit, GetTextMode, 0, 0, AbortIfHung, Timeout, out nuint mode) == 0)
                return EditMode.Unsupported;
            return (mode & 3) switch
            {
                PlainTextMode => EditMode.Plain,
                RichTextMode => EditMode.Formatted,
                _ => EditMode.Unsupported,
            };
        }
        var name = new StringBuilder(256);
        RealGetWindowClass(edit, name, (uint)name.Capacity);
        // WinForms registers a superclass of the standard EDIT control.
        return name.ToString().Equals("Edit", StringComparison.OrdinalIgnoreCase) ||
            windowClass.StartsWith("WindowsForms10.EDIT.", StringComparison.OrdinalIgnoreCase)
            ? EditMode.Plain : EditMode.Unsupported;
    }

    private static bool IsRichEdit50(string name) =>
        name.Equals("RichEdit50W", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("WindowsForms10.RICHEDIT50W.", StringComparison.OrdinalIgnoreCase);

    // RichEdit exposes CRLF through WM_GETTEXT, but EM_GETSEL, EM_SETSEL and
    // UI Automation count a paragraph break as one CR.
    internal string EditorText(string text) => allowMultiline && IsRichEdit50(WindowClass(Edit))
        ? text.Replace("\r\n", "\r", StringComparison.Ordinal) : text;

    // A selection may be beyond the current UIA paragraph. Bind its format
    // boundaries in document coordinates, then require the same native text
    // and selection again when constructing and applying the rewrite.
    internal static FocusedParagraph? BindRichSelection(FocusedParagraph snapshot, string selected)
    {
        nint edit = snapshot.NativeWindow;
        if (edit == 0 || snapshot.CopyOnly || snapshot.UsesComposerPaste || snapshot.Outlook is not null ||
            snapshot.NotepadCaret is not null || !IsActive(snapshot) ||
            selected.Length > MaxLength || !RichEditRuns.SimpleText(selected) ||
            GetEditMode(snapshot, allowMultiline: true) != EditMode.Formatted ||
            SendMessageTimeout(edit, GetSelection, 0, 0, AbortIfHung, Timeout, out nuint positions) == 0)
            return null;
        int start = (int)(positions & 0xffff), end = (int)((positions >> 16) & 0xffff);
        if (end - start != selected.Length || end > MaxDocumentLength ||
            RichEditRuns.Capture(snapshot with { Text = selected }, start, documentOffsets: true) is not { } runs ||
            !runs.Includes(start, end))
            return null;
        return snapshot with { NativeParagraphStart = null, Formatting = runs };
    }

    // Automatic checks stay within the active UIA paragraph. Only an explicit
    // edit reads the surrounding native document to verify offsets and text.
    internal static (FocusedParagraph Snapshot, PreparedParagraph Source) CaptureParagraph(
        FocusedParagraph snapshot, PreparedParagraph paragraph)
    {
        nint edit = snapshot.NativeWindow;
        if (edit == 0 || snapshot.CopyOnly || snapshot.NotepadCaret is not null || snapshot.Outlook is not null ||
            snapshot.UsesComposerPaste || snapshot.Text.Length is 0 or > MaxLength)
            return (snapshot, paragraph);
        bool multiline = (GetWindowLongPtr(edit, -16).ToInt64() & 4) != 0;
        if (!multiline && snapshot.Text.Length < MaxLength)
            return (snapshot, paragraph);
        var mode = GetEditMode(snapshot, allowMultiline: true);
        if (mode == EditMode.Unsupported ||
            !IsActive(snapshot) || SendMessageTimeout(edit, GetTextLength, 0, 0, AbortIfHung, Timeout, out nuint length) == 0 ||
            length > MaxDocumentLength || (nuint)snapshot.Text.Length > length || (!multiline && length <= MaxLength))
            return (snapshot, paragraph);

        string text = snapshot.Text;
        if (mode == EditMode.Formatted && text.Length == MaxLength)
            return (snapshot, paragraph);
        if (text.Length == MaxLength && length > MaxLength)
        {
            if (paragraph.ReadLongParagraph?.Invoke() is not { } full ||
                !full.StartsWith(text, StringComparison.Ordinal))
                return (snapshot, paragraph);
            text = full;
        }
        if (paragraph.LocateCaret?.Invoke(text) is not int local || local < 0 || local > text.Length ||
            !IsActive(snapshot) || SendMessageTimeout(edit, GetSelection, 0, 0, AbortIfHung, Timeout, out nuint positions) == 0)
            return (snapshot, paragraph);
        int caret = (int)(positions & 0xffff);
        if (positions != ((nuint)caret | (nuint)caret << 16) || caret < local ||
            (nuint)(caret - local + text.Length) > length)
            return (snapshot, paragraph);

        int offset = caret - local;
        if (mode == EditMode.Formatted)
        {
            if (RichEditRuns.Capture(snapshot, offset) is not { } formatting)
                return (snapshot, paragraph);
            return (snapshot with { NativeParagraphStart = offset, Formatting = formatting }, paragraph);
        }
        if (text.Length <= MaxLength)
            return (snapshot with { NativeParagraphStart = offset }, paragraph);
        var excerpt = TextExcerpt.Around(text, (local, local));
        if (excerpt is null || excerpt.Start > local || excerpt.Start + excerpt.Text.Length < local)
            return (snapshot, paragraph);
        return (snapshot with { NativeParagraphStart = offset, Text = excerpt.Text, Excerpt = excerpt },
            excerpt.Bind(paragraph with { Read = paragraph.ReadLongParagraph! }));
    }

    internal static bool ParagraphMatches(FocusedParagraph paragraph, string draft, (int Start, int End)? selection)
    {
        string text = paragraph.Excerpt?.Draft ?? paragraph.Text;
        if (selection is not { } caret || caret.Start != caret.End || paragraph.NativeParagraphStart is not int offset ||
            (paragraph.Excerpt is { } excerpt && excerpt.Text != paragraph.Text) ||
            offset < 0 || offset > draft.Length - text.Length || draft.Length > MaxDocumentLength ||
            (offset != 0 && draft[offset - 1] is not ('\n' or '\r')) || !RewriteSelection.IsBoundary(draft, offset))
            return false;
        int end = offset + text.Length;
        int contentStart = offset + (paragraph.Excerpt?.Start ?? 0);
        int contentEnd = contentStart + paragraph.Text.AsSpan().TrimEnd("\r\n").Length;
        return caret.Start >= contentStart && caret.Start <= contentEnd &&
            (end == draft.Length || draft[end] is '\r' or '\n' || end > offset && draft[end - 1] is '\n' or '\r') &&
            draft.AsSpan(offset, text.Length).SequenceEqual(text);
    }

    internal static int? CaptureNotepadCaret(FieldIdentity field, nint edit) => CaptureNotepadCaret(field.Window, edit);

    public static int? CaptureNotepadCaret(HostWindow window, nint edit)
    {
        if (GetForegroundWindow() != window.Handle || !IsNotepadEditor(window, edit) ||
            SendMessageTimeout(edit, GetSelection, 0, 0, AbortIfHung, Timeout, out nuint positions) == 0)
            return null;

        int start = (int)(positions & 0xffff);
        return start < 0xffff && positions == ((nuint)start | (nuint)start << 16) ? start : null;
    }

    internal static bool IsNotepadEditor(FieldIdentity field, nint edit) => IsNotepadEditor(field.Window, edit);

    private static bool IsNotepadEditor(HostWindow window, nint edit)
    {
        if (!IsEditableWindow(window, edit) || !WindowClass(edit).Equals(NotepadClass, StringComparison.OrdinalIgnoreCase))
            return false;

        using SafeProcessHandle process = OpenProcess(0x1000, false, window.ProcessId);
        if (process.IsInvalid)
            return false;

        var family = new StringBuilder(128);
        uint size = (uint)family.Capacity;
        return GetPackageFamilyName(process, ref size, family) == 0 && family.ToString() == NotepadFamily;
    }

    private static bool IsEditableWindow(HostWindow window, nint edit)
    {
        if (edit == 0 || !IsWindowUnicode(edit) || !IsWindowEnabled(edit) || !IsWindowVisible(edit) ||
            GetWindowThreadProcessId(edit, out int process) == 0 || process != window.ProcessId ||
            GetAncestor(edit, 2) != window.Handle)
            return false;

        const long unsupportedStyles = 0x0020 | 0x0800; // Password or read-only.
        return (GetWindowLongPtr(edit, -16).ToInt64() & unsupportedStyles) == 0;
    }

    private static string WindowClass(nint edit)
    {
        var name = new StringBuilder(256);
        GetClassName(edit, name, name.Capacity);
        return name.ToString();
    }

    public static bool IsReviewForeground(nint reviewWindow)
    {
        // An activated XAML island can report its input site as the foreground
        // HWND. Match this exact top-level desk, never a sibling or owned dialog.
        const uint root = 2;
        nint active = GetForegroundWindow();
        return reviewWindow != 0 && (active == reviewWindow || (active != 0 && GetAncestor(active, root) == reviewWindow));
    }

    public static bool TryRestore(FocusedParagraph paragraph, nint reviewWindow)
    {
        nint host = paragraph.Field.Window.Handle;
        return IsReviewForeground(reviewWindow) && GetHostThread(paragraph.Field.Window) != 0 && SetForegroundWindow(host);
    }

    public static bool WaitForEditorFocus(FocusedParagraph paragraph) =>
        // Activation on another UI thread is asynchronous. Wait for its queue before reading the focused child.
        SendMessageTimeout(paragraph.Field.Window.Handle, 0, 0, 0, AbortIfHung, Timeout, out _) != 0 && IsActive(paragraph);

    public static bool WaitForNotepadEditorFocus(FocusedParagraph paragraph)
    {
        if (WaitForEditorFocus(paragraph))
            return true;

        // Restoring Notepad can activate its window before its editor regains focus.
        // Only wait inside that window, and stop if a different Notepad tab is already focused.
        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (GetForegroundWindow() != paragraph.Field.Window.Handle ||
                (GetFocusedNotepadEditor() is { } focused && focused.Editor != paragraph.NativeWindow))
                return false;
            Thread.Sleep(50);
            if (WaitForEditorFocus(paragraph))
                return true;
        }
        return false;
    }

    public static IDisposable? Watch(FocusedParagraph paragraph, Action changed) => Watch(paragraph, changed, false);

    internal static IDisposable? Watch(FocusedParagraph paragraph, Action changed, bool allowMultiline, bool notepadDocument = false)
    {
        if (paragraph.CopyOnly || !paragraph.UsesComposerPaste &&
            !Supports(paragraph, allowMultiline || paragraph.NativeParagraphStart is not null, notepadDocument))
            return null;
        var watch = new EditWatch(paragraph, changed);
        if (watch.Start())
            return watch;
        watch.Dispose();
        return null;
    }

    private static uint GetHostThread(HostWindow host)
    {
        uint thread = GetWindowThreadProcessId(host.Handle, out int process);
        return process == host.ProcessId && IsWindowVisible(host.Handle) && !IsIconic(host.Handle) ? thread : 0;
    }

    private static bool HasEditorFocus(HostWindow window, nint nativeWindow)
    {
        nint focused = GetFocusedChild(GetHostThread(window));
        return focused != 0 && (focused == nativeWindow ||
            (nativeWindow == 0 || nativeWindow == window.Handle) && GetAncestor(focused, 2) == window.Handle);
    }

    internal static nint FocusedChild(HostWindow host) => GetFocusedChild(GetHostThread(host));

    private static nint GetFocusedChild(uint thread)
    {
        var state = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        return thread != 0 && GetGUIThreadInfo(thread, ref state) ? state.Focus : 0;
    }

    string? IReviewHost.Read()
    {
        if (!IsCurrent)
            return null;
        if (notepadDocument)
            return ReadDocument()?.Read();
        if (snapshot.NotepadCaret is { } caret)
            return ReadNotepad(caret);
        if (!Send(GetTextLength, 0, 0, out nuint length) || length > (nuint)(allowMultiline ? MaxDocumentLength : MaxLength))
            return null;

        var buffer = new StringBuilder((int)length + 1);
        return SendMessageTimeoutText(Edit, GetText, (nuint)buffer.Capacity, buffer, AbortIfHung, Timeout, out nuint actual) != 0 &&
            actual == length && (nuint)buffer.Length == length ? EditorText(buffer.ToString()) : null;
    }

    internal (int Start, int End)? ReadSimpleSelection() => snapshot.NotepadCaret is null && snapshot.Outlook is null && IsCurrent &&
        Send(GetSelection, 0, 0, out nuint range) && range != unchecked((nuint)(nint)(-1))
        ? ((int)(range & 0xffff), (int)((range >> 16) & 0xffff)) : null;

    // A WinForms TextBox may select all on activation. Check only the saved
    // caret while our picker owns focus, never the inactive editor's text.
    internal bool HasWinFormsCaret(nint picker, int caret) =>
        IsReviewForeground(picker) && snapshot.Formatting is null && snapshot.NotepadCaret is null &&
        snapshot.Outlook is null && Supports(snapshot) &&
        WindowClass(Edit).StartsWith("WindowsForms10.EDIT.", StringComparison.OrdinalIgnoreCase) &&
        Send(GetSelection, 0, 0, out nuint range) && range == ((nuint)(uint)caret | (nuint)(uint)caret << 16) &&
        IsReviewForeground(picker);

    private string? ReadNotepad(int caret)
    {
        automation ??= WindowsFocusSource.CreateAutomation();
        if (replaceDispatched)
            return WindowsFocusSource.FindReviewField(automation, snapshot)?.PrepareParagraph()?.Read();

        if (notepadParagraph is null && CaptureNotepadCaret(snapshot.Field, Edit) == caret)
            notepadParagraph = WindowsFocusSource.FindReviewField(automation, snapshot)?.PrepareParagraph();
        return notepadParagraph?.Read();
    }

    private PreparedParagraph? ReadDocument() => WindowsFocusSource.FindReviewField(
        automation ??= WindowsFocusSource.CreateAutomation(), snapshot)?.PrepareDocument(NotepadDocument.MaximumLength);

    internal string? ReadNotepadReopenIdentity() => IsCurrent && automation is { } source
        ? NotepadTabIdentity.Read(source, snapshot.Field.Window) : null;

    internal (string Text, UnderlineSpan Span)? ReadNotepadDocumentSelection()
    {
        if (!notepadDocument || !IsCurrent || !Send(GetSelection, 0, 0, out nuint selection) ||
            selection == unchecked((nuint)(nint)(-1)) || ReadDocument() is not { } document ||
            document.Read() is not { Length: <= NotepadDocument.MaximumLength } text ||
            document.MatchesSelection is null)
            return null;
        int start = (int)(selection & 0xffff), end = (int)((selection >> 16) & 0xffff);
        if (end <= start || end > text.Length) return null;
        var span = new UnderlineSpan(start, end, text[start..end]);
        if (!document.MatchesSelection(text, span) || document.Read() != text || !IsCurrent ||
            !Send(GetSelection, 0, 0, out nuint confirmed) || confirmed != selection)
            return null;
        return (text, span);
    }

    private bool NotepadSelectionMatches(int start, int end) => ReadNotepadDocumentSelection() is { } actual &&
        actual.Text == snapshot.Text && actual.Span.Start == start && actual.Span.End == end;

    bool IReviewHost.Select(int start, int end)
    {
        if (!IsCurrent)
            return false;
        if (snapshot.Formatting is not null)
        {
            if (!RichEditRuns.Verify(snapshot, start, end) || !IsCurrent)
                return false;
            formattedSelection = (start, end);
        }
        if (notepadDocument)
        {
            if (existingNotepadSelection is { } existing)
                return existing == (start, end) && NotepadSelectionMatches(start, end);
            var range = new UnderlineSpan(start, end, snapshot.Text[start..end]);
            notepadSelection = ReadDocument()?.PrepareSelection?.Invoke(snapshot.Text, range);
            if (notepadSelection is null || !IsCurrent)
                return false;
            notepadSelection.Select();
            return true;
        }
        if (snapshot.NotepadCaret is not { } caret)
            return Send(SetSelection, (nuint)start, end, out _);

        var span = new UnderlineSpan(start, end, snapshot.Text[start..end]);
        notepadSelection = notepadParagraph?.PrepareSelection?.Invoke(snapshot.Text, span);
        if (notepadSelection is null || !IsCurrent || CaptureNotepadCaret(snapshot.Field, Edit) != caret)
            return false;

        notepadSelection.Select();
        return true;
    }

    bool IReviewHost.HasSelection(int start, int end)
    {
        if (!IsCurrent) return false;
        if (notepadSelection is { } selected) return selected.IsSelected();
        if (notepadDocument) return NotepadSelectionMatches(start, end);
        return snapshot.NotepadCaret is null && Send(GetSelection, 0, 0, out nuint value) &&
            value == ((nuint)(uint)start | (nuint)(uint)end << 16);
    }

    void IReviewHost.Replace(string replacement)
    {
        if (!IsCurrent) return;
        if (snapshot.Formatting is not null &&
            (!RichEditRuns.SimpleText(replacement) || formattedSelection is not { } range ||
             !RichEditRuns.Verify(snapshot, range.Start, range.End) || ReadSimpleSelection() != range))
            return;
        if (existingNotepadSelection is { } existing)
        {
            if (!NotepadSelectionMatches(existing.Start, existing.End)) return;
        }
        else if ((notepadDocument || snapshot.NotepadCaret is not null) && notepadSelection?.IsSelected() != true)
            return;
        replaceDispatched = true;
        SendMessageTimeoutString(Edit, ReplaceSelection, 1, replacement, AbortIfHung, Timeout, out _);
    }

    internal void ScrollDocumentSelection() => notepadSelection?.ScrollIntoView?.Invoke();

    internal bool MoveNotepadCaret(UnderlineSpan span, int from, Func<bool> permitted)
    {
        if (!IsCurrent || !permitted() || ReadDocument()?.PrepareCaret?.Invoke(snapshot.Text, span) is not { } position ||
            !IsCurrent || CaptureNotepadCaret(snapshot.Field, Edit) != from || !permitted())
            return false;

        position.Select();
        if (!IsCurrent || !position.IsSelected())
            return false;
        position.ScrollIntoView?.Invoke();
        return true;
    }

    private bool Send(uint message, nuint wparam, nint lparam, out nuint result) =>
        SendMessageTimeout(Edit, message, wparam, lparam, AbortIfHung, Timeout, out result) != 0;

    private sealed class EditWatch : IDisposable
    {
        private readonly NativeEditHost.WinEvent callback;
        private readonly FocusedParagraph target;
        private nint valueHook;
        private nint destroyHook;

        public EditWatch(FocusedParagraph target, Action changed)
        {
            this.target = target;
            callback = (_, kind, window, item, child, _, _) =>
            {
                if ((window == target.NativeWindow && window != 0 ||
                    (target.Outlook is not null || target.UsesComposerPaste && kind == 0x8001) && window == target.Field.Window.Handle) &&
                    item is 0 or -4 && child == 0)
                    changed();
            };
        }

        public bool Start()
        {
            valueHook = SetWinEventHook(0x800e, 0x800e, 0, callback, (uint)target.Field.Window.ProcessId, 0, 0);
            destroyHook = SetWinEventHook(0x8001, 0x8001, 0, callback, (uint)target.Field.Window.ProcessId, 0, 0);
            return valueHook != 0 && destroyHook != 0;
        }

        public void Dispose()
        {
            if (valueHook != 0)
                UnhookWinEvent(valueHook);
            if (destroyHook != 0)
                UnhookWinEvent(destroyHook);
            valueHook = destroyHook = 0;
            GC.KeepAlive(callback);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public uint Size, Flags;
        public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public int Left, Top, Right, Bottom;
    }

    private delegate void WinEvent(nint hook, uint kind, nint window, int item, int child, uint thread, uint time);

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out int process);
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo state);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowUnicode(nint window);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RealGetWindowClass(nint window, StringBuilder name, uint capacity);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int capacity);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")] private static extern nint SendMessageTimeout(nint window, uint message, nuint wparam, nint lparam, uint flags, uint timeout, out nuint result);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)] private static extern nint SendMessageTimeoutText(nint window, uint message, nuint wparam, StringBuilder text, uint flags, uint timeout, out nuint result);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)] private static extern nint SendMessageTimeoutString(nint window, uint message, nuint wparam, string text, uint flags, uint timeout, out nuint result);
    [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint first, uint last, nint module, WinEvent callback, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(nint hook);
    [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int process);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackageFamilyName(SafeProcessHandle process, ref uint length, StringBuilder name);
}
