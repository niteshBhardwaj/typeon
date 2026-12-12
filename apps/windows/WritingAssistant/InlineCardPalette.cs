using System.Drawing;
using System.Windows.Forms;

namespace WritingAssistant;

internal sealed record InlineCardPalette(Color Surface, Color Ink, Color Muted, Color Border, Color Accent,
    Color OnAccent, Color AccentHover, Color Hover, Color Selected, Color Suggestion, Color Canvas, Color Inset)
{
    private static readonly InlineCardPalette Dark = new(
        Color.FromArgb(25, 39, 41), Color.FromArgb(240, 249, 247), Color.FromArgb(176, 198, 193),
        Color.FromArgb(57, 79, 80), Color.FromArgb(112, 225, 197), Color.FromArgb(6, 53, 47),
        Color.FromArgb(144, 235, 212), Color.FromArgb(36, 62, 61), Color.FromArgb(33, 74, 68), Color.FromArgb(142, 232, 212),
        Color.FromArgb(16, 27, 29), Color.FromArgb(32, 52, 54));
    private static readonly InlineCardPalette Light = new(
        Color.White, Color.FromArgb(24, 45, 43), Color.FromArgb(73, 100, 96), Color.FromArgb(211, 225, 221),
        Color.FromArgb(0, 105, 92), Color.White, Color.FromArgb(0, 84, 72), Color.FromArgb(227, 243, 238),
        Color.FromArgb(206, 237, 228), Color.FromArgb(0, 98, 86), Color.FromArgb(242, 246, 245), Color.FromArgb(234, 244, 241));

    internal static InlineCardPalette For(bool dark) => SystemInformation.HighContrast
        ? new(SystemColors.Window, SystemColors.WindowText, SystemColors.WindowText, SystemColors.WindowText,
            SystemColors.Highlight, SystemColors.HighlightText, SystemColors.Highlight,
            SystemColors.Control, SystemColors.Highlight, SystemColors.WindowText, SystemColors.Window, SystemColors.Window)
        : dark ? Dark : Light;

    internal static Windows.UI.Color ToXamlColor(Color color) => Windows.UI.Color.FromArgb(color.A, color.R, color.G, color.B);
}
