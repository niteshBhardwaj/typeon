using System.Drawing;
using System.Windows.Forms;

namespace WritingAssistant;

internal sealed record InlineCardPalette(Color Surface, Color Ink, Color Muted, Color Border, Color Accent,
    Color OnAccent, Color AccentHover, Color Hover, Color Selected, Color Suggestion, Color Canvas, Color Inset)
{
    private static readonly InlineCardPalette Dark = new(
        Color.FromArgb(30, 38, 51), Color.FromArgb(241, 245, 252), Color.FromArgb(170, 183, 204),
        Color.FromArgb(65, 75, 95), Color.FromArgb(154, 185, 255), Color.FromArgb(20, 35, 67),
        Color.FromArgb(178, 202, 255), Color.FromArgb(41, 51, 69), Color.FromArgb(49, 65, 94), Color.FromArgb(181, 205, 255),
        Color.FromArgb(21, 26, 36), Color.FromArgb(38, 47, 64));
    private static readonly InlineCardPalette Light = new(
        Color.White, Color.FromArgb(28, 34, 44), Color.FromArgb(74, 86, 105), Color.FromArgb(220, 226, 235),
        Color.FromArgb(12, 92, 231), Color.White, Color.FromArgb(10, 70, 186), Color.FromArgb(234, 240, 251),
        Color.FromArgb(230, 240, 255), Color.FromArgb(12, 77, 196), Color.FromArgb(242, 245, 250), Color.FromArgb(244, 247, 252));

    internal static InlineCardPalette For(bool dark) => SystemInformation.HighContrast
        ? new(SystemColors.Window, SystemColors.WindowText, SystemColors.WindowText, SystemColors.WindowText,
            SystemColors.Highlight, SystemColors.HighlightText, SystemColors.Highlight,
            SystemColors.Control, SystemColors.Highlight, SystemColors.WindowText, SystemColors.Window, SystemColors.Window)
        : dark ? Dark : Light;

    internal static Windows.UI.Color ToXamlColor(Color color) => Windows.UI.Color.FromArgb(color.A, color.R, color.G, color.B);
}
