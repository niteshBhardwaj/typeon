using System.Drawing;
using System.Drawing.Drawing2D;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using WritingAssistant.Engine;
using static WritingAssistant.FloatingSurface;
using Screen = System.Windows.Forms.Screen;

namespace WritingAssistant;

internal sealed partial class SelectionToolsWindow
{
    private int scaleDpi = 96;
    private Rectangle card;
    private int Px(int dip) => (dip * scaleDpi + 48) / 96;

    internal void SetTheme(bool isDark)
    {
        dark = isDark;
        island.SetTheme(dark);
        foreach (var button in new[] { launcher, accept, connect })
            button.Style = WorkspaceLayout.Style("PagePrimaryButtonStyle");
        HighlightTabs();
    }

    private void HighlightTabs()
    {
        var active = more || extras.Children.Contains(tabButtons[selectedTab]) ? moreButton : tabButtons[selectedTab];
        var current = WorkspaceLayout.Style("ShellCurrentStyle");
        var idle = WorkspaceLayout.Style("ShellActionStyle");
        foreach (var button in tabButtons.Values.Append(moreButton))
        {
            bool selected = button == active || (more && button == tabButtons[selectedTab]);
            button.Style = selected ? current : idle;
            button.MinHeight = 35;
            AutomationProperties.SetItemStatus(button, selected ? "Selected" : "");
        }
        foreach (var (tone, button) in toneChoices)
        {
            button.Style = selectedTone == tone ? WorkspaceLayout.Style("PagePrimaryButtonStyle") : null;
            AutomationProperties.SetItemStatus(button, selectedTone == tone ? "Selected" : "");
        }
    }

    private void UpdatePresentation()
    {
        HighlightTabs();
        extras.Visibility = Display(more);
        tonePanel.Visibility = Display(!more && selectedAction == SelectionAction.Tone);
        language.Visibility = Display(!more && !needsConnection && selectedAction == SelectionAction.Translate);
        status.Visibility = Display(!more && status.Text.Length > 0);
        status.Style = WorkspaceLayout.Style(positive ? "EyebrowStyle" : "SupportingTextStyle");
        preview.Visibility = Display(!more && (receivingText || replacement is not null));
        previewModel.Visibility = Display(!more && previewModel.Text.Length > 0);
        footer.Visibility = Display(!more && (request is not null || replacement is not null || needsConnection));
        bool paste = context?.Source.Snapshot.UsesComposerPaste == true;
        bool canReplace = replacement is not null && context?.Source.CanReplace(replacement) == true;
        connect.Visibility = Display(needsConnection);
        accept.Visibility = Display(canReplace);
        accept.Content = paste ? "Copy and replace" : "Accept";
        AutomationProperties.SetName(accept, (string)accept.Content);
        bool busy = applying || request is not null;
        accept.IsEnabled = !busy && canReplace;
        AutomationProperties.SetHelpText(preview, !accept.IsEnabled ? "" : paste
            ? "Choose Copy and replace to paste the suggestion over the selection."
            : "Click to apply this suggestion to the selected text.");
        copy.Visibility = Display(replacement is not null);
        copy.IsEnabled = !busy;
        cancel.Visibility = Display(request is not null);
        actions.IsHitTestVisible = !applying;
    }

    // Only the arrow and card participate in hit testing. The editor stays
    // interactive through the gap, even for a selection spanning many lines.
    private void LayoutCard()
    {
        if (anchor is not { } selection || IsDisposed)
            return;
        scaleDpi = (int)Math.Max(96, GetDpiForWindow(selection.Field.Window.Handle));
        Rectangle work = Screen.FromRectangle(selection.FirstLine).WorkingArea;
        int gap = Px(8), arrowGap = Px(6), arrowSize = Px(28);
        var arrow = new Rectangle(selection.FirstLine.Left - arrowSize - arrowGap,
            selection.FirstLine.Top + (selection.FirstLine.Height - arrowSize) / 2, arrowSize, arrowSize);
        if (arrow.Left < work.Left)
        {
            arrow.X = selection.FirstLine.Left;
            arrow.Y = selection.FirstLine.Top - arrowSize - arrowGap;
            if (arrow.Top < work.Top)
                arrow.Y = selection.FirstLine.Bottom + arrowGap;
        }
        arrow.X = Math.Clamp(arrow.X, work.Left, Math.Max(work.Left, work.Right - arrow.Width));
        arrow.Y = Math.Clamp(arrow.Y, work.Top, Math.Max(work.Top, work.Bottom - arrow.Height));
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
            int left = Math.Clamp(selection.FirstLine.Left, work.Left, work.Right - width);
            int down = selection.Bounds.Bottom + gap;
            int up = selection.Bounds.Top - gap - height;
            bool below = down + height <= work.Bottom || up < work.Top &&
                work.Bottom - selection.Bounds.Bottom >= selection.Bounds.Top - work.Top;
            int top = Math.Clamp(below ? down : up, work.Top, work.Bottom - height);
            var bounds = new Rectangle(left, top, width, height);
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
