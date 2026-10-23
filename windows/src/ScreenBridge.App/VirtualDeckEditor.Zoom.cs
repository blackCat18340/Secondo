using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ScreenBridge.App;

public partial class VirtualDeckEditor
{
    /// <summary>
    /// Zooming and panning the workbench.
    /// </summary>
    /// <remarks>
    /// A 25 by 25 deck draws keys a few millimetres across, which is enough
    /// to arrange them and nowhere near enough to see what is on one. The
    /// deck is the only thing that scales: the library and the settings are
    /// chrome, and chrome that grows with the drawing is just a smaller
    /// window.
    /// </remarks>
    private const double MinimumZoom = 0.4;
    private const double MaximumZoom = 6;

    /// <summary>
    /// The reading on the zoom control: 1 is the deck at a hundred per cent.
    /// </summary>
    private double _zoom = 1;

    /// <summary>
    /// What a hundred per cent is worth, in actual scale.
    /// </summary>
    /// <remarks>
    /// A key is a fixed ninety-six pixels and nothing changes that, so a
    /// twenty-five by twenty-five deck is laid out two and a half thousand
    /// pixels across whatever window it is in. A hundred per cent is the
    /// view where one of its sides just reaches the bench, with the counts
    /// still beside it -- not one drawn pixel per laid-out pixel, which for
    /// that deck is a view of a corner.
    ///
    /// Fitting with a transform rather than a smaller cell is what keeps
    /// the keys from coming apart: every floor in the key painter -- the
    /// ten pixel icon, the four pixel bar -- is measured against the full
    /// ninety-six, and the whole picture is scaled afterwards.
    /// </remarks>
    private double _baseZoom = 1;

    /// <summary>The actual scale on the deck, reading and fit together.</summary>
    private double DrawnScale => _zoom * _baseZoom;

    /// <summary>The view is the user's now, so stop resetting it for them.</summary>
    private bool _viewAdjusted;

    private bool _chromeShown = true;

    /// <summary>How large the deck is drawn, against how it was laid out.</summary>
    private double DeckZoom => DrawnScale;
    private Point _panOrigin;
    private bool _panning;
    private bool _panMoved;

    private ScaleTransform? _zoomTransform;
    private TranslateTransform? _panTransform;

    private void EnsureCanvasTransforms()
    {
        if (_zoomTransform != null) return;
        // The Canvas parent gives the entire frame an unconstrained layout
        // slot. A Grid + LayoutTransform clips an oversized slot before its
        // RenderTransform pans it, so dragging cannot reveal the cut keys.
        _zoomTransform = new ScaleTransform(1, 1);
        _panTransform = new TranslateTransform();
        var camera = new TransformGroup();
        camera.Children.Add(_zoomTransform);
        camera.Children.Add(_panTransform);
        DevicePreviewFrame.RenderTransformOrigin = new Point(.5, .5);
        DevicePreviewFrame.RenderTransform = camera;
    }

