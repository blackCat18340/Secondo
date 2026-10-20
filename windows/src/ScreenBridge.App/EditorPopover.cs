using System.Windows.Controls.Primitives;

namespace ScreenBridge.App;

/// <summary>Shared keyboard focus and dismissal for native editor popovers.</summary>
internal static class EditorPopover
{
    private static readonly DependencyProperty OwnerProperty = DependencyProperty.RegisterAttached(
        "Owner", typeof(Popup), typeof(EditorPopover));

    internal static void Open(Popup popup)
    {
        if (popup.Child is not FrameworkElement content) return;
        content.SetValue(OwnerProperty, popup);
        KeyboardNavigation.SetTabNavigation(content, KeyboardNavigationMode.Cycle);
        content.PreviewKeyDown -= Content_PreviewKeyDown;
        content.PreviewKeyDown += Content_PreviewKeyDown;
        content.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, new Action(() =>
        {
            if (popup.IsOpen) content.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }));
    }

    private static void Content_PreviewKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key != Key.Escape || sender is not FrameworkElement content
            || content.GetValue(OwnerProperty) is not Popup popup) return;
        popup.IsOpen = false;
        popup.PlacementTarget?.Focus();
        args.Handled = true;
    }
}
