using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using Interop.UIAutomationClient;
using TypeOn.Preferences;

namespace WritingAssistant.Focus;

internal sealed class WindowsFocusSource : IFocusSource
{
    private static readonly int[] ChangeEvents =
        [UIA_EventIds.UIA_Text_TextChangedEventId, UIA_EventIds.UIA_Text_TextSelectionChangedEventId];

    private readonly IUIAutomation2 automation;
    private readonly FocusEvents focusEvents;
    private readonly Action<FocusChange> signal;
    private Subscription? subscription;

    public WindowsFocusSource(Action<FocusChange> signal)
    {
        this.signal = signal;
        automation = CreateAutomation();
        focusEvents = new(() => signal(FocusChange.Focus));
        // No cache request: the notification is only a signal to refresh on this worker.
        automation.AddFocusChangedEventHandler(null, focusEvents);
    }

    internal static IUIAutomation2 CreateAutomation()
    {
        var automation = (IUIAutomation2)new CUIAutomation8();
        automation.AutoSetFocus = 0;
        automation.ConnectionTimeout = 500;
        automation.TransactionTimeout = 500;
        return automation;
    }

    internal static IFocusField? FindReviewField(IUIAutomation2 automation, FocusedParagraph snapshot)
    {
        if (automation.GetFocusedElement() is not { } element)
            return null;

        var field = new AutomationField(element);
        if (field.ProcessId != snapshot.Field.Window.ProcessId || field.NativeWindow != snapshot.NativeWindow ||
            field.GetIdentity(snapshot.Field.Window) != snapshot.Field || field.IsProtected is not false)
            return null;
        string name = GetProcessName(field.ProcessId);
        if (snapshot.IsChromeComposer)
        {
            if (!FocusedParagraph.SupportsWebComposer(name) ||
                !field.AllowsBrowserCapture(snapshot.Field.Window, name) ||
                BrowserHosts(automation, snapshot.Field.Window, field, name) is not { } hosts ||
                !hosts.SequenceEqual(snapshot.ChromeHosts!)) return null;
            return field;
        }
        return (!snapshot.UsesComposerPaste || ComposerEdit.IsHost(name)) &&
            FocusMonitor.BrowserFieldAllowsRead(field, snapshot.Field.Window, name) ? field : null;
    }

    // Only test the age of the session's last input. No input details are
    // received, recorded or traced. Fall back to normal polling on failure.
    public bool IsSessionIdle
    {
        get
        {
            var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
            return GetLastInputInfo(ref info) && unchecked(GetTickCount() - info.Time) is >= 2000 and < int.MaxValue;
        }
    }

    public HostWindow? Foreground
    {
        get
        {
            nint hwnd = GetForegroundWindow();
            return hwnd != 0 && GetWindowThreadProcessId(hwnd, out int pid) != 0 ? new(hwnd, pid) : null;
        }
    }

    public string GetExecutableName(int processId) => GetProcessName(processId);

    private static string GetProcessName(int processId)
    {
        using Process target = Process.GetProcessById(processId);
        return target.ProcessName;
    }

    public IFocusField? FocusedField => automation.GetFocusedElement() is { } element ? new AutomationField(element) : null;

    public string[]? GetBrowserDocumentHosts(HostWindow window, IFocusField field, string executable) =>
        BrowserHosts(automation, window, field, executable);

