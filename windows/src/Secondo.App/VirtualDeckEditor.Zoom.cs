using System.Windows.Media.Animation;

namespace Secondo.App;

public partial class VirtualDeckEditor
{
    private const double MinimumZoom = 0.4;
    private const double MaximumZoom = 6;

    private double _zoom = 1;

    private double _baseZoom = 1;

    private double DrawnScale => _zoom * _baseZoom;

    private bool _viewAdjusted;

    private bool _chromeShown = true;

    private double DeckZoom => DrawnScale;
    private Point _panOrigin;
    private bool _panning;
    private bool _panMoved;

    private ScaleTransform? _zoomTransform;
    private TranslateTransform? _panTransform;

    private void EnsureCanvasTransforms()
    {
        if (_zoomTransform != null) return;
        _zoomTransform = new ScaleTransform(1, 1);
        _panTransform = new TranslateTransform();
        var camera = new TransformGroup();
        camera.Children.Add(_zoomTransform);
        camera.Children.Add(_panTransform);
        DevicePreviewFrame.RenderTransformOrigin = new Point(.5, .5);
        DevicePreviewFrame.RenderTransform = camera;
    }

    private void MeasureFit()
    {
        if (CanvasViewport == null || DevicePreviewFrame == null) return;
        double width = DevicePreviewFrame.Width, height = DevicePreviewFrame.Height;
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0) return;
        double benchWidth = CanvasViewport.ActualWidth - (DeckGutterLeft + DeckGutterRight);
        double benchHeight = CanvasViewport.ActualHeight - (ColumnsFieldReach + DeckSettingsReach);
        if (benchWidth <= 0 || benchHeight <= 0) return;
        double fit = Math.Min(benchWidth / width, benchHeight / height);
        if (!double.IsFinite(fit) || fit <= 0) return;
        _baseZoom = fit;
    }

    private void PositionDeckFrame()
    {
        double width = DevicePreviewFrame.Width, height = DevicePreviewFrame.Height;
        if (!double.IsFinite(width) || !double.IsFinite(height)) return;
        Canvas.SetLeft(DevicePreviewFrame, (CanvasViewport.ActualWidth - width) / 2);
        Canvas.SetTop(DevicePreviewFrame, (CanvasViewport.ActualHeight - height) / 2);
    }

    private bool _viewLayoutQueued;

    private void QueueDeckViewLayout()
    {
        if (_viewLayoutQueued || !IsLoaded) return;
        _viewLayoutQueued = true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
        {
            _viewLayoutQueued = false;
            if (!IsLoaded) return;
            ClampPan();
            ShowZoom();
            QueueKeyStrip();
        }));
    }

    private void SyncRulers()
    {
        if (DeviceRulerHost == null || DevicePreviewFrame == null) return;
        double width = _deckPanelSize.Width;
        double height = _deckPanelSize.Height;
        if (double.IsNaN(width) || double.IsNaN(height) || width <= 0 || height <= 0) return;
        DeviceRulerHost.Width = width * DrawnScale;
        DeviceRulerHost.Height = height * DrawnScale;

        double standoffX = Math.Max(0, (DevicePreviewFrame.Width * DrawnScale - DeviceRulerHost.Width) / 2);
        double standoffY = Math.Max(0, (DevicePreviewFrame.Height * DrawnScale - DeviceRulerHost.Height) / 2);
        if (ColumnRulerOffset != null && ColumnRuler != null)
        {
            double top = (CanvasViewport.ActualHeight - DeviceRulerHost.Height) / 2;
            double want = ColumnRulerOutset - ColumnRuler.ActualHeight - RulerGap - standoffY;
            ColumnRulerOffset.Y = Math.Max(ColumnsFieldReach - top, want);
        }
        if (DeckSettingsOffset != null)
        {
            double bottom = (CanvasViewport.ActualHeight - DeviceRulerHost.Height) / 2;
            DeckSettingsOffset.Y = Math.Min(standoffY, Math.Max(0, bottom - DeckSettingsReach));
        }
        if (RowRulerOffset != null && RowRuler != null)
        {
            Thickness gutters = DeviceRulerHost.Margin;
            double left = (CanvasViewport.ActualWidth
                - (DeviceRulerHost.Width + gutters.Left + gutters.Right)) / 2
                + gutters.Left;
            double want = RowRulerOutset - RowRuler.ActualWidth - RulerGap - standoffX;
            RowRulerOffset.X = Math.Max(RowsFieldReach - left, want);
        }
    }

    private const double RowsFieldReach = 90;
    private const double ColumnsFieldReach = 74;
    private const double DeckSettingsReach = 92;
    private const double RowRulerOutset = 62;
    private const double ColumnRulerOutset = 54;
    private const double RulerGap = 12;

    private void ShowDeckChrome(bool shown)
    {
        if (_chromeShown == shown) return;
        _chromeShown = shown;
        Fade(DeviceRulerHost, shown);
        Fade(DeckSettingsButton, shown);

        static void Fade(UIElement? element, bool shown)
        {
            if (element == null) return;
            element.IsHitTestVisible = shown;
            element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation
            {
                To = shown ? 1 : 0,
                Duration = TimeSpan.FromMilliseconds(140),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            });
        }
    }

    private bool OnFooter(object? source)
    {
        if (source is not DependencyObject node) return false;
        foreach (FrameworkElement? part in new FrameworkElement?[] { CanvasFooterBar, ZoomResetButton })
        {
            if (part == null) continue;
            if (ReferenceEquals(part, node)) return true;
            if (node is Visual or System.Windows.Media.Media3D.Visual3D
                && part.IsAncestorOf(node)) return true;
        }
        return false;
    }

    private void CanvasViewport_MouseWheel(object sender, MouseWheelEventArgs args)
    {
        _ = sender;
        if ((Keyboard.Modifiers & ModifierKeys.Control) != ModifierKeys.Control) return;
        if (OnFooter(args.OriginalSource)) return;
        EnsureCanvasTransforms();
        ApplyZoom(_zoom * (args.Delta > 0 ? 1.1 : 1 / 1.1), args.GetPosition(DevicePreviewFrame));
        args.Handled = true;
    }

    private void ApplyZoom(double zoom, Point anchor)
    {
        EnsureCanvasTransforms();
        double previous = _zoom;
        _zoom = Math.Clamp(zoom, MinimumZoom, MaximumZoom);
        if (Math.Abs(_zoom - previous) < 0.0001) return;
        double middleX = DevicePreviewFrame.ActualWidth / 2;
        double middleY = DevicePreviewFrame.ActualHeight / 2;
        _zoomTransform!.ScaleX = _zoomTransform.ScaleY = DrawnScale;
        double grew = (_zoom - previous) * _baseZoom;
        _panTransform!.X -= (anchor.X - middleX) * grew;
        _panTransform.Y -= (anchor.Y - middleY) * grew;
        _viewAdjusted = true;
        if (Math.Abs(_zoom - 1) < 0.001) _panTransform.X = _panTransform.Y = 0;
        ApplyDeckGutters();
        SyncRulers();
        ClampPan();
        ShowZoom();
        QueueKeyStrip();
    }

    private void ClampPan()
    {
        if (_panTransform == null || CanvasViewport == null || DevicePreviewFrame == null) return;
        if (DevicePreviewFrame.ActualWidth <= 0 || CanvasViewport.ActualWidth <= 0) return;
        Rect box = DevicePreviewFrame
            .TransformToVisual(CanvasViewport)
            .TransformBounds(new Rect(0, 0,
                DevicePreviewFrame.ActualWidth, DevicePreviewFrame.ActualHeight));
        _panTransform.X = Settle(CanvasViewport.ActualWidth, box.Width, box.X, _panTransform.X);
        _panTransform.Y = Settle(CanvasViewport.ActualHeight, box.Height, box.Y, _panTransform.Y);

        static double Settle(double bench, double drawn, double at, double pan)
        {
            if (bench <= 0 || drawn <= 0) return pan;
            double rest = at - pan;
            double toStart = -rest;
            double toEnd = bench - drawn - rest;
            return Math.Clamp(pan, Math.Min(toStart, toEnd), Math.Max(toStart, toEnd));
        }
    }

    private void CanvasViewport_MouseMove(object sender, MouseEventArgs args)
    {
        _ = sender;
        if (!_panning || args.LeftButton != MouseButtonState.Pressed) return;
        Point now = args.GetPosition(CanvasViewport);
        Vector moved = now - _panOrigin;
        if (!_panMoved && moved.Length < 4) return;
        _panMoved = true;
        _panOrigin = now;
        PanBy(moved);
    }

    private void PanBy(Vector moved)
    {
        EnsureCanvasTransforms();
        _panTransform!.X += moved.X;
        _panTransform.Y += moved.Y;
        _viewAdjusted = true;
        ClampPan();
        ShowZoom();
        QueueKeyStrip();
    }

    private void CanvasViewport_MouseUp(object sender, MouseButtonEventArgs args)
    {
        _ = sender;
        _ = args;
        if (_panning) CanvasViewport.ReleaseMouseCapture();
        _panning = false;
    }

    private void ResetZoom_Click(object sender, RoutedEventArgs args)
    {
        _ = sender;
        args.Handled = true;
        _viewAdjusted = false;
        ResetView();
    }

    private void ShowZoom()
    {
        bool resting = Math.Abs(_zoom - 1) < 0.001
            && (_panTransform == null
                || Math.Abs(_panTransform.X) < 0.5 && Math.Abs(_panTransform.Y) < 0.5);
        ZoomResetButton.Visibility = resting ? Visibility.Collapsed : Visibility.Visible;
        ZoomResetButton.Content = string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{_zoom * 100:0}%");
        ShowDeckChrome(resting);
    }

    private void PhoneFrame_Toggled(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        ShowPhoneFrame();
    }

    private bool _shellReady;

    private void ShowPhoneFrame()
    {
        if (!_shellReady || DevicePreviewFrame == null || PhoneFrameCheckBox == null) return;
        _viewAdjusted = false;
        UpdateDevicePreview();
        ResetView();
        RenderDeck();
    }

    private void ResetView()
    {
        if (CanvasViewport == null || DevicePreviewFrame == null) return;
        EnsureCanvasTransforms();
        if (_viewAdjusted) { ShowZoom(); return; }
        MeasureFit();
        _zoom = 1;
        _zoomTransform!.ScaleX = _zoomTransform.ScaleY = DrawnScale;
        _panTransform!.X = _panTransform.Y = 0;
        ApplyDeckGutters();
        SyncRulers();
        ShowZoom();
        QueueDeckViewLayout();
    }
}
