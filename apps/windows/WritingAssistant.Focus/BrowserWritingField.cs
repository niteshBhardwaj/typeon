using System.Runtime.InteropServices;
using Interop.UIAutomationClient;
using TypeOn.Preferences;

namespace WritingAssistant.Focus;

internal static class BrowserWritingField
{
    private const int ChildIdSelf = 0;
    private const int Embeds = 0x1009; // Firefox MSAA navigation relation for the active tab document.
    private const int DocumentRole = 0x0f; // ROLE_SYSTEM_DOCUMENT
    private const int NoInterface = unchecked((int)0x80004002);
    private const ushort ElementNode = 1;
    private const int Editable = 0x8, Defunct = 0x4, Stale = 0x4000;

    internal static bool IsMultiline(ReadOnlySpan<char> properties)
    {
        bool multiline = false;
        int start = 0;
        for (int index = 0; index <= properties.Length; index++)
        {
            if (index < properties.Length && properties[index] == '\\')
            {
                if (++index == properties.Length)
                    return false;
                continue;
            }
            if (index < properties.Length && properties[index] != ';')
                continue;

            var property = properties[start..index];
            if (property.SequenceEqual("readonly=true") ||
                (property.StartsWith("autocomplete=", StringComparison.Ordinal) &&
                 property.Contains("one-time-code", StringComparison.OrdinalIgnoreCase)))
                return false;
            if (property.StartsWith("multiline=", StringComparison.Ordinal))
            {
                if (multiline || !property.SequenceEqual("multiline=true"))
                    return false;
                multiline = true;
            }
            start = index + 1;
        }
        return multiline;
    }

    internal static bool IsFirefoxMultiline(nint window, int[]? runtimeId)
    {
        const int multiline = 0x200, singleLine = 0x2000;
        return TryGetFirefoxFocus(window, runtimeId, out _, out _) is { } field &&
            field.GetStates(out int states) == 0 &&
            (states & (Editable | multiline | singleLine | Defunct | Stale)) == (Editable | multiline);
    }

    // Windows substitutes a three-integer prefix for Chromium's UiaAppendRuntimeId.
    // Chromium appends renderer process, frame routing, and DOM node IDs.
    // A zero process/routing pair is the provider's fallback without a frame.
    internal static (int Renderer, int Routing)? ChromiumFrameId(int[]? runtimeId) =>
        runtimeId is [42, not 0, _, > 0, > 0, > 0] ? (runtimeId[3], runtimeId[4]) : null;

    internal static string[]? GetFirefoxDocumentHosts(nint window, int[]? runtimeId)
    {
        if (TryGetFirefoxFocus(window, runtimeId, out var root, out var focused) is null ||
            root?.accNavigate(Embeds, ChildIdSelf) is not IAccessible document ||
            QueryFirefoxInterface(document, out IAccessible2? tab) != 0 || tab is null ||
            tab.GetUniqueId(out int tabId) != 0 || tabId >= 0)
            return null;

        var hosts = new List<string>();
        for (int depth = 0; focused is { } element && depth < 48; depth++)
        {
            if (QueryFirefoxInterface(element, out IAccessible2? node) != 0 || node is null ||
                node.GetUniqueId(out int id) != 0 || id >= 0)
                return null;
            if (id == tabId)
            {
                if (FirefoxDocumentHost(document, tab) is not { } tabHost)
                    return null;
                hosts.Add(tabHost);
                return [.. hosts];
            }

            focused = element.accParent as IAccessible;
            if (focused is null)
                return null;
            int status = QueryFirefoxInterface(element, out ISimpleDOMNode? dom);
            if (status == 0 && dom is not null &&
                dom.GetNodeInfo(out _, out _, out _, out _, out _, out ushort type) == 0 && type == ElementNode)
                continue;

            // Firefox withholds ISimpleDOMNode on documents. Also require the browser's frame element
            // to identify this object as its document child before asking for its URL.
            if (status != NoInterface || !IsFirefoxFrameOwner(focused, id) ||
                FirefoxDocumentHost(element, node) is not { } frameHost)
                return null;
            hosts.Add(frameHost);
        }
        return null;
    }

