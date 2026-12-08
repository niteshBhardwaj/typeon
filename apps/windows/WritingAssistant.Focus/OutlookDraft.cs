using System.Runtime.InteropServices;
using Microsoft.CSharp.RuntimeBinder;

namespace WritingAssistant.Focus;

internal enum OutlookFieldKind
{
    Subject,
    Body,
}

internal enum OutlookSurface
{
    Subject,
    InlineReply,
    PopOutCompose,
}

// Bind to the existing Outlook window and outgoing item before requesting any text.
internal sealed class OutlookDraft
{
    private const int Explorer = 34;
    private const int Inspector = 35;
    private const int MailItem = 43;
    private const int MainTextStory = 1;
    private const int NoProtection = -1;
    private const int MaxLength = 4096;
    private static readonly Guid OutlookApplication = new("0006F03A-0000-0000-C000-000000000046");

    private readonly HostWindow host;
    private readonly object item;
    private readonly object? document;
    private int? paragraphStart;

    private OutlookDraft(HostWindow host, OutlookFieldKind kind, OutlookSurface surface, object item, object? document)
    {
        this.host = host;
        Kind = kind;
        Surface = surface;
        this.item = item;
        this.document = document;
    }

    public OutlookFieldKind Kind { get; }
    public OutlookSurface Surface { get; }

    internal static OutlookDraft? TryCapture(FieldIdentity identity, IFocusField field) =>
        field.OutlookKind is { } kind ? TryOpen(identity.Window, kind) : null;

    private static OutlookDraft? TryOpen(HostWindow host, OutlookFieldKind kind)
    {
        try
        {
            if (GetForegroundWindow() != host.Handle || GetActiveObject(OutlookApplication, 0, out object active) != 0)
                return null;

            dynamic app = active;
            dynamic? window = app.ActiveWindow();
            if (window is not IOleWindow native || native.GetWindow(out nint handle) != 0 || handle != host.Handle)
                return null;

            int windowClass = window.Class;
            if (windowClass != Inspector && (windowClass != Explorer || kind != OutlookFieldKind.Body))
                return null;

            bool inline = windowClass == Explorer;
            dynamic? item = inline ? window.ActiveInlineResponse : window.CurrentItem;
            if (item is null)
                return null;
            int itemClass = item.Class;
            if (itemClass != MailItem || !CanReadMail(item.MessageClass as string, item.Sent is false, item.Submitted is false))
                return null;

            if (kind == OutlookFieldKind.Subject)
                return new(host, kind, OutlookSurface.Subject, item, null);

            dynamic? editor = inline ? window.ActiveInlineResponseWordEditor : window.WordEditor;
            if (editor is null || editor.ReadOnly is not false || editor.ProtectionType != NoProtection)
                return null;

            return new(host, kind, inline ? OutlookSurface.InlineReply : OutlookSurface.PopOutCompose, item, editor);
        }
        catch (Exception error) when (IsProviderFailure(error))
        {
            return null;
        }
    }

    // Received mail, submitted mail, and custom item classes are ineligible.
    internal static bool CanReadMail(string? messageClass, bool unsent, bool unsubmitted) =>
        unsent && unsubmitted && string.Equals(messageClass, "IPM.Note", StringComparison.OrdinalIgnoreCase);

    internal static bool IsProviderFailure(Exception error) => error is COMException or RuntimeBinderException;

    public bool IsCurrent() => TryOpen(host, Kind) is { } current && SameTarget(current);

    private bool SameTarget(OutlookDraft current) => Surface == current.Surface &&
        SameObject(item, current.item) && (document is null || current.document is { } doc && SameObject(document, doc));

    private static bool SameObject(object first, object second)
    {
        if (ReferenceEquals(first, second))
            return true;

        nint left = Marshal.GetIUnknownForObject(first);
        try
        {
            nint right = Marshal.GetIUnknownForObject(second);
            try { return left == right; }
            finally { Marshal.Release(right); }
        }
        finally { Marshal.Release(left); }
    }

    public PreparedParagraph Prepare(IFocusField field)
    {
        if (Kind == OutlookFieldKind.Subject)
            return new(() => IsCurrent() ? ReadSubject(field) : null);

        // UI Automation provides screen coordinates when they agree with the Word editor's range.
        PreparedParagraph? geometry = field.PrepareParagraph();
        return new(() => IsCurrent() ? ReadInitialBody() : null, geometry?.Measure);
    }

    private string? ReadInitialBody()
    {
        if (GetBodyParagraph(requireCaret: true) is not { } paragraph || paragraph.Text is not string text ||
            text.Length > MaxLength)
            return null;

        paragraphStart = (int)paragraph.Start;
        return text;
    }

    private string? ReadSubject(IFocusField field)
    {
        string? value = field.ReadOutlookSubject();
        dynamic mail = item;
        return value is { Length: <= MaxLength } && mail.Subject is string subject && value == subject ? subject : null;
    }