    private static string[]? BrowserHosts(IUIAutomation2 automation, HostWindow window, IFocusField field, string executable)
    {
        if (field is not AutomationField target)
            return null;
        if (executable.Equals("firefox", StringComparison.OrdinalIgnoreCase))
            return BrowserWritingField.GetFirefoxDocumentHosts(window.Handle, target.Element.GetRuntimeId());

        var walker = automation.RawViewWalker;
        var root = automation.ElementFromHandle(window.Handle);
        if (target.Element.CurrentFrameworkId != "Chrome" ||
            BrowserWritingField.ChromiumFrameId(target.Element.GetRuntimeId()) is not { } frame)
            return null;

        var hosts = new List<string>();
        IUIAutomationElement? element = target.Element;
        bool reachedNativeContentWindow = false;
        for (int depth = 0; element is not null && depth < 48; depth++)
        {
            if (automation.CompareElements(element, root) != 0)
                return reachedNativeContentWindow ? [.. hosts] : null;
            if (element.CurrentProcessId != window.ProcessId || element.CurrentIsOffscreen != 0)
                return null;
            var child = element;
            element = walker.GetParentElement(element);
            if (reachedNativeContentWindow || element is null)
                continue;

            var parentFrame = element.CurrentFrameworkId == "Chrome"
                ? BrowserWritingField.ChromiumFrameId(element.GetRuntimeId()) : null;
            if (frame == parentFrame)
                continue;
            if (parentFrame is null)
            {
                var contentWindow = element.CurrentNativeWindowHandle;
                if (element.CurrentFrameworkId != "Win32" || element.CurrentClassName != "Chrome_RenderWidgetHostHWND" ||
                    contentWindow == 0 || GetAncestor(contentWindow, 2) != window.Handle)
                    return null;
                reachedNativeContentWindow = true;
            }
            else
                frame = parentFrame.Value;

            // An iframe container belongs to the enclosing page's frame. Only the document at
            // the native frame boundary provides the URL for the frame we are leaving.
            if (depth == 0 || child.CurrentControlType != UIA_ControlTypeIds.UIA_DocumentControlTypeId ||
                child.CurrentAutomationId != "RootWebArea" ||
                child.GetCurrentPattern(UIA_PatternIds.UIA_ValuePatternId) is not
                    IUIAutomationValuePattern { CurrentIsReadOnly: not 0 } metadata ||
                metadata.CurrentValue is not { } address || DomainExclusions.DocumentHost(address) is not { } host)
                return null;
            if (hosts.Count == 0)
                target.FlowPage = host is "labs.google" or "flow.google.com" &&
                    FocusedParagraph.IsFlowPage(address, host == "flow.google.com" ? target.Element.CurrentName : null);
            hosts.Add(host);
        }
        return null;
    }

    public void Watch(IFocusField? field, FieldIdentity? identity)
    {
        if (subscription?.Identity == identity)
            return;

        Unsubscribe();
        if (field is not AutomationField target || identity is not { } key)
            return;

        var next = new Subscription(key, target.Element, new ElementEvents(signal));
        subscription = next;
        foreach (int eventId in ChangeEvents)
        {
            automation.AddAutomationEventHandler(eventId, target.Element, TreeScope.TreeScope_Element, null, next.Handler);
            next.Registered++;
        }
    }

    private void Unsubscribe()
    {
        if (subscription is not { } previous)
            return;

        subscription = null;
        previous.Handler.Stop();
        foreach (int eventId in ChangeEvents.AsSpan(0, previous.Registered))
        {
            try
            {
                automation.RemoveAutomationEventHandler(eventId, previous.Element, previous.Handler);
            }
            catch (COMException)
            {
                // The old provider may have exited. The retired callback cannot schedule work.
            }
        }
    }

    public void Dispose()
    {
        Unsubscribe();
        automation.RemoveFocusChangedEventHandler(focusEvents);
    }

    private sealed class AutomationField(IUIAutomationElement element) : IFocusField
    {
        private const int MaxParagraphLength = 4096;
        public bool FlowPage { get; set; }
        public bool? VideoRightToLeft { get; private set; }
        public IUIAutomationElement Element => element;
        public int ProcessId => element.CurrentProcessId;
        public nint NativeWindow => element.CurrentNativeWindowHandle;

        // Ignore the default false value. A provider that doesn't establish password status is ineligible.
        public bool? IsProtected => element.GetCurrentPropertyValueEx(UIA_PropertyIds.UIA_IsPasswordPropertyId, 1) as bool?;

        // HTML autocomplete purpose is not reliably exposed to desktop clients. Only read fields the browser establishes as multiline.
        // Chrome exposes bare contenteditable elements as writable groups,
        // unlike role=textbox and textarea. Never accept arbitrary groups.
        private bool IsWebGroup => element.CurrentIsEnabled != 0 &&
            element.CurrentControlType == UIA_ControlTypeIds.UIA_GroupControlTypeId &&
            element.CurrentFrameworkId == "Chrome" && element.CurrentAriaRole == "group" &&
            element.CurrentHasKeyboardFocus != 0 && element.CurrentIsOffscreen == 0 &&
            element.GetCurrentPattern(UIA_PatternIds.UIA_TextPatternId) is IUIAutomationTextPattern text &&
            text.DocumentRange?.GetAttributeValue(UIA_TextAttributeIds.UIA_IsReadOnlyAttributeId) is false;