    private static bool IsFirefoxFrameOwner(IAccessible frame, int documentId) =>
        QueryFirefoxInterface(frame, out ISimpleDOMNode? dom) == 0 && dom is not null &&
        dom.GetNodeInfo(out string? tag, out _, out _, out _, out _, out ushort type) == 0 &&
        type == ElementNode && tag is "iframe" or "frame" &&
        frame.accChildCount == 1 && frame.accChild[1] is IAccessible child &&
        QueryFirefoxInterface(child, out IAccessible2? node) == 0 && node is not null &&
        node.GetUniqueId(out int childId) == 0 && childId == documentId;

    private static string? FirefoxDocumentHost(IAccessible document, IAccessible2 node) =>
        document.accRole[ChildIdSelf] is DocumentRole &&
        node.GetStates(out int states) == 0 && (states & (Editable | Defunct | Stale)) == 0
            ? DomainExclusions.DocumentHost(document.accValue[ChildIdSelf]) : null;

    private static IAccessible2? TryGetFirefoxFocus(nint window, int[]? runtimeId, out IAccessible? root, out IAccessible? focused)
    {
        root = null;
        focused = null;
        // Firefox puts its MSAA child ID in the last UIA runtime ID component.
        // Match the two providers before trusting the IA2 state of the focused control.
        if (runtimeId is not { Length: > 2 } || runtimeId[^1] >= 0)
            return null;

        Guid accessibleId = typeof(IAccessible).GUID;
        const uint clientObject = unchecked((uint)-4); // OBJID_CLIENT

        if (AccessibleObjectFromWindow(window, clientObject, in accessibleId, out root) != 0 ||
            root?.accFocus is not IAccessible control ||
            QueryFirefoxInterface(control, out IAccessible2? field) != 0 || field is null ||
            field.GetUniqueId(out int id) != 0 || id != runtimeId[^1])
            return null;
        focused = control;
        return field;
    }

    internal static System.Drawing.Rectangle? AccessibleCaret(HostWindow host, System.Drawing.Rectangle viewport)
    {
        const uint caretObject = unchecked((uint)-8); // OBJID_CARET
        Guid id = typeof(IAccessible).GUID;
        var focus = NativeEditHost.FocusedChild(host);
        // Chromium publishes its caret on the top-level widget even when the
        // renderer child owns keyboard focus. Native editors use the child.
        if (focus == 0) return null;
        return Locate(host.Handle) ?? (focus != host.Handle ? Locate(focus) : null);

        System.Drawing.Rectangle? Locate(nint window)
        {
            if (AccessibleObjectFromWindow(window, caretObject, in id, out var caret) != 0 ||
                caret is null) return null;
            caret.accLocation(out int x, out int y, out int width, out int height, ChildIdSelf);
            if (width is < 0 or > 8 || height <= 0 || height > viewport.Height ||
                !viewport.Contains(x, y + height / 2)) return null;
            return new(x, y, Math.Max(1, width), height);
        }
    }

    private static int QueryFirefoxInterface<T>(IAccessible element, out T? accessible) where T : class
    {
        accessible = null;
        if (element is not IAccessibleServiceProvider provider)
            return NoInterface;

        Guid serviceId = typeof(IAccessible).GUID;
        Guid interfaceId = typeof(T).GUID;
        int status = provider.QueryService(in serviceId, in interfaceId, out var result);
        accessible = status == 0 ? result as T : null;
        return status;
    }

    [DllImport("oleacc.dll", ExactSpelling = true)]
    private static extern int AccessibleObjectFromWindow(nint window, uint objectId, in Guid interfaceId,
        [MarshalAs(UnmanagedType.Interface)] out IAccessible? accessible);

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAccessibleServiceProvider
    {
        [PreserveSig]
        int QueryService(in Guid service, in Guid interfaceId, [MarshalAs(UnmanagedType.Interface)] out object? accessible);
    }

    [ComImport, Guid("1814CEEB-49E2-407F-AF99-FA755A7D2607"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleDOMNode
    {
        [PreserveSig]
        int GetNodeInfo([MarshalAs(UnmanagedType.BStr)] out string? name, out short namespaceId,
            [MarshalAs(UnmanagedType.BStr)] out string? value, out uint childCount, out uint uniqueId, out ushort nodeType);
    }

    [ComImport, Guid("E89F726E-C4F4-4C19-BB19-B647D7FA8478"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IAccessible2
    {
        // The IA2 vtable extends IDispatch with 21 IAccessible methods and 7 IA2 methods before get_states.
        void _VtblGap1_28();

        [PreserveSig]
        int GetStates(out int states);

        void _VtblGap2_5();

        [PreserveSig]
        int GetUniqueId(out int id);
    }
}
