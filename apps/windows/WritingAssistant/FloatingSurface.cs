using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Windows.Graphics;
using Form = System.Windows.Forms.Form;

namespace WritingAssistant;

// A native, borderless outer window owns activation, screen coordinates and
// DPI. Its entire client area is a single WinUI tree on the app dispatcher.
internal sealed class FloatingSurface : IDisposable
{
    private readonly Form owner;
    private readonly DesktopWindowXamlSource island = new();
    internal Grid Root { get; } = new();

    internal FloatingSurface(Form owner)
    {
        this.owner = owner;
        island.Initialize(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(owner.Handle));
        island.Content = Root;
        owner.ClientSizeChanged += Resize;
        Resize(owner, EventArgs.Empty);
        island.SiteBridge.Show();
    }

    private void Resize(object? sender, EventArgs args)
    {
        var size = owner.ClientSize;
        if (size.Width > 0 && size.Height > 0)
            island.SiteBridge.MoveAndResize(new RectInt32(0, 0, size.Width, size.Height));
    }

    internal void SetTheme(bool dark)
    {
        Root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        owner.BackColor = InlineCardPalette.For(dark).Canvas;
    }

    public void Dispose()
    {
        owner.ClientSizeChanged -= Resize;
        island.Content = null;
        island.Dispose();
    }

    internal static Visibility Display(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    internal static T Identify<T>(T element, string id, string? label = null) where T : FrameworkElement
    {
        AutomationProperties.SetAutomationId(element, id);
        if (label is not null) AutomationProperties.SetName(element, label);
        return element;
    }

    internal static Button ActionButton(string id, string label, bool primary = false)
    {
        var button = Identify(new Button { Content = label, MinHeight = 34, CornerRadius = new CornerRadius(8) }, id);
        if (primary) button.Style = WorkspaceLayout.Style("PagePrimaryButtonStyle");
        return button;
    }

    internal static TextBlock Label(string id, string text = "") => Identify(WorkspaceLayout.Note(text), id);

    internal void Enter()
    {
        if (!island.HasFocus)
            island.NavigateFocus(new XamlSourceFocusNavigationRequest(XamlSourceFocusNavigationReason.First));
    }

    internal static void Focus(Control target)
    {
        if (target is ListView { SelectedIndex: >= 0 } list)
        {
            if (list.ContainerFromIndex(list.SelectedIndex) is null)
            {
                list.ScrollIntoView(list.SelectedItem);
                list.UpdateLayout();
            }
            if (list.ContainerFromIndex(list.SelectedIndex) is Control row && row.Focus(FocusState.Keyboard))
                return;
        }
        target.Focus(FocusState.Keyboard);
    }
}
