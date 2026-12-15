using System.Runtime.InteropServices;
using Windows.ApplicationModel.DataTransfer;

namespace WritingAssistant;

internal static class WritingClipboard
{
    // Explicit Copy only. Composer paste has its own selection and clipboard ownership checks.
    public static bool TryCopy(string text, bool privateContent = false)
    {
        // Empty deletions and embedded NULs cannot be represented as a pasteable text change.
        if (string.IsNullOrEmpty(text) || text.Contains('\0')) return false;
        try
        {
            var data = new DataPackage();
            data.SetText(text);
            var options = new ClipboardContentOptions();
            if (privateContent)
            {
                options.IsAllowedInHistory = false;
                options.IsRoamable = false;
            }
            if (!Clipboard.SetContentWithOptions(data, options)) return false;
            Clipboard.Flush();
            return true;
        }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException or
            InvalidOperationException or ArgumentException or IOException)
        {
            return false;
        }
    }
}
