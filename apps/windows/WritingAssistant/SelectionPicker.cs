using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace WritingAssistant;

// The picker lives inside a scrolling card. Precision touchpads can send both
// axes and inertia after reaching a list boundary. Keep that motion in the list
// so the parent doesn't scroll the anchor out from under its own flyout.
internal sealed class SelectionPicker : ComboBox
{
    internal bool HasIsolatedScroll { get; private set; }
    internal bool Browsing { get; private set; }

    public SelectionPicker()
    {
        // IsDropDownOpen can turn false before the popup releases its HWND.
        DropDownOpened += (_, _) => Browsing = true;
        DropDownClosed += (_, _) => Browsing = false;
    }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        HasIsolatedScroll = false;
        if (GetTemplateChild("ScrollViewer") is ScrollViewer list)
        {
            list.IsVerticalScrollChainingEnabled = false;
            list.IsHorizontalScrollChainingEnabled = false;
            list.IsVerticalRailEnabled = true;
            list.VerticalSnapPointsType = SnapPointsType.None;
            HasIsolatedScroll = true;
        }
    }

    protected override void OnPointerWheelChanged(PointerRoutedEventArgs args)
    {
        // A collapsed ComboBox normally cycles the focused value. That would
        // send an unintended translation or switch the active provider.
        if (IsDropDownOpen)
        {
            base.OnPointerWheelChanged(args);
            args.Handled = true;
        }
    }
}