        public bool AllowsBrowserCapture(HostWindow host, string executable) =>
            (IsEditableControl || FocusedParagraph.SupportsWebComposer(executable) && IsWebGroup) &&
            (executable.Equals("firefox", StringComparison.OrdinalIgnoreCase)
                ? BrowserWritingField.IsFirefoxMultiline(host.Handle, element.GetRuntimeId())
                : BrowserWritingField.IsMultiline(element.CurrentAriaProperties));

        // The opt-in trace records provider capabilities without names, values or text ranges.
        public string DescribeCapabilities() =>
            $"control={element.CurrentControlType}\tkeyboardFocus={element.CurrentHasKeyboardFocus != 0}" +
            $"\tenabled={element.CurrentIsEnabled != 0}\toffscreen={element.CurrentIsOffscreen != 0}" +
            $"\ttext={HasPattern(UIA_PropertyIds.UIA_IsTextPatternAvailablePropertyId)}" +
            $"\ttext2={HasPattern(UIA_PropertyIds.UIA_IsTextPattern2AvailablePropertyId)}" +
            $"\tvalue={HasPattern(UIA_PropertyIds.UIA_IsValuePatternAvailablePropertyId)}";

        private bool HasPattern(int property) => element.GetCurrentPropertyValueEx(property, 1) is true;

        private bool IsEditableControl => element.CurrentIsEnabled != 0 &&
            element.CurrentControlType is UIA_ControlTypeIds.UIA_EditControlTypeId or UIA_ControlTypeIds.UIA_DocumentControlTypeId;

        public OutlookFieldKind? OutlookKind
        {
            get
            {
                if (!IsEditableControl || element.CurrentIsOffscreen != 0)
                    return null;
                if (element.CurrentAutomationId == "Body" ||
                    element.CurrentClassName.Equals("_WwG", StringComparison.OrdinalIgnoreCase))
                    return OutlookFieldKind.Body;
                if (element.CurrentControlType != UIA_ControlTypeIds.UIA_EditControlTypeId || !SupportsBoundsOnly)
                    return null;
                return element.CurrentAutomationId is "4294" or "Subject" ||
                    (element.GetCurrentPropertyValueEx(UIA_PropertyIds.UIA_LabeledByPropertyId, 1) is IUIAutomationElement label &&
                        label.CurrentName is "Subject" or "Subject:") ? OutlookFieldKind.Subject : null;
            }
        }

        public string? ReadOutlookSubject() => OutlookKind == OutlookFieldKind.Subject &&
            element.GetCurrentPattern(UIA_PatternIds.UIA_ValuePatternId) is IUIAutomationValuePattern value
            ? value.CurrentValue : null;

        public Rectangle? Bounds
        {
            get
            {
                if ((!IsEditableControl && !IsWebGroup) || element.CurrentIsOffscreen != 0)
                    return null;

                var bounds = element.CurrentBoundingRectangle;
                return Rectangle.FromLTRB(bounds.left, bounds.top, bounds.right, bounds.bottom);
            }
        }

        public bool SupportsBoundsOnly => IsEditableControl &&
            element.GetCurrentPattern(UIA_PatternIds.UIA_ValuePatternId) is IUIAutomationValuePattern { CurrentIsReadOnly: 0 };

        public FieldIdentity? GetIdentity(HostWindow host)
        {
            nint hwnd = element.CurrentNativeWindowHandle;
            if (element.CurrentHasKeyboardFocus == 0 || (hwnd != 0 && GetAncestor(hwnd, 2) != host.Handle))
                return null;

            int[] id = element.GetRuntimeId();
            return id is { Length: > 0 } ? new(host, string.Join('.', id)) : null;
        }

