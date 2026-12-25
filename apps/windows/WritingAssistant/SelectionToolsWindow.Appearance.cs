using System.Drawing;
using System.Drawing.Drawing2D;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using WritingAssistant.Badge;
using WritingAssistant.Engine;
using static WritingAssistant.FloatingSurface;
using Screen = System.Windows.Forms.Screen;

namespace WritingAssistant;

internal sealed partial class SelectionToolsWindow
{
    private int scaleDpi = 96;
    private Rectangle card;
    private readonly Microsoft.UI.Xaml.Shapes.Polyline pointer = new()
    {
        IsHitTestVisible = false, StrokeThickness = 1, StrokeLineJoin = Microsoft.UI.Xaml.Media.PenLineJoin.Round
    };
    private System.Drawing.Point[]? pointerClip;
    private bool layoutPending;
    private int Px(int dip) => (dip * scaleDpi + 48) / 96;

    internal void SetTheme(bool isDark)
    {
        dark = isDark;
        island.SetTheme(dark);
        extras.RequestedTheme = island.Root.RequestedTheme;
        if (replacement is not null) RenderChanges(replacement);
        foreach (var button in new[] { launcher, accept, connect, sendQuestion })
            button.Style = WorkspaceLayout.Style("PagePrimaryButtonStyle");
        HighlightTabs();
    }

    private void HighlightTabs()
    {
        var active = tabButtons[selectedTab];
        var current = WorkspaceLayout.Style("SelectionActiveStyle");
        var idle = WorkspaceLayout.Style("ShellActionStyle");
        foreach (var button in tabButtons.Values.Append(moreButton))
        {
            bool selected = button == moreButton
                ? moreMenu.IsOpen || (!showingFixes && extras.Children.Contains(active))
                : !showingFixes && button == active;
            button.Style = selected ? current : idle;
            button.MinHeight = 33;
            button.Padding = extras.Children.Contains(button) ? new Thickness(11, 8, 11, 8) : new Thickness(9, 5, 9, 5);
            AutomationProperties.SetItemStatus(button, selected ? "Selected" : "");
        }
        foreach (var (tone, button) in toneChoices)
        {
            button.Style = selectedTone == tone ? current : WorkspaceLayout.Style("SelectionChipStyle");
            button.MinHeight = 32;
            button.FontSize = 13;
            AutomationProperties.SetItemStatus(button, selectedTone == tone ? "Selected" : "");
        }
    }

