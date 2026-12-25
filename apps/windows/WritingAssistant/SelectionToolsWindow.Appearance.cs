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
        fixes.Visibility = Display(localFixes is not null);
        fixes.IsEnabled = !applying;
        fixes.Style = WorkspaceLayout.Style(showingFixes ? "SelectionActiveStyle" : "ShellActionStyle");
        AutomationProperties.SetItemStatus(fixes, showingFixes ? "Selected" : "");
        tonePanel.Visibility = Display(!showingFixes && selectedAction == SelectionAction.Tone);
        aiModel.Visibility = Display(context?.Choices is { Length: > 1 });
        aiModel.IsEnabled = !applying && request is null;
        language.Visibility = Display(!showingFixes && !needsConnection && selectedAction == SelectionAction.Translate);
        sourceLanguage.Visibility = Display(!needsConnection && chooseSource);
        sourceLanguage.IsEnabled = !applying && request is null;
        status.Visibility = Display(status.Text.Length > 0);
        bool result = receivingText || replacement is not null;
        status.Style = WorkspaceLayout.Style(positive || result ? "EyebrowStyle" : "SupportingTextStyle");
        status.FontSize = result ? 13 : 14;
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
        bool showChanges = tracked.Inlines.Count > 0;
        changes.Visibility = Display(showChanges);
        preview.Visibility = Display(!showChanges && (receivingText || replacement is not null));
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
        accept.Content = showingFixes ? (paste ? "Copy and replace all" : "Fix all") :
            paste ? "Copy and replace" : "Accept";
        AutomationProperties.SetName(accept, (string)accept.Content);
        bool busy = applying || request is not null;
        accept.IsEnabled = !busy && canReplace;
        AutomationProperties.SetHelpText(preview, !accept.IsEnabled ? "" : paste
            ? "Choose Copy and replace to paste the suggestion over the selection."
            : "Click to apply this suggestion to the selected text.");
        copy.Style = WorkspaceLayout.Style(IsAsk ? "PagePrimaryButtonStyle" : "SelectionChipStyle");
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
        layoutPending = false;
        var display = Screen.FromRectangle(selection.FirstLine);
        scaleDpi = DisplayDpi(display, selection.Field.Window.Handle);
        Rectangle work = display.WorkingArea;
        var arrow = FloatingPlacement.SelectionArrow(work, selection.FirstLine, Px(28), Px(6));
        double scale = scaleDpi / 96d;
        Rectangle frame = arrow;
        card = Rectangle.Empty;
        surface.Visibility = Display(expanded);
        if (expanded)
        {
            UpdatePresentation();
            int width = Math.Min(work.Width, Px(536));
            body.Measure(new Windows.Foundation.Size(Math.Max(1, width / scale - 12), double.PositiveInfinity));
            int height = Math.Min(work.Height, Math.Min(Px(550), (int)Math.Ceiling((body.DesiredSize.Height + 6) * scale)));
            var bounds = FloatingPlacement.StableSelectionPanel(work, selection.Bounds, arrow,
                selection.FirstLine.Left, new Size(width, height), Px(8));
            frame = Rectangle.Union(arrow, bounds);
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
        shape.AddEllipse(arrow);
        if (!card.IsEmpty)
        {
            using var body = Rounded(card, Px(13));
            shape.AddPath(body, connect: false);
        }
        var previous = Region;
        Region = new Region(shape);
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