        public PreparedParagraph? PrepareExcelFormulaBar()
        {
            if (!IsEditableControl || element.CurrentIsOffscreen != 0 || element.CurrentAutomationId != "FormulaBar" ||
                element.GetCurrentPattern(UIA_PatternIds.UIA_TextPatternId) is not IUIAutomationTextPattern pattern ||
                pattern.DocumentRange is not { } range ||
                range.GetAttributeValue(UIA_TextAttributeIds.UIA_IsReadOnlyAttributeId) is not false)
                return null;

            string Read() => range.GetText(ExcelFormulaBar.MaxLength + 1);
            return new(Read, (snapshot, spans) => Read() == snapshot ? UnderlineRanges.Measure(range, snapshot, spans) : []);
        }

        public PreparedParagraph? PrepareOneNoteOutline()
        {
            // OneNote exposes each editable note container as an Outline document and the page title separately.
            if (element.CurrentControlType != UIA_ControlTypeIds.UIA_DocumentControlTypeId ||
                !string.Equals(element.CurrentLocalizedControlType, "outline", StringComparison.OrdinalIgnoreCase))
                return null;

            return PrepareParagraph();
        }

        public PreparedParagraph? PrepareDocument(int limit)
        {
            if (!IsEditableControl || element.CurrentIsOffscreen != 0 || IsProtected is not false ||
                element.GetCurrentPattern(UIA_PatternIds.UIA_TextPatternId) is not IUIAutomationTextPattern pattern ||
                pattern.DocumentRange is not { } range ||
                range.GetAttributeValue(UIA_TextAttributeIds.UIA_IsReadOnlyAttributeId) is not false)
                return null;

            string Read() => range.GetText(limit + 1);
            IUIAutomationTextRange? Resolve(string snapshot, UnderlineSpan span) =>
                Read() == snapshot ? UnderlineRanges.FindRange(range, snapshot, span) : null;
            return new(Read, (snapshot, spans) => Read() == snapshot ? UnderlineRanges.MeasureVisible(pattern, range, snapshot, spans) : [],
                PrepareSelection: (snapshot, span) => Resolve(snapshot, span) is { } exact ? ExactSelection(pattern, exact, span) : null,
                MatchesSelection: (snapshot, span) => MatchesDocumentSelection(pattern, range, snapshot, span),
                PrepareCaret: (snapshot, span) =>
                {
                    if (Resolve(snapshot, span) is not { } exact)
                        return null;
                    var caret = exact.Clone();
                    caret.MoveEndpointByRange(TextPatternRangeEndpoint.TextPatternRangeEndpoint_End, caret,
                        TextPatternRangeEndpoint.TextPatternRangeEndpoint_Start);
                    return new(caret.Select, () => pattern.GetSelection() is { Length: 1 } selection &&
                        selection.GetElement(0).Compare(caret) != 0, () => exact.ScrollIntoView(0));
                });
        }

        private static bool MatchesDocumentSelection(IUIAutomationTextPattern pattern, IUIAutomationTextRange document,
            string snapshot, UnderlineSpan span)
        {
            const TextPatternRangeEndpoint startPoint = TextPatternRangeEndpoint.TextPatternRangeEndpoint_Start;
            const TextPatternRangeEndpoint endPoint = TextPatternRangeEndpoint.TextPatternRangeEndpoint_End;
            if (pattern.GetSelection() is not { Length: 1 } ranges || ranges.GetElement(0) is not { } actual ||
                actual.CompareEndpoints(startPoint, actual, endPoint) == 0 || actual.CompareEndpoints(startPoint, document, startPoint) < 0 ||
                actual.CompareEndpoints(endPoint, document, endPoint) > 0 ||
                actual.GetAttributeValue(UIA_TextAttributeIds.UIA_IsReadOnlyAttributeId) is not false)
                return false;

            // The prefix ties the native offsets to the accessibility range even for repeated text.
            var prefix = document.Clone();
            prefix.MoveEndpointByRange(endPoint, actual, startPoint);
            return MatchesNativeText(prefix.GetText(span.Start + 2), snapshot.AsSpan(0, span.Start)) &&
                MatchesNativeText(actual.GetText(span.Original.Length + 2), span.Original) &&
                pattern.GetSelection() is { Length: 1 } confirmed && confirmed.GetElement(0).Compare(actual) != 0;

            // Notepad can report a synthetic trailing CR when a range ends at a paragraph boundary.
            static bool MatchesNativeText(string? actual, ReadOnlySpan<char> expected) => actual is not null &&
                (actual.AsSpan().SequenceEqual(expected) || actual.Length == expected.Length + 1 &&
                    actual[^1] == '\r' && actual.AsSpan(0, expected.Length).SequenceEqual(expected));
        }