    private dynamic? GetBodyParagraph(bool requireCaret)
    {
        dynamic? doc = document;
        if (doc is null)
            return null;

        dynamic range;
        if (requireCaret)
        {
            dynamic windows = doc.Windows;
            if (windows.Count != 1)
                return null;
            range = windows.Item(1).Selection.Range;
        }
        else if (paragraphStart is int start)
            range = doc.Range(start, start);
        else
            return null;

        if (range.StoryType != MainTextStory || range.Paragraphs.Count != 1)
            return null;

        dynamic paragraph = range.Paragraphs.Item(1).Range;
        int first = paragraph.Start;
        int last = paragraph.End;
        return last >= first && last - first <= MaxLength && (paragraphStart is null || first == paragraphStart)
            ? paragraph : null;
    }

    internal sealed class OutlookReview(OutlookDraft draft, FocusedParagraph snapshot) : IReviewHost
    {
        private readonly Interop.UIAutomationClient.IUIAutomation2 automation = WindowsFocusSource.CreateAutomation();
        private UnderlineSpan? selected;
        private object? wordRange;
        public bool Dispatched { get; private set; }

        private IFocusField? GetField() => NativeEditHost.IsActive(snapshot) &&
            WindowsFocusSource.FindReviewField(automation, snapshot) is { } field && field.OutlookKind == draft.Kind &&
            draft.IsCurrent() ? field : null;

        public bool IsCurrent => GetField() is not null;

        public string? Read()
        {
            if (GetField() is not { } field)
                return null;
            if (draft.Kind == OutlookFieldKind.Subject)
                return draft.ReadSubject(field);

            dynamic? paragraph = draft.GetBodyParagraph(requireCaret: !Dispatched);
            return paragraph?.Text is string text && text.Length <= MaxLength ? text : null;
        }

        public bool Select(int start, int end)
        {
            if (Read() != snapshot.Text)
                return false;

            var span = new UnderlineSpan(start, end, snapshot.Text[start..end]);
            if (draft.Kind == OutlookFieldKind.Subject)
            {
                // Subject is a single-line property. The outer edit guard rechecks the full snapshot before setting it.
                selected = span;
                return true;
            }

            dynamic? paragraph = draft.GetBodyParagraph(requireCaret: true);
            if (paragraph is null)
                return false;

            dynamic doc = draft.document!;
            int first = paragraph.Start;
            int last = paragraph.End;
            int startUnits = FindUnits(start);
            int endUnits = FindUnits(end);
            if (startUnits < 0 || endUnits <= startUnits || !IsCurrent)
                return false;

            dynamic exact = doc.Range(first + startUnits, first + endUnits);
            if (exact.Text is not string text || text != span.Original || exact.Hyperlinks.Count != 0)
                return false;
            exact.Select();
            selected = span;
            wordRange = exact;
            return true;

            int FindUnits(int offset) => UnderlineRanges.FindCharacterUnits(snapshot.Text[..offset],
                units => units <= last - first ? doc.Range(first, first + units).Text as string ?? string.Empty : null);
        }

        public bool HasSelection(int start, int end)
        {
            if (!IsCurrent || selected is not { } span || span.Start != start || span.End != end)
                return false;
            return draft.Kind == OutlookFieldKind.Subject ? Read() == snapshot.Text : IsSelectedWordRange(span.Original);
        }

        private bool IsSelectedWordRange(string expected)
        {
            if (wordRange is not { } range || draft.document is not { } document)
                return false;

            dynamic exact = range;
            dynamic doc = document;
            dynamic actual = doc.Windows.Item(1).Selection.Range;
            int story = actual.StoryType;
            int start = actual.Start;
            int end = actual.End;
            return story == MainTextStory && start == (int)exact.Start && end == (int)exact.End &&
                actual.Text is string text && text == expected;
        }

        public void Replace(string replacement)
        {
            if (replacement.IndexOfAny(['\r', '\n', '\0']) >= 0 || selected is not { } span ||
                Read() != snapshot.Text || !IsCurrent)
                return;

            if (draft.Kind == OutlookFieldKind.Subject)
            {
                string newSubject = string.Concat(snapshot.Text.AsSpan(0, span.Start), replacement, snapshot.Text.AsSpan(span.End));
                dynamic mail = draft.item;
                Dispatched = true;
                mail.Subject = newSubject;
            }
            else if (IsSelectedWordRange(span.Original))
            {
                dynamic range = wordRange!;
                Dispatched = true;
                range.Text = replacement;
            }
        }
    }

    [ComImport]
    [Guid("00000114-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IOleWindow
    {
        [PreserveSig] int GetWindow(out nint handle);
        [PreserveSig] int ContextSensitiveHelp([MarshalAs(UnmanagedType.Bool)] bool enter);
    }

    [DllImport("oleaut32.dll", ExactSpelling = true)]
    private static extern int GetActiveObject(in Guid clsid, nint reserved, [MarshalAs(UnmanagedType.IUnknown)] out object result);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();
}
