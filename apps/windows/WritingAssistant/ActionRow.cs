using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace WritingAssistant;

public sealed class ActionRow : Panel
{
    private const double Gap = 8;

    protected override Size MeasureOverride(Size availableSize) => Layout(availableSize.Width, arrange: false);

    protected override Size ArrangeOverride(Size finalSize)
    {
        Layout(finalSize.Width, arrange: true);
        return finalSize;
    }

    private Size Layout(double availableWidth, bool arrange)
    {
        double x = 0;
        double y = 0;
        double rowHeight = 0;
        double width = 0;
        List<(UIElement Child, double Left, double Width)>? row = arrange ? [] : null;

        foreach (UIElement child in Children)
        {
            if (!arrange)
                child.Measure(new Size(availableWidth, double.PositiveInfinity));
            // A child first measured while collapsed must participate in the
            // measure pass so expanding it later invalidates its parent.
            if (child.Visibility == Visibility.Collapsed)
                continue;
            var item = child.DesiredSize;
            double itemWidth = Math.Min(item.Width, availableWidth);
            if (x > 0 && x + Gap + itemWidth > availableWidth)
            {
                ArrangeRow();
                y += rowHeight + Gap;
                x = rowHeight = 0;
            }
            if (x > 0)
                x += Gap;
            row?.Add((child, x, itemWidth));
            x += itemWidth;
            width = Math.Max(width, x);
            rowHeight = Math.Max(rowHeight, item.Height);
        }

        ArrangeRow();
        return new Size(width, y + rowHeight);

        void ArrangeRow()
        {
            if (row is null)
                return;
            foreach (var (child, left, itemWidth) in row)
            {
                double height = child.DesiredSize.Height;
                double extra = Math.Max(0, rowHeight - height);
                double offset = (child as FrameworkElement)?.VerticalAlignment switch
                {
                    VerticalAlignment.Center => extra / 2,
                    VerticalAlignment.Bottom => extra,
                    _ => 0,
                };
                child.Arrange(new Rect(left, y + offset, itemWidth, height));
            }
            row.Clear();
        }
    }
}