        // Chromium reports a virtual stop past the final editable text node for
        // Ctrl+A and selections ending at the last character. Only discard an
        // empty, editable tail. A real selection outside the field is invalid.
        private bool WithinDocument(IUIAutomationTextRange range, IUIAutomationTextRange document)
        {
            const TextPatternRangeEndpoint start = TextPatternRangeEndpoint.TextPatternRangeEndpoint_Start;
            const TextPatternRangeEndpoint end = TextPatternRangeEndpoint.TextPatternRangeEndpoint_End;
            if (range.CompareEndpoints(start, document, start) < 0)
                return false;
            if (range.CompareEndpoints(end, document, end) <= 0)
                return true;
            if (element.CurrentFrameworkId != "Chrome" || element.CurrentAriaRole != "textbox" ||
                range.GetAttributeValue(UIA_TextAttributeIds.UIA_IsReadOnlyAttributeId) is not false)
                return false;
            var tail = range.Clone();
            tail.MoveEndpointByRange(start, document, end);
            if (tail.GetAttributeValue(UIA_TextAttributeIds.UIA_IsReadOnlyAttributeId) is not false ||
                tail.GetText(1) != string.Empty)
                return false;
            range.MoveEndpointByRange(end, document, end);
            return true;
        }

        public PreparedParagraph? PrepareComposer()
        {
            bool group = IsWebGroup && FocusedParagraph.SupportsWebComposer(GetProcessName(ProcessId));
            if ((!group && (!IsEditableControl || element.CurrentAriaRole != "textbox" ||
                element.GetCurrentPattern(UIA_PatternIds.UIA_ValuePatternId) is not IUIAutomationValuePattern { CurrentIsReadOnly: 0 })) ||
                element.CurrentIsOffscreen != 0 || IsProtected is not false ||
                element.CurrentFrameworkId != "Chrome" || !BrowserWritingField.IsMultiline(element.CurrentAriaProperties) ||
                element.GetCurrentPattern(UIA_PatternIds.UIA_TextPatternId) is not IUIAutomationTextPattern pattern ||
                pattern.DocumentRange is not { } document ||
                document.GetAttributeValue(UIA_TextAttributeIds.UIA_IsReadOnlyAttributeId) is not false)
                return null;

            // The browser frame and the editable region can have opposite
            // directions. Query the document, not the browser-wide selection.
            if (FlowPage)
            {
                try
                {
                    VideoRightToLeft = document.GetAttributeValue(UIA_TextAttributeIds.UIA_TextFlowDirectionsAttributeId)
                        switch { 0 => false, 1 => true, _ => null };
                }
                catch (Exception error) when (FocusMonitor.IsProviderFailure(error))
                {
                    VideoRightToLeft = null;
                }
            }

            // The Chromium paragraph can include adjacent controls. Only use
            // the editable document, and never treat a truncated read as complete.
            string? Read()
            {
                if (document.GetText(NativeEditHost.MaxDocumentLength + 1)
                    is not { Length: <= NativeEditHost.MaxDocumentLength } text) return null;
                if (!group && text.Length == 1 && char.IsLetter(text[0]) &&
                    FocusedParagraph.SupportsWebComposer(GetProcessName(ProcessId)) &&
                    element.GetCurrentPattern(UIA_PatternIds.UIA_ValuePatternId) is IUIAutomationValuePattern
                        { CurrentIsReadOnly: 0, CurrentValue: "" } value &&
                    ComposerEdit.IsLabelArtifact(text, value.CurrentValue, element.CurrentName) &&
                    document.GetChildren() is { Length: 0 }) return "";
                return text;
            }
            (int Start, int End)? Selection(string snapshot)
            {
                const TextPatternRangeEndpoint start = TextPatternRangeEndpoint.TextPatternRangeEndpoint_Start;
                const TextPatternRangeEndpoint end = TextPatternRangeEndpoint.TextPatternRangeEndpoint_End;
                if (pattern.GetSelection() is not { Length: 1 } ranges || ranges.GetElement(0) is not { } selected ||
                    selected.GetAttributeValue(UIA_TextAttributeIds.UIA_IsReadOnlyAttributeId) is not false ||
                    !WithinDocument(selected, document))
                    return null;
                var prefix = document.Clone();
                prefix.MoveEndpointByRange(end, selected, start);
                var before = prefix.GetText(snapshot.Length + 1);
                var exact = selected.GetText(snapshot.Length + 1);
                if (before is null || exact is null || !snapshot.StartsWith(before, StringComparison.Ordinal) ||
                    !snapshot.AsSpan(before.Length).StartsWith(exact, StringComparison.Ordinal) || Read() != snapshot)
                    return null;
                return (before.Length, before.Length + exact.Length);
            }
            return new(Read, (snapshot, spans) => Read() == snapshot
                    ? UnderlineRanges.Measure(document, snapshot, spans, searchText: true) : [],
                (snapshot, span) => Read() == snapshot && UnderlineRanges.FindRange(document, snapshot, span, searchText: true) is { } exact
                    ? new PreparedSelection(exact.Select, () => Selection(snapshot) == (span.Start, span.End),
                        () => exact.ScrollIntoView(0)) : null,
                LocateCaret: snapshot => Selection(snapshot) is { } s && s.Start == s.End ? s.Start : null,
                SelectionOffsets: Selection,
                MatchesBlankComposer: snapshot =>
                {
                    var value = element.GetCurrentPattern(UIA_PatternIds.UIA_ValuePatternId) as IUIAutomationValuePattern;
                    if (!group && value is not { CurrentIsReadOnly: 0 }) return false;
                    if (!FocusedParagraph.SupportsWebComposer(GetProcessName(ProcessId)))
                        return ComposerEdit.IsBlankSurface(element.CurrentClassName, snapshot) &&
                            value?.CurrentValue == snapshot && Read() == snapshot;
                    var actual = value?.CurrentValue;
                    return (ComposerEdit.IsBlankWebSurface(snapshot, actual, group) ||
                        !group && ComposerEdit.IsGmailPlaceholder(snapshot) &&
                        (actual == "" || actual == snapshot || actual == "\n")) &&
                        document.GetChildren() is not { Length: > 0 } && Read() == snapshot;
                });
        }

