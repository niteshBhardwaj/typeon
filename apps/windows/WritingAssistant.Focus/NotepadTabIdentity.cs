using System.Runtime.InteropServices;
using Interop.UIAutomationClient;

namespace WritingAssistant.Focus;

internal static class NotepadTabIdentity
{
    // Blank tabs can share the same title. Bind a short-lived edit to the
    // selected tab's runtime ID, never its label or a file name.
    internal static string? ActiveTab(IUIAutomation2 automation, HostWindow window)
    {
        var root = automation.ElementFromHandle(window.Handle);
        var tabs = root.FindAll(TreeScope.TreeScope_Descendants, automation.CreatePropertyCondition(
            UIA_PropertyIds.UIA_ControlTypePropertyId, UIA_ControlTypeIds.UIA_TabItemControlTypeId));
        string? id = null;
        for (int i = 0; i < tabs.Length; i++)
        {
            var tab = tabs.GetElement(i);
            if (tab.CurrentProcessId != window.ProcessId ||
                tab.GetCurrentPattern(UIA_PatternIds.UIA_SelectionItemPatternId) is not IUIAutomationSelectionItemPattern { CurrentIsSelected: not 0 })
                continue;
            if (id is not null || tab.GetRuntimeId() is not { Length: > 0 } runtimeId) return null;
            id = string.Join(".", runtimeId);
        }
        return id;
    }

    internal static string? Read(IUIAutomation2 automation, HostWindow window)
    {
        try
        {
            var root = automation.ElementFromHandle(window.Handle);
            var tabCondition = automation.CreatePropertyCondition(UIA_PropertyIds.UIA_ControlTypePropertyId,
                UIA_ControlTypeIds.UIA_TabItemControlTypeId);
            var tabs = root.FindAll(TreeScope.TreeScope_Descendants, tabCondition);
            IUIAutomationElement? selected = null;
            for (int i = 0; i < tabs.Length; i++)
            {
                var tab = tabs.GetElement(i);
                if (tab.CurrentProcessId != window.ProcessId ||
                    tab.GetCurrentPattern(UIA_PatternIds.UIA_SelectionItemPatternId) is not IUIAutomationSelectionItemPattern { CurrentIsSelected: not 0 })
                    continue;
                if (selected is not null)
                    return null;
                selected = tab;
            }

            var text = automation.CreatePropertyCondition(UIA_PropertyIds.UIA_ControlTypePropertyId, UIA_ControlTypeIds.UIA_TextControlTypeId);
            if (selected?.FindFirst(TreeScope.TreeScope_Children, text)?.CurrentName is not { Length: > 0 } filename ||
                filename.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return null;

            foreach (string possiblePath in new[] { selected.CurrentHelpText, selected.CurrentName })
            {
                if (!string.IsNullOrWhiteSpace(possiblePath) && Path.IsPathFullyQualified(possiblePath) &&
                    string.Equals(Path.GetFileName(possiblePath), filename, StringComparison.OrdinalIgnoreCase))
                    return $"path|{Path.GetFullPath(possiblePath).ToUpperInvariant()}";
            }

            if (!Path.HasExtension(filename))
                return null;
            var sameName = automation.CreateAndCondition(text, automation.CreatePropertyCondition(
                UIA_PropertyIds.UIA_NamePropertyId, filename));
            for (int i = 0; i < tabs.Length; i++)
            {
                var tab = tabs.GetElement(i);
                if (automation.CompareElements(tab, selected) == 0 && tab.FindFirst(TreeScope.TreeScope_Children, sameName) is not null)
                    return null;
            }

            // Some Notepad versions expose only the filename. History also requires an exact draft fingerprint.
            return $"name|{filename.ToUpperInvariant()}";
        }
        catch (Exception error) when (error is COMException or ArgumentException or IOException)
        {
            return null;
        }
    }
}
