using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WritingAssistant.Focus;

// RichEdit's UI Automation provider can report IsReadOnly=false even on a
// protected run. Ask the control's Text Object Model (TOM) for editable
// character-format boundaries. Keep offsets only, never a cross-thread COM object.
internal sealed class RichEditRuns
{
    private const uint NativeObjectModel = 0xfffffff0;
    private static readonly Guid TextDocument = new("8CC497C0-A1DF-11CE-8098-00AA0047BE5D");
    private const int CharacterFormat = 13;
    private const int MaxRuns = 32;
    private readonly List<(int Start, int End)> editable = [];

    internal bool Includes(int start, int end) =>
        start >= 0 && start < end && editable.Any(run => start >= run.Start && end <= run.End);

    internal static bool SimpleText(string text) => text.Length > 0 &&
        !text.Any(char.IsControl) && text.AsSpan().IndexOfAny('\u2028', '\u2029', '\ufffc') < 0 &&
        !text.Contains("://", StringComparison.Ordinal) && !text.Contains("www.", StringComparison.OrdinalIgnoreCase);

    internal static RichEditRuns? Capture(FocusedParagraph snapshot, int offset, bool documentOffsets = false)
    {
        string body = snapshot.Text.TrimEnd('\r', '\n');
        if (!SimpleText(body) || body.Length > NativeEditHost.MaxLength || offset < 0 ||
            !NativeEditHost.IsActive(snapshot))
            return null;
        try
        {
            if (Open(snapshot.NativeWindow) is not { } document)
                return null;
            dynamic doc = document;
            dynamic paragraph = doc.Range(offset, offset + body.Length);
            if ((int)paragraph.Start != offset || (int)paragraph.End != offset + body.Length ||
                (int)paragraph.Font.Hidden != 0 || (string?)paragraph.Text != body)
                return null;

            var result = new RichEditRuns();
            long started = Stopwatch.GetTimestamp();
            int origin = documentOffsets ? 0 : offset;
            int position = offset;
            for (int i = 0; position < offset + body.Length; i++)
            {
                if (i >= MaxRuns || Stopwatch.GetElapsedTime(started).TotalMilliseconds > 75)
                    return null;
                dynamic run = doc.Range(position, position);
                run.Expand(CharacterFormat);
                int end = Math.Min((int)run.End, offset + body.Length);
                if ((int)run.Start > position || end <= position)
                    return null;
                if (Editable(doc.Range(position, end)))
                    result.editable.Add((position - origin, end - origin));
                position = end;
            }
            return result.editable.Count > 0 && NativeEditHost.IsActive(snapshot) ? result : null;
        }
        catch (Exception error) when (FocusMonitor.IsProviderFailure(error) || error is InvalidCastException)
        {
            return null;
        }
    }

    // Formatting can change without a text-change event. Recheck immediately
    // before dispatch, including the exact character offsets in the live editor.
    internal static bool Verify(FocusedParagraph snapshot, int start, int end)
    {
        int offset = snapshot.NativeParagraphStart ?? 0;
        if (snapshot.Formatting is not { } runs ||
            !runs.Includes(start - offset, end - offset) || end - offset > snapshot.Text.Length ||
            !NativeEditHost.IsActive(snapshot))
            return false;
        try
        {
            if (Open(snapshot.NativeWindow) is not { } document)
                return false;
            dynamic doc = document;
            dynamic run = doc.Range(start, start);
            run.Expand(CharacterFormat);
            if ((int)run.Start > start || (int)run.End < end)
                return false;
            dynamic target = doc.Range(start, end);
            return (int)target.Start == start && (int)target.End == end && Editable(target) &&
                (string?)target.Text == snapshot.Text[(start - offset)..(end - offset)];
        }
        catch (Exception error) when (FocusMonitor.IsProviderFailure(error) || error is InvalidCastException)
        {
            return false;
        }
    }

    private static bool Editable(dynamic range)
    {
        dynamic font = range.Font;
        return (int)font.Protected == 0 && (int)font.Hidden == 0 && (int)range.CanEdit() == -1;
    }

    private static object? Open(nint window) =>
        AccessibleObjectFromWindow(window, NativeObjectModel, in TextDocument, out object? document) == 0
            ? document : null;

    [DllImport("oleacc.dll")]
    private static extern int AccessibleObjectFromWindow(nint window, uint objectId, in Guid interfaceId,
        [MarshalAs(UnmanagedType.Interface)] out object? document);
}