        public PreparedParagraph? PrepareParagraph()
        {
            if (!IsEditableControl || element.CurrentIsOffscreen != 0)
                return null;

            var value = element.GetCurrentPattern(UIA_PatternIds.UIA_ValuePatternId) as IUIAutomationValuePattern;
            if (value is not null && value.CurrentIsReadOnly != 0)
                return null;

            IUIAutomationTextRange? range = null;
            var text2 = element.GetCurrentPattern(UIA_PatternIds.UIA_TextPattern2Id) as IUIAutomationTextPattern2;
            IUIAutomationTextPattern? text = null;
            if (text2 is not null)
            {
                IUIAutomationTextRange caret = text2.GetCaretRange(out int active);
                if (active != 0)
                    range = caret;
            }
            if (range is null)
            {
                text = element.GetCurrentPattern(UIA_PatternIds.UIA_TextPatternId) as IUIAutomationTextPattern;
                IUIAutomationTextRangeArray? selection = text?.GetSelection();
                if (selection is not { Length: 1 })
                    return null;

                range = selection.GetElement(0);
                range.MoveEndpointByRange(TextPatternRangeEndpoint.TextPatternRangeEndpoint_End, range,
                    TextPatternRangeEndpoint.TextPatternRangeEndpoint_Start);
            }

            var fieldRange = text?.DocumentRange ?? text2?.DocumentRange;
            if (fieldRange is null)
                return null;
            const TextPatternRangeEndpoint begin = TextPatternRangeEndpoint.TextPatternRangeEndpoint_Start;
            const TextPatternRangeEndpoint finish = TextPatternRangeEndpoint.TextPatternRangeEndpoint_End;
            if (range.CompareEndpoints(begin, fieldRange, begin) < 0)
                return null;
            if (range.CompareEndpoints(finish, fieldRange, finish) > 0)
            {
                if (element.CurrentFrameworkId != "Chrome" || range.CompareEndpoints(begin, range, finish) != 0)
                    return null;
                range.MoveEndpointByRange(finish, fieldRange, finish);
            }
            void ExpandWithinField(IUIAutomationTextRange target)
            {
                target.ExpandToEnclosingUnit(TextUnit.TextUnit_Paragraph);
                if (target.CompareEndpoints(begin, fieldRange, begin) < 0)
                    target.MoveEndpointByRange(begin, fieldRange, begin);
                if (target.CompareEndpoints(finish, fieldRange, finish) > 0)
                    target.MoveEndpointByRange(finish, fieldRange, finish);
            }
            ExpandWithinField(range);
            IUIAutomationTextRange? previousCharacter = null;
            // Some providers leave a collapsed paragraph at the end of the document.
            if (range.CompareEndpoints(TextPatternRangeEndpoint.TextPatternRangeEndpoint_Start, range,
                    TextPatternRangeEndpoint.TextPatternRangeEndpoint_End) == 0 &&
                range.CompareEndpoints(begin, fieldRange, begin) > 0 &&
                range.CompareEndpoints(TextPatternRangeEndpoint.TextPatternRangeEndpoint_End, fieldRange,
                    TextPatternRangeEndpoint.TextPatternRangeEndpoint_End) == 0)
            {
                var previous = range.Clone();
                if (previous.MoveEndpointByUnit(TextPatternRangeEndpoint.TextPatternRangeEndpoint_Start,
                        TextUnit.TextUnit_Character, -1) != 0)
                {
                    previousCharacter = previous;
                    range = previous.Clone();
                    ExpandWithinField(range);
                }
            }

            object readOnly = range.GetAttributeValue(UIA_TextAttributeIds.UIA_IsReadOnlyAttributeId);
            if (readOnly is not false && (value is null || readOnly is true))
                return null;

            // The character read also runs behind the focus and protection checks in FocusMonitor.
            // A terminal line break represents an empty paragraph after the previous line.
            string Read() => previousCharacter?.GetText(2)?.IndexOfAny(['\r', '\n', '\u2029']) >= 0
                ? string.Empty
                : range.GetText(MaxParagraphLength);

            int? LocateCaret(string snapshot)
            {
                const TextPatternRangeEndpoint start = TextPatternRangeEndpoint.TextPatternRangeEndpoint_Start;
                const TextPatternRangeEndpoint end = TextPatternRangeEndpoint.TextPatternRangeEndpoint_End;
                IUIAutomationTextRange? caret = null;
                if (text2 is not null && text2.GetCaretRange(out int active) is { } cursor && active != 0)
                    caret = cursor;
                else if (text?.GetSelection() is { Length: 1 } selection)
                    caret = selection.GetElement(0);

                if (caret is null || caret.CompareEndpoints(start, caret, end) != 0 ||
                    caret.CompareEndpoints(start, range, start) < 0 || caret.CompareEndpoints(end, range, end) > 0)
                    return null;

                var prefix = range.Clone();
                prefix.MoveEndpointByRange(end, caret, start);
                string before = prefix.GetText(snapshot.Length + 1);
                return snapshot.StartsWith(before, StringComparison.Ordinal) ? before.Length : null;
            }

            string? ReadLongParagraph() => range.GetText(NativeEditHost.MaxDocumentLength + 1)
                is { Length: <= NativeEditHost.MaxDocumentLength } body ? body : null;
            UnderlineRectangle[] Measure(string snapshot, IReadOnlyList<UnderlineSpan> spans)
            {
                bool extended = snapshot.Length > MaxParagraphLength;
                if ((extended ? ReadLongParagraph() : Read()) != snapshot)
                    return [];
                return UnderlineRanges.Measure(range, snapshot, spans, searchText: extended);
            }
            return new(Read, Measure,
                (snapshot, span) =>
                {
                    IUIAutomationTextPattern? selectionPattern = text ??
                        element.GetCurrentPattern(UIA_PatternIds.UIA_TextPatternId) as IUIAutomationTextPattern;
                    IUIAutomationTextRange? exact = Read() == snapshot ? UnderlineRanges.FindRange(range, snapshot, span) : null;
                    if (selectionPattern is null || exact is null)
                        return null;

                    return ExactSelection(selectionPattern, exact, span);
                }, LocateCaret: LocateCaret, ReadLongParagraph: ReadLongParagraph);
        }