    private void UpdatePresentation()
    {
        HighlightTabs();
        fixes.Visibility = Display(context is not null);
        fixes.IsEnabled = !applying;
        fixes.Style = WorkspaceLayout.Style(showingFixes ? "SelectionActiveStyle" : "ShellActionStyle");
        AutomationProperties.SetItemStatus(fixes, showingFixes ? "Selected" : "");
        tonePanel.Visibility = Display(!showingFixes && selectedAction == SelectionAction.Tone);
        shield.Visibility = Display(previewModel.Text == "On device");
        aiModel.Visibility = Display(!showingFixes && context?.Choices is { Length: > 1 });
        aiModel.IsEnabled = !applying && request is null;
        language.Visibility = Display(!showingFixes && !needsConnection && selectedAction == SelectionAction.Translate);
        sourceLanguage.Visibility = Display(!needsConnection && chooseSource);
        sourceLanguage.IsEnabled = !applying && request is null;
        status.Visibility = Display(status.Text.Length > 0);
        bool result = receivingText || replacement is not null;
        status.Style = WorkspaceLayout.Style(!showingFixes && (positive || result) ? "EyebrowStyle" : "SupportingTextStyle");
        status.FontSize = showingFixes || RewriteAction && result ? 15 : result ? 13 : 14;
        status.CharacterSpacing = 0;
        resultPanel.Visibility = Display(result || status.Text.Length > 0);
        bool asking = IsAsk;
        question.Visibility = disclosure.Visibility = Display(asking);
        if (asking)
            disclosure.Text = needsConnection || context?.UsesChatGpt != true
                ? "Save your question before opening Connections. Sending requires an AI connection."
                : request is not null ? "Editing your question cancels the pending answer."
                : replacement is not null ? "Edit your question to ask again."
                : $"{context.Provider} receives your question and the selected text.\nEnter to send · Shift+Enter for a new line";
        sendQuestion.Visibility = Display(asking && !needsConnection && request is null && replacement is null);
        sendQuestion.IsEnabled = asking && context?.UsesChatGpt == true && request is null && replacement is null &&
            !string.IsNullOrWhiteSpace(question.Text) && !applying;
        bool comparable = tracked.Inlines.Count > 0 && replacement is not null;
        comparison.Visibility = Display(comparable);
        changeSwitch.IsEnabled = !applying;
        bool showChanges = comparable && changeSwitch.IsOn;
        changes.Visibility = Display(showChanges);
        bool choosing = versions.Children.Count > 0 && replacement is not null;
        versionList.Visibility = Display(choosing);
        versionList.IsEnabled = !applying;
        preview.Visibility = Display(!choosing && !showChanges && result);
        summaryRow.Visibility = Display(changeSummary.Text.Length != 0 && replacement is not null);
        retryRewrite.Visibility = Display(RewriteAction && context?.UsesChatGpt == true &&
            !needsConnection && !awaitingManualCheck && request is null && (positive || replacement is not null));
        retryRewrite.IsEnabled = !applying;
        bool sameModel = aiModel.Visibility == Visibility.Visible && context?.Choices is { } options &&
            aiModel.SelectedIndex >= 0 && aiModel.SelectedIndex < options.Length &&
            (options[aiModel.SelectedIndex].Model ?? options[aiModel.SelectedIndex].Label) == previewModel.Text;
        previewModel.Visibility = Display(!sameModel && previewModel.Text.Length > 0);
        AutomationProperties.SetItemStatus(aiModel, sameModel ? $"Model used {previewModel.Text}" : "");
        bool retry = chooseSource && !needsConnection && request is null && replacement is null && !positive;
        retrySource.Visibility = Display(retry);
        retrySource.IsEnabled = !applying && sourceLanguage.SelectedIndex >= 0;
        footer.Visibility = Display(asking || retry || request is not null || replacement is not null || needsConnection);
        bool paste = context?.Source.Snapshot.UsesComposerPaste == true;
        bool canReplace = !IsAsk && !awaitingManualCheck && replacement is not null && context?.Source.CanReplace(replacement) == true;
        pasteNotice.Text = awaitingManualCheck ? "Copy replaces clipboard contents. Check the field before pasting."
            : "Copy and replace may overwrite your clipboard.";
        pasteNotice.Visibility = Display(replacement is not null && (awaitingManualCheck || paste && canReplace));
        connect.Visibility = Display(needsConnection);
        accept.Visibility = Display(canReplace);
        string label = showingFixes ? "Apply fixes" : RewriteAction ? "Replace" : paste ? "Copy and replace" : "Accept";
        if (AutomationProperties.GetName(accept) != label || accept.Content is null)
        {
            accept.Content = showingFixes || RewriteAction ? Caption(label, trailing: "\uE751") : label;
            AutomationProperties.SetName(accept, label);
        }
        AutomationProperties.SetHelpText(accept, paste ? "Paste the changes. This may replace your clipboard." : "");
        bool busy = applying || request is not null;
        accept.IsEnabled = !busy && canReplace;
        AutomationProperties.SetHelpText(preview, !accept.IsEnabled ? "" : RewriteAction ? "Use Replace to apply this version." : showingFixes ? "Use Apply fixes to correct the selection." : paste
            ? "Choose Copy and replace to paste the suggestion over the selection."
            : "Click to apply this suggestion to the selected text.");
        copy.Style = WorkspaceLayout.Style(IsAsk ? "PagePrimaryButtonStyle" : "SelectionCopyStyle");
        copy.MinWidth = 68;
        copy.Visibility = Display(replacement is not null);
        copy.IsEnabled = !busy;
        cancel.Visibility = Display(request is not null);
        actions.IsHitTestVisible = !applying;
    }

    // Only the arrow and card participate in hit testing. The editor stays
    // interactive through the gap, even for a selection spanning many lines.
    internal void RefreshPlacement()
    {
        if (!IsDisposed && Visible) LayoutCard();
    }

