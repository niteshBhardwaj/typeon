using System.Drawing;

namespace WritingAssistant;

internal sealed record LauncherPopup(
    Rectangle Anchor,
    Action<LauncherDestination, Microsoft.UI.Xaml.Controls.Grid> Navigate,
    Func<AppearanceMode> GetAppearance,
    Action<AppearanceMode> SelectAppearance,
    Func<string[]> GetSettingsTitles,
    Action<int> SelectSettings,
    Action Closed,
    bool WritingDesk);

internal enum LauncherDestination { Suggestions, Chat, Proofread, WritingTools, Preferences, Privacy, Connections, GetStarted }
