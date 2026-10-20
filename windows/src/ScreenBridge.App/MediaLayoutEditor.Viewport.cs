namespace ScreenBridge.App;

public partial class MediaLayoutEditor
{
    private double _canvasZoom = 1;

    private bool TryHandleCanvasZoom(Key key, ModifierKeys modifiers)
    {
        if ((modifiers & ModifierKeys.Control) == 0
            || (modifiers & ModifierKeys.Alt) != 0)
        {
            return false;
        }
        switch (key)
        {
            case Key.Add:
            case Key.OemPlus:
                SetCanvasZoom(_canvasZoom * 1.25);
                return true;
            case Key.Subtract:
            case Key.OemMinus:
                SetCanvasZoom(_canvasZoom / 1.25);
                return true;
            case Key.D0:
            case Key.NumPad0:
                SetCanvasZoom(1);
                return true;
            default:
                return false;
        }
    }

    private void SetCanvasZoom(double zoom)
    {
        if (!double.IsFinite(zoom)) return;
        zoom = Math.Clamp(zoom, 0.25, 4);
        if (Math.Abs(zoom - _canvasZoom) < 0.0001) return;
        double centerX = CanvasFrame.Width > 0
            ? (CanvasScroller.HorizontalOffset + CanvasScroller.ViewportWidth / 2
                - (CanvasWorkspace.Width - CanvasFrame.Width) / 2) / CanvasFrame.Width : 0.5;
        double centerY = CanvasFrame.Height > 0
            ? (CanvasScroller.VerticalOffset + CanvasScroller.ViewportHeight / 2
                - (CanvasWorkspace.Height - CanvasFrame.Height) / 2) / CanvasFrame.Height : 0.5;
        _canvasZoom = zoom;
        Render();
        CanvasScroller.UpdateLayout();
        CanvasScroller.ScrollToHorizontalOffset(
            (CanvasWorkspace.Width - CanvasFrame.Width) / 2
                + Math.Clamp(centerX, 0, 1) * CanvasFrame.Width - CanvasScroller.ViewportWidth / 2);
        CanvasScroller.ScrollToVerticalOffset(
            (CanvasWorkspace.Height - CanvasFrame.Height) / 2
                + Math.Clamp(centerY, 0, 1) * CanvasFrame.Height - CanvasScroller.ViewportHeight / 2);
    }

    private void ZoomOut_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        eventArgs.Handled = true;
        SetCanvasZoom(_canvasZoom / 1.25);
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        eventArgs.Handled = true;
        SetCanvasZoom(_canvasZoom * 1.25);
    }

    private void ZoomFit_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        eventArgs.Handled = true;
        SetCanvasZoom(1);
    }

    private void StageViewport_PreviewMouseWheel(object sender, MouseWheelEventArgs eventArgs)
    {
        _ = sender;
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            SetCanvasZoom(_canvasZoom * Math.Pow(1.25, eventArgs.Delta / 120.0));
            eventArgs.Handled = true;
        }
    }

    private void CanvasScroller_ScrollChanged(object sender, ScrollChangedEventArgs eventArgs)
    {
        _ = sender;
        if (eventArgs.ViewportWidthChange != 0 || eventArgs.ViewportHeightChange != 0)
        {
            Render();
        }
    }

    /// <summary>
    /// Puts the media library away, and brings it back.
    /// </summary>
    /// <remarks>
    /// The same handle, the same 240 ms, the same curve as the deck editor:
    /// the two editors are one tool, so putting a panel away works the same
    /// way in both.
    /// </remarks>
    private bool _libraryShut;
    private EditorLibraryMotion? _libraryMotion;

    private void LibraryHandle_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        _libraryShut = !_libraryShut;
        if (_libraryShut && DropSurface.IsKeyboardFocusWithin) LibraryHandle.Focus();
        ShowLibrary(animate: true);
    }

    private void ShowLibrary(bool animate)
    {
        LibraryHandleGlyph.Data = Geometry.Parse(_libraryShut ? "M 1,1 L 9,9 L 1,17" : "M 9,1 L 1,9 L 9,17");
        DropSurface.IsEnabled = !_libraryShut;
        _libraryMotion ??= new EditorLibraryMotion(DropSurface, LibraryHandleOffset);
        _libraryMotion.SetOpen(!_libraryShut, animate);
    }
}
