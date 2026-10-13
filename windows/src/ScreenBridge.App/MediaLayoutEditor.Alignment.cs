namespace ScreenBridge.App;

public partial class MediaLayoutEditor
{
    private Rect LayerBounds(EditorLayer layer)
    {
        Rect box = BoxOf(layer);
        double width = box.Width * CanvasFrame.Width;
        double height = box.Height * CanvasFrame.Height;
        double angle = layer.Rotation * Math.PI / 180;
        double rotatedWidth = width * Math.Abs(Math.Cos(angle)) + height * Math.Abs(Math.Sin(angle));
        double rotatedHeight = width * Math.Abs(Math.Sin(angle)) + height * Math.Abs(Math.Cos(angle));
        return new Rect(layer.CenterX * CanvasFrame.Width - rotatedWidth / 2,
            layer.CenterY * CanvasFrame.Height - rotatedHeight / 2, rotatedWidth, rotatedHeight);
    }

    private Rect WidgetBounds(MediaWidget widget) => MediaWidgetGeometry.Bounds(widget,
        new Size(CanvasFrame.Width, CanvasFrame.Height));

    private Vector SnapBounds(Rect bounds, EditorLayer? movingLayer = null, MediaWidget? movingWidget = null)
    {
        _guides.Clear();
        Rect[] targets = _layers.Where(layer => !layer.Cover && layer != movingLayer
                && !_selection.Contains(layer)).Select(LayerBounds)
            .Concat(_widgets.Where(widget => widget.Id != movingWidget?.Id
                && !_widgetSelection.Contains(widget.Id)).Select(WidgetBounds)).ToArray();
        (Vector offset, double? x, double? y) = MediaLayoutAlignment.Snap(bounds,
            new Size(CanvasFrame.Width, CanvasFrame.Height), targets, SnapPixels);
        if (x is double vertical) _guides.Add(new Guide(true, vertical / CanvasFrame.Width));
        if (y is double horizontal) _guides.Add(new Guide(false, horizontal / CanvasFrame.Height));
        return offset;
    }

    private MediaWidget SnapWidget(MediaWidget widget)
    {
        widget = ClampWidget(widget);
        Vector offset = SnapBounds(WidgetBounds(widget), movingWidget: widget);
        MediaWidget snapped = widget with
        {
            CenterX = widget.CenterX + offset.X / CanvasFrame.Width,
            CenterY = widget.CenterY + offset.Y / CanvasFrame.Height,
        };
        MediaWidget clamped = ClampWidget(snapped);
        if (Math.Abs(clamped.CenterX - snapped.CenterX) > 1e-9) _guides.RemoveAll(guide => guide.Vertical);
        if (Math.Abs(clamped.CenterY - snapped.CenterY) > 1e-9) _guides.RemoveAll(guide => !guide.Vertical);
        return clamped;
    }

    private void AlignSelectedWidget(HorizontalAlignment? horizontal = null, VerticalAlignment? vertical = null)
    {
        MediaWidget? widget = SelectedWidget;
        if (widget == null && SelectedItemCount <= 1) return;
        SelectionDrag group = CaptureSelectionDrag(new Point());
        Rect bounds = SelectedItemCount > 1 ? group.Bounds : WidgetBounds(widget!);
        if (bounds.IsEmpty) return;
        double x = horizontal switch
        {
            HorizontalAlignment.Left => -bounds.Left,
            HorizontalAlignment.Center => (CanvasFrame.Width - bounds.Width) / 2 - bounds.Left,
            HorizontalAlignment.Right => CanvasFrame.Width - bounds.Right,
            _ => 0,
        };
        double y = vertical switch
        {
            VerticalAlignment.Top => -bounds.Top,
            VerticalAlignment.Center => (CanvasFrame.Height - bounds.Height) / 2 - bounds.Top,
            VerticalAlignment.Bottom => CanvasFrame.Height - bounds.Bottom,
            _ => 0,
        };
        _guides.Clear();
        if (SelectedItemCount > 1)
        {
            _widgetPropertiesKey = null;
            MoveSelection(group, new Vector(x, y), false);
        }
        else ChangeWidget(entry => entry with
            { CenterX = entry.CenterX + x / CanvasFrame.Width,
                CenterY = entry.CenterY + y / CanvasFrame.Height }, true);
        OverlayCanvas.Focus();
    }

    private void AddWidgetAlignmentControls()
    {
        var buttons = new System.Windows.Controls.Primitives.UniformGrid
        {
            Columns = 3, Margin = new Thickness(0, 0, 0, 8),
        };
        void Add(string chinese, string english, HorizontalAlignment? x, VerticalAlignment? y)
        {
            var button = new Button
            {
                Content = LocalizationManager.Text(chinese, english),
                Style = (Style)FindResource("InspectorAction"),
                Margin = new Thickness(2), Padding = new Thickness(2, 5, 2, 5), FontSize = 11,
            };
            button.Click += (_, _) => AlignSelectedWidget(x, y);
            buttons.Children.Add(button);
        }
        Add("靠左", "Left", HorizontalAlignment.Left, null);
        Add("水平置中", "Centre X", HorizontalAlignment.Center, null);
        Add("靠右", "Right", HorizontalAlignment.Right, null);
        Add("靠上", "Top", null, VerticalAlignment.Top);
        Add("垂直置中", "Centre Y", null, VerticalAlignment.Center);
        Add("靠下", "Bottom", null, VerticalAlignment.Bottom);
        WidgetFieldPanel.Children.Add(buttons);
        var centre = new Button
        {
            Content = LocalizationManager.Text("置中", "Centre"),
            Style = (Style)FindResource("InspectorAction"),
            Margin = new Thickness(2, 0, 2, 8),
        };
        centre.Click += CentreLayer_Click;
        WidgetFieldPanel.Children.Add(centre);
    }
}