        private static PreparedSelection ExactSelection(IUIAutomationTextPattern pattern, IUIAutomationTextRange exact,
            UnderlineSpan span) => new(exact.Select, () =>
            {
                IUIAutomationTextRangeArray? selection = pattern.GetSelection();
                return selection is { Length: 1 } && selection.GetElement(0) is { } actual &&
                    actual.Compare(exact) != 0 && actual.GetText(span.Original.Length + 1) == span.Original;
            }, () => exact.ScrollIntoView(0));

        public string? ReadWritingSelection(int limit) => FindWritingSelection()?.GetText(limit);

        public Rectangle? WritingCaret(HostWindow host, Rectangle viewport)
        {
            if ((!IsEditableControl && !IsWebGroup) || element.CurrentIsOffscreen != 0 || IsProtected is not false) return null;
            try
            {
                if (BrowserWritingField.AccessibleCaret(host, viewport) is { } caret) return caret;
            }
            catch (Exception error) when (FocusMonitor.IsProviderFailure(error)) { }
            if (element.GetCurrentPattern(UIA_PatternIds.UIA_TextPatternId) is not IUIAutomationTextPattern pattern ||
                pattern.GetSelection() is not { Length: 1 } selection)
                return null;
            var range = selection.GetElement(0);
            if (range.CompareEndpoints(TextPatternRangeEndpoint.TextPatternRangeEndpoint_Start, range,
                    TextPatternRangeEndpoint.TextPatternRangeEndpoint_End) != 0 ||
                range.GetBoundingRectangles() is not [var x, var y, var width, var height] ||
                !(width >= 0 && width <= 8 && height > 0 && height <= viewport.Height &&
                  x >= viewport.Left && x <= viewport.Right && y >= viewport.Top && y < viewport.Bottom))
                return null;
            // Collapsed UIA ranges commonly have zero width. Keep the line height.
            return Rectangle.Intersect(viewport, new(Math.Min(viewport.Right - 1, (int)Math.Round(x)),
                (int)y, 1, (int)Math.Ceiling(height)));
        }