    /// <summary>
    /// Work out what a hundred per cent is for the deck as it now stands.
    /// </summary>
    private void MeasureFit()
    {
        if (CanvasViewport == null || DevicePreviewFrame == null) return;
        double width = DevicePreviewFrame.Width, height = DevicePreviewFrame.Height;
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0) return;
        // The bench the deck may fill is the viewport less the room the
        // counts and the deck's own button stand in. Filling the whole
        // viewport would put the deck under them.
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
        // Resizing the window or its library also changes the frame's layout.
        // Clamp against that completed layout, rather than its previous size.
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
        {
            _viewLayoutQueued = false;
            if (!IsLoaded) return;
            ClampPan();
            ShowZoom();
            QueueKeyStrip();
        }));
    }

    /// <summary>
    /// Keep the rulers the size of the deck as drawn, not as laid out.
    /// </summary>
    /// <remarks>
    /// They were sized to the unscaled deck, so at any zoom but one they
    /// labelled a deck of the wrong size: at 2x they were half the width of
    /// what they pointed at, and with the phone off a 12 by 12 deck is wider
    /// than the workbench, which pushed the rows field 226px past the left
    /// edge, where it was clipped away entirely.
    /// </remarks>
    private void SyncRulers()
    {
        if (DeviceRulerHost == null || DevicePreviewFrame == null) return;
        // The panel, not the device holding it. Both are concentric -- the
        // panel is centred in DeckCanvas and DeckCanvas keeps an even margin
        // inside the frame -- so matching its size is enough to sit against
        // the keys' own edges.
        double width = _deckPanelSize.Width;
        double height = _deckPanelSize.Height;
        if (double.IsNaN(width) || double.IsNaN(height) || width <= 0 || height <= 0) return;
        DeviceRulerHost.Width = width * DrawnScale;
        DeviceRulerHost.Height = height * DrawnScale;

        // The counts hang off the deck's top and left edges, so a deck wider
        // or taller than the workbench carries them off it: at 100% a 12 by
        // 12 deck put the rows field 226px past the left edge, where it
        // could not be reached at all. These are not really rules anyway --
        // they are the row and column counts, and a control that cannot be
        // reached is no control -- so each is held on the workbench.
        //
        // Each rule is held back on its own axis. Moving the pair together
        // does not work: the drop that rescues the columns field carries
        // the rows field, which sits halfway down, into the bottom edge.
        // The far ends of the lines still run off, which is what a deck
        // larger than the view looks like.
        // Sized to the panel, but stood off the device. The phone holds its
        // panel well inside itself -- about a hundred pixels in on each
        // side and twenty top and bottom -- so a rule that only cleared the
        // panel was drawn on top of the phone, which is a count laid across
        // the thing it is counting.
        double standoffX = Math.Max(0, (DevicePreviewFrame.Width * DrawnScale - DeviceRulerHost.Width) / 2);
        double standoffY = Math.Max(0, (DevicePreviewFrame.Height * DrawnScale - DeviceRulerHost.Height) / 2);
        if (ColumnRulerOffset != null && ColumnRuler != null)
        {
            double top = (CanvasViewport.ActualHeight - DeviceRulerHost.Height) / 2;
            // Out past the device, unless that would carry it off the bench.
            // Measured from the rule's own far edge rather than from the
            // fixed outset in the markup: the outset is smaller than the
            // field it holds, so the field itself hung back over the deck.
            double want = ColumnRulerOutset - ColumnRuler.ActualHeight - RulerGap - standoffY;
            ColumnRulerOffset.Y = Math.Max(ColumnsFieldReach - top, want);
        }
        // The deck's own button hangs off the panel's bottom edge the same
        // way the counts hang off the top and left, so it landed on the
        // phone's bottom bezel for the same reason.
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

    /// <summary>The row field's 62px outset plus the 28px library handle.</summary>
    private const double RowsFieldReach = 90;
    /// <summary>How far outside the deck the columns field sits, plus a margin.</summary>
    private const double ColumnsFieldReach = 74;
    /// <summary>The button's own 48px drop plus its height and a margin.</summary>
    private const double DeckSettingsReach = 92;
    /// <summary>The outsets the markup gives each rule, which the fields overrun.</summary>
    private const double RowRulerOutset = 62;
    private const double ColumnRulerOutset = 54;
    /// <summary>Clear air between a count and the deck it counts.</summary>
    private const double RulerGap = 12;

    /// <summary>
    /// The counts and the deck settings belong to the deck at rest.
    /// </summary>
    /// <remarks>
    /// They are anchored to the deck's edges, not to the workbench, so the
    /// moment the deck is zoomed or dragged they point at the wrong place:
    /// a rule along an edge that is now off screen, and a button under a
    /// deck that has moved. Rather than drag them along and have them
    /// clipped, they belong to the view the deck opens in and step aside
    /// for any other. Hidden means not hit-testable, so nothing that has
    /// been faded out can still take the keyboard.
    /// </remarks>
    private void ShowDeckChrome(bool shown)
    {
        if (_chromeShown == shown) return;
        _chromeShown = shown;
        Fade(DeviceRulerHost, shown);
        // Its Visibility belongs to whether a key is selected; only how
        // visible it is belongs here.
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

    /// <summary>
    /// The strip along the bottom is not part of the workbench.
    /// </summary>
    /// <remarks>
    /// It sits inside the viewport so it can hug its bottom edge, which
    /// also put it inside everything the viewport does: rolling the wheel
    /// over Export zoomed the deck, and pressing beside Phone frame started
    /// dragging it.
    /// </remarks>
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

    /// <summary>
    /// Zoom to a factor while keeping one point of the deck where it is.
    /// </summary>
    /// <remarks>
    /// Separate from the wheel handler because what zooming does is worth
    /// being able to check, and a MouseWheelEventArgs with a Ctrl key held
    /// is not something a test can produce.
    /// </remarks>
    private void ApplyZoom(double zoom, Point anchor)
    {
        EnsureCanvasTransforms();
        double previous = _zoom;
        _zoom = Math.Clamp(zoom, MinimumZoom, MaximumZoom);
        if (Math.Abs(_zoom - previous) < 0.0001) return;
        // Keep whatever is under the pointer under the pointer: the deck
        // grows about its own middle, so anything off-centre has to be
        // pulled back by how much that growth moved it.
        double middleX = DevicePreviewFrame.ActualWidth / 2;
        double middleY = DevicePreviewFrame.ActualHeight / 2;
        _zoomTransform!.ScaleX = _zoomTransform.ScaleY = DrawnScale;
        // The anchor correction is in drawn pixels, so the change in
        // reading has to be turned into a change in drawn scale first.
        double grew = (_zoom - previous) * _baseZoom;
        _panTransform!.X -= (anchor.X - middleX) * grew;
        _panTransform.Y -= (anchor.Y - middleY) * grew;
        _viewAdjusted = true;
        // ponytail: the counts come back when the deck is at rest, and rest
        // is 100% with no drag. A wheel back to 100% kept the drag, so the
        // reading said 100% while the counts stayed gone and only the reset
        // button could bring them back.
        if (Math.Abs(_zoom - 1) < 0.001) _panTransform.X = _panTransform.Y = 0;
        ApplyDeckGutters();
        SyncRulers();
        ClampPan();
        ShowZoom();
        QueueKeyStrip();
    }

    /// <summary>
    /// Never drag past the deck's own edges.
    /// </summary>
    /// <remarks>
    /// Keeping eighty pixels of deck in view was too loose: dragging a deck
    /// that already overruns the bench opened a blank band on one side
    /// while the other side stayed cut off, which is the thing the drag was
    /// supposed to fix.
    ///
    /// This is tldraw's camera constraint named "inside" -- "the bounds will
    /// stay completely within the viewport" -- and its arithmetic is the
    /// same: above the zoom at which the bounds fill the viewport it clamps
    /// to [minX + freeW, minX], where freeW goes negative exactly as the
    /// bounds outgrow the view, so an edge may meet an edge and not pass
    /// it. Below that zoom it keeps the bounds wholly in view. Its sibling
    /// "contain" pins the camera instead of allowing the nudge, which for a
    /// deck being arranged is a worse trade: the nudge costs nothing and
    /// never cuts anything.
    /// </remarks>
    private void ClampPan()
    {
        if (_panTransform == null || CanvasViewport == null || DevicePreviewFrame == null) return;
        if (DevicePreviewFrame.ActualWidth <= 0 || CanvasViewport.ActualWidth <= 0) return;
        // Ask the layout where the deck is rather than working it out again.
        // Deriving the resting position from the bench, the deck and the
        // margins reproduced WPF's arrange arithmetic by hand, and was 13px
        // out -- enough to let a drag settle just past the edge it was
        // supposed to stop at.
        Rect box = DevicePreviewFrame
            .TransformToVisual(CanvasViewport)
            .TransformBounds(new Rect(0, 0,
                DevicePreviewFrame.ActualWidth, DevicePreviewFrame.ActualHeight));
        _panTransform.X = Settle(CanvasViewport.ActualWidth, box.Width, box.X, _panTransform.X);
        _panTransform.Y = Settle(CanvasViewport.ActualHeight, box.Height, box.Y, _panTransform.Y);

        static double Settle(double bench, double drawn, double at, double pan)
        {
            if (bench <= 0 || drawn <= 0) return pan;
            // Where it would sit with no drag at all.
            double rest = at - pan;
            // An edge of the deck may reach an edge of the bench, not pass
            // it. Both bounds say that, read from each side.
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

    /// <summary>Drag the deck across the workbench.</summary>
    private void PanBy(Vector moved)
    {
        EnsureCanvasTransforms();
        _panTransform!.X += moved.X;
        _panTransform.Y += moved.Y;
        // Dragging at one hundred per cent used to leave the zoom at 1, and
        // the way back was only offered when the zoom was not 1 -- so a
        // dragged deck had nothing on screen to bring it back.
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

    /// <summary>Back to the view the deck opens in: its own size, centred.</summary>
    private void ResetZoom_Click(object sender, RoutedEventArgs args)
    {
        _ = sender;
        args.Handled = true;
        _viewAdjusted = false;
        ResetView();
    }

    private void ShowZoom()
    {
        // The deck at its own size, where it was put: that is the one view
        // the counts and the deck settings describe.
        bool resting = Math.Abs(_zoom - 1) < 0.001
            && (_panTransform == null
                || Math.Abs(_panTransform.X) < 0.5 && Math.Abs(_panTransform.Y) < 0.5);
        ZoomResetButton.Visibility = resting ? Visibility.Collapsed : Visibility.Visible;
        ZoomResetButton.Content = string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{_zoom * 100:0}%");
        ShowDeckChrome(resting);
    }

    /// <summary>
    /// Whether the deck is shown inside the phone it will run on, or on its
    /// own. One switch, because some people are building a phone deck and
    /// some are building a deck that stays on the desktop.
    /// </summary>
    private void PhoneFrame_Toggled(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        ShowPhoneFrame();
    }

    /// <summary>Set once the window has its parts; the switch's own
    /// initial value raises Checked while the XAML is still loading.</summary>
    private bool _shellReady;

    private void ShowPhoneFrame()
    {
        if (!_shellReady || DevicePreviewFrame == null || PhoneFrameCheckBox == null) return;
        // Turning the phone on or off changes what the deck is, not how it
        // is being looked at, so the view goes back to the start. What the
        // device looks like is decided in UpdateDevicePreview, which runs
        // next and used to overwrite whatever was set here.
        _viewAdjusted = false;
        UpdateDevicePreview();
        ResetView();
        RenderDeck();
    }

    /// <summary>
    /// The deck at its own size, in the middle of the workbench.
    /// </summary>
    /// <remarks>
    /// A deck larger than the workbench used to open zoomed out to fit it,
    /// which made the opening view depend on how wide the window happened
    /// to be and meant the reading was almost never one hundred per cent.
    /// A deck has a size; the workbench is just how much of it is in view,
    /// and the wheel is there for the rest.
    /// </remarks>
    private void ResetView()
    {
        if (CanvasViewport == null || DevicePreviewFrame == null) return;
        EnsureCanvasTransforms();
        // Once the view belongs to the user, resetting it is taking it away.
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
