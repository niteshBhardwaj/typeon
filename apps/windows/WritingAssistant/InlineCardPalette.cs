using System.Drawing;

namespace WritingAssistant;

internal sealed record InlineCardPalette(Color Surface, Color Ink, Color Muted, Color Border, Color Accent,
    Color OnAccent, Color AccentHover, Color Hover, Color Selected, Color Suggestion, Color Canvas, Color Inset)
{
    private static readonly InlineCardPalette Dark = new(
        Color.FromArgb(27, 33, 43), Color.FromArgb(238, 243, 249), Color.FromArgb(181, 195, 210),
        Color.FromArgb(51, 61, 73), Color.FromArgb(115, 226, 193), Color.FromArgb(6, 53, 47),
        Color.FromArgb(144, 235, 212), Color.FromArgb(36, 62, 61), Color.FromArgb(33, 74, 68), Color.FromArgb(142, 232, 212),
        Color.FromArgb(17, 21, 29), Color.FromArgb(23, 57, 53));
    private static readonly InlineCardPalette Light = new(
        Color.White, Color.FromArgb(27, 35, 48), Color.FromArgb(79, 96, 111), Color.FromArgb(221, 227, 232),
        Color.FromArgb(0, 104, 87), Color.White, Color.FromArgb(0, 84, 72), Color.FromArgb(227, 243, 238),
        Color.FromArgb(206, 237, 228), Color.FromArgb(0, 98, 86), Color.FromArgb(245, 247, 249), Color.FromArgb(227, 245, 239));

    internal static InlineCardPalette For(bool dark) => WorkspaceLayout.HighContrast
        ? new(SystemColors.Window, SystemColors.WindowText, SystemColors.WindowText, SystemColors.WindowText,
            SystemColors.Highlight, SystemColors.HighlightText, SystemColors.Highlight,
            SystemColors.Control, SystemColors.Highlight, SystemColors.WindowText, SystemColors.Window, SystemColors.Window)
        : dark ? Dark : Light;

    internal static Windows.UI.Color WritingSurface => Windows.UI.Color.FromArgb(255, 46, 52, 74);
    internal static Windows.UI.Color ToXamlColor(Color color) => Windows.UI.Color.FromArgb(color.A, color.R, color.G, color.B);
}