        public Rectangle[] WritingSelectionBounds(Rectangle viewport) =>
            FindWritingSelection() is { } range ? UnderlineRanges.ParseRectangles(range.GetBoundingRectangles())
                .Select(bounds => Rectangle.Intersect(bounds, viewport))
                .Where(bounds => bounds.Width > 0 && bounds.Height > 0).ToArray() : [];

        private IUIAutomationTextRange? FindWritingSelection()
        {
            if (!IsEditableControl || element.CurrentIsOffscreen != 0 || IsProtected is not false)
                return null;
            if (element.GetCurrentPattern(UIA_PatternIds.UIA_TextPatternId) is not IUIAutomationTextPattern pattern ||
                pattern.GetSelection() is not { Length: 1 } selection)
                return null;
            IUIAutomationTextRange range = selection.GetElement(0);
            if (pattern.DocumentRange is not { } document || !WithinDocument(range, document) ||
                range.CompareEndpoints(TextPatternRangeEndpoint.TextPatternRangeEndpoint_Start, range,
                    TextPatternRangeEndpoint.TextPatternRangeEndpoint_End) == 0 ||
                range.GetAttributeValue(UIA_TextAttributeIds.UIA_IsReadOnlyAttributeId) is not false)
                return null;
            return range;
        }
    }

    private sealed record Subscription(FieldIdentity Identity, IUIAutomationElement Element, ElementEvents Handler)
    {
        public int Registered { get; set; }
    }

    private sealed class FocusEvents(Action signal) : IUIAutomationFocusChangedEventHandler
    {
        public void HandleFocusChangedEvent(IUIAutomationElement sender) => signal();
    }

    private sealed class ElementEvents(Action<FocusChange> signal) : IUIAutomationEventHandler
    {
        private Action<FocusChange>? notify = signal;
        public void HandleAutomationEvent(IUIAutomationElement sender, int eventId) =>
            Volatile.Read(ref notify)?.Invoke(eventId == UIA_EventIds.UIA_Text_TextSelectionChangedEventId ? FocusChange.Selection : FocusChange.Text);
        public void Stop() => Volatile.Write(ref notify, null);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        internal uint Size;
        internal uint Time;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetTickCount();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(nint window, out int processId);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetAncestor(nint window, uint flags);
}
