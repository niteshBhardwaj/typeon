using System.Drawing;
using System.Windows.Forms;
using WritingAssistant.Engine;

namespace WritingAssistant;

internal sealed partial class ReviewWindow
{
    private FlowLayoutPanel suggestionActions = null!;
    private readonly Label popupOriginalLabel = CreateLabel("PopupOriginalLabel", "Original");
    private readonly Label popupOriginal = CreateLabel("PopupOriginal");
    private readonly Label popupReplacementLabel = CreateLabel("PopupReplacementLabel", "Suggested wording");
    private Rectangle? launcherDock;
    private bool launcherLayout;
    private bool revealingLauncher;

    private bool UsesSuggestionList => document is not null || launcherDock is not null;

    private void ConfigureLauncherActions()
    {
        bool docked = launcherDock is not null;
        if (launcherLayout == docked)
            return;
        launcherLayout = docked;
        fitted = default;
        (docked ? popupSuggestions.Controls : Controls).Add(ReviewSurface);
        ConfigureSuggestionLayout(docked);
        if (!docked)
        {
            foreach (Button button in new[] { Primary, AcceptAll, Dismiss, MoreActions, ExplainFix })
            {
                var region = button.Region;
                button.Region = null;
                region?.Dispose();
            }
            Preview.Padding = Padding.Empty;
        }

        popupOriginalLabel.Visible = popupOriginal.Visible = popupReplacementLabel.Visible = docked;
        DocumentOccurrences.AccessibleName = docked ? "Writing suggestions" : "Document suggestions";
        DocumentOccurrences.DrawMode = docked ? DrawMode.OwnerDrawFixed : DrawMode.Normal;
        DocumentOccurrences.HorizontalScrollbar = !docked;
        DocumentOccurrences.HorizontalExtent = 0;
        ApplyPalette();
    }

    private void DrawLauncherSuggestion(object? sender, DrawItemEventArgs args)
    {
        if (args.Index < 0 || args.Index >= DocumentOccurrences.Items.Count)
            return;
        bool selected = (args.State & DrawItemState.Selected) != 0;
        var colors = InlineCardPalette.For(reviewDark);
        var visible = visibleDocumentSuggestions;
        if (args.Index >= visible.Length)
            return;
        var item = visible[args.Index];
        bool contrast = SystemInformation.HighContrast;
        if (args.Bounds.Width <= 0 || args.Bounds.Height <= 0)
            return;
        // Compose each row offscreen so the original and replacement reach
        // the display together, including when the selection changes.
        using var buffer = BufferedGraphicsManager.Current.Allocate(args.Graphics, args.Bounds);
        var graphics = buffer.Graphics;
        Color background = selected ? colors.Selected : colors.Surface;
        Color ink = selected && contrast ? SystemColors.HighlightText : colors.Ink;
        using (var brush = new SolidBrush(background))
            graphics.FillRectangle(brush, args.Bounds);
        int inset = SuggestionPixels(12);
        if (selected && !contrast)
        {
            using var accent = new SolidBrush(colors.Accent);
            graphics.FillRectangle(accent, args.Bounds.Left, args.Bounds.Top, SuggestionPixels(3), args.Bounds.Height);
        }
        using (var stroke = new Pen(colors.Border))
            graphics.DrawLine(stroke, args.Bounds.Left, args.Bounds.Bottom - 1, args.Bounds.Right, args.Bounds.Bottom - 1);
        var line = new Rectangle(args.Bounds.Left + inset, args.Bounds.Top + SuggestionPixels(6),
            Math.Max(1, args.Bounds.Width - 2 * inset), SuggestionPixels(16));
        const TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
            TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding |
            TextFormatFlags.PreserveGraphicsTranslateTransform;
        var meta = SuggestionLocation(item, showLine: false);
        string category = SuggestionCategoryLabel(SuggestionCategory(item));
        TextRenderer.DrawText(graphics, meta.Length == 0 ? category : $"{meta} · {category}",
            suggestionSmallFont, line, selected && contrast ? ink : colors.Muted, flags);
        line.Y += SuggestionPixels(17);
        line.Height = SuggestionPixels(17);
        if (selected && !contrast)
        {
            int originalWidth = Math.Min(line.Width / 2,
                TextRenderer.MeasureText(graphics, item.Original, suggestionStrikeFont).Width + SuggestionPixels(3));
            var original = new Rectangle(line.X, line.Y, originalWidth, line.Height);
            TextRenderer.DrawText(graphics, item.Original, suggestionStrikeFont, original, SuggestionRemovedInk, flags);
            line.X += originalWidth + SuggestionPixels(5);
            line.Width = Math.Max(1, line.Width - originalWidth - SuggestionPixels(5));
            int arrowWidth = Math.Min(line.Width, SuggestionPixels(17));
            TextRenderer.DrawText(graphics, "→", DocumentOccurrences.Font,
                new Rectangle(line.X, line.Y, arrowWidth, line.Height), colors.Muted, flags);
            line.X += arrowWidth;
            line.Width = Math.Max(1, line.Width - arrowWidth);
            TextRenderer.DrawText(graphics, item.Replacements[0], suggestionStrongFont, line, SuggestionAddedInk, flags);
        }
        else
            TextRenderer.DrawText(graphics, $"{item.Original} → {item.Replacements[0]}",
                DocumentOccurrences.Font, line, ink, flags);
        buffer.Render();
        args.DrawFocusRectangle();
    }

    private void RemoveLauncherSuggestion(Suggestion suggestion)
    {
        int index = DocumentOccurrences.SelectedIndex;
        suggestions = suggestions.Where(item => item.OccurrenceId != suggestion.OccurrenceId).ToArray();
        RefreshDocumentSuggestions(null, Math.Max(0, index));
        if (visibleDocumentSuggestions.Length == 0)
            MoreActions.Focus();
        else
            DocumentOccurrences.Focus();
        ReviewStatus.Text = "Suggestion dismissed.";
    }

    private void SetLauncherEntrance(double progress)
    {
        int startWidth = Math.Clamp(launcherDock?.Width ?? Width, 1, Width);
        int width = startWidth + (int)Math.Round((Width - startWidth) * progress);
        int offset = Width - width;
        popupSurface.Left = offset;
        ReplaceLauncherRegion(new Region(new Rectangle(offset, 0, width, Height)));
    }

    private void ReplaceLauncherRegion(Region? next)
    {
        var previous = Region;
        Region = next;
        previous?.Dispose();
    }
}