    private void LayoutCard()
    {
        if (anchor is not { } selection || IsDisposed)
            return;
        // Moving or resizing the XAML island can dismiss its open ComboBox.
        // Coalesce anchor refreshes until the user finishes browsing.
        if (expanded && Visible && (language.Browsing || sourceLanguage.Browsing))
        {
            layoutPending = true;
            return;
        }
        if (expanded && Visible && moreMenu.IsOpen)
        {
            // A streaming result may finish while the user is browsing More.
            // Publish its actions but keep the flyout anchor stationary.
            UpdatePresentation();
            layoutPending = true;
            return;
        }
        layoutPending = false;
        var display = Screen.FromRectangle(selection.FirstLine);
        scaleDpi = DisplayDpi(display, selection.Field.Window.Handle);
        Rectangle work = display.WorkingArea;
        var arrow = FloatingPlacement.SelectionArrow(work, selection.FirstLine, Px(28), Px(6));
        double scale = scaleDpi / 96d;
        Rectangle frame = arrow;
        card = Rectangle.Empty;
        pointerClip = null;
        pointer.Visibility = Visibility.Collapsed;
        launcher.Visibility = Display(!expanded);
        surface.Visibility = Display(expanded);
        if (expanded)
        {
            UpdatePresentation();
            int width = Math.Min(work.Width, Px(512));
            double contentWidth = Math.Max(1, width / scale - 12);
            MeasurePreview(contentWidth);
            body.Measure(new Windows.Foundation.Size(contentWidth, double.PositiveInfinity));
            int height = Math.Min(work.Height, Math.Min(Px(550), (int)Math.Ceiling((body.DesiredSize.Height + 6) * scale)));
            var bounds = FloatingPlacement.StableSelectionPanel(work, selection.Bounds, arrow,
                selection.Bounds.Left + (selection.Bounds.Width - width) / 2, new Size(width, height), Px(10));
            // Point at the visible portion of the selection. When space is
            // tight, omit the tip rather than covering the selected text.
            bool below = bounds.Top >= selection.Bounds.Bottom + Px(7);
            bool above = bounds.Bottom <= selection.Bounds.Top - Px(7);
            int depth = below || above ? Px(7) : 0;
            frame = Rectangle.FromLTRB(bounds.Left, bounds.Top - (below ? depth : 0),
                bounds.Right, bounds.Bottom + (above ? depth : 0));
            if (depth > 0 && bounds.Width > 2 * Px(26))
            {
                int x = Math.Clamp(selection.Bounds.Left + selection.Bounds.Width / 2 - bounds.Left,
                    Px(26), bounds.Width - Px(26));
                int y = below ? depth + 1 : bounds.Height - 1;
                int tip = below ? 1 : frame.Height - 1;
                pointer.Points = new Microsoft.UI.Xaml.Media.PointCollection
                {
                    new((x - Px(8)) / scale, y / scale), new(x / scale, tip / scale), new((x + Px(8)) / scale, y / scale)
                };
                pointer.Fill = surface.Background;
                pointer.Stroke = surface.BorderBrush;
                pointer.Width = frame.Width / scale;
                pointer.Height = frame.Height / scale;
                pointer.Visibility = Visibility.Visible;
                pointerClip = [new(x - Px(10), y), new(x, below ? -1 : frame.Height + 1), new(x + Px(10), y)];
            }
            card = Relative(bounds, frame.Location);
            Position(surface, card);
        }
        var icon = Relative(arrow, frame.Location);
        Position(launcher, icon);
        Bounds = frame;
        SetShape(icon);

        void Position(FrameworkElement control, Rectangle rect)
        {
            Canvas.SetLeft(control, rect.Left / scale);
            Canvas.SetTop(control, rect.Top / scale);
            control.Width = rect.Width / scale;
            control.Height = rect.Height / scale;
        }
    }

    private static Rectangle Relative(Rectangle bounds, Point origin) =>
        new(bounds.X - origin.X, bounds.Y - origin.Y, bounds.Width, bounds.Height);

    private void SetShape(Rectangle arrow)
    {
        using var shape = new GraphicsPath(FillMode.Winding);
        if (card.IsEmpty) shape.AddEllipse(arrow);
        if (!card.IsEmpty)
        {
            using var body = Rounded(card, Px(13));
            shape.AddPath(body, connect: false);
        }
        var previous = Region;
        var region = new Region(shape);
        if (pointerClip is not null)
        {
            using var tip = new GraphicsPath();
            tip.AddPolygon(pointerClip);
            region.Union(tip);
        }
        Region = region;
        previous?.Dispose();
    }

    private static GraphicsPath Rounded(Rectangle bounds, int radius)
    {
        var path = new GraphicsPath();
        int diameter = Math.Max(1, Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height)));
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }
}
