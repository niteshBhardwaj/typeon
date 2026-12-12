using System.Drawing;

namespace WritingAssistant;

internal sealed record LauncherPopup(
    Rectangle Anchor,
    bool ShowGetStarted,
    Action<LauncherDestination, nint> Navigate,
    Func<AppearanceMode> GetAppearance,
    Action<AppearanceMode> SelectAppearance,
    Action Closed);

internal enum LauncherDestination { Suggestions, Chat, Proofread, WritingTools, Preferences, Privacy, Connections, GetStarted }
