using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Windows.System;

namespace WritingAssistant;

internal static class ChatGptBrowser
{
    private const uint UseProtocolAssociation = 0x1000;
    private const uint IgnoreUnknownAssociation = 0x0400;
    private const uint AssociationExecutable = 2;

    internal static async Task<string?> Open(Uri authorization, nint owner)
    {
        // A fresh profile can resolve HTTPS to the app chooser even when Edge is installed.
        // Use the registered Edge executable in that case without setting a default browser.
        if (string.Equals(Path.GetFileName(ResolveExecutable("https", UseProtocolAssociation)), "OpenWith.exe",
            StringComparison.OrdinalIgnoreCase) && TryOpenEdge(authorization))
            return "Registered Edge used because HTTPS has no default browser";

        var options = new LauncherOptions();
        WinRT.Interop.InitializeWithWindow.Initialize(options, owner);
        return await Launcher.LaunchUriAsync(authorization, options) ? "Windows launcher accepted" : null;
    }

    private static string? ResolveExecutable(string association, uint flags)
    {
        var executable = new StringBuilder(1024);
        uint length = (uint)executable.Capacity;
        return AssocQueryString(flags | IgnoreUnknownAssociation, AssociationExecutable, association, "open",
            executable, ref length) == 0 ? executable.ToString() : null;
    }

    private static bool TryOpenEdge(Uri authorization)
    {
        string? path = ResolveExecutable("MSEdgeHTM", 0);
        if (path is null || !Path.IsPathFullyQualified(path) || !File.Exists(path) ||
            !string.Equals(Path.GetFileName(path), "msedge.exe", StringComparison.OrdinalIgnoreCase)) return false;
        var start = new ProcessStartInfo(path) { UseShellExecute = false };
        start.ArgumentList.Add(authorization.AbsoluteUri);
        try
        {
            using var browser = Process.Start(start);
            return browser is not null;
        }
        catch (Win32Exception) { return false; }
    }

    [DllImport("shlwapi.dll", EntryPoint = "AssocQueryStringW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int AssocQueryString(uint flags, uint query, string association, string verb,
        [Out] StringBuilder output, ref uint length);
}
