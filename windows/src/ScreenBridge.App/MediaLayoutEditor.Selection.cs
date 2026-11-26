using System.Windows.Shapes;

namespace ScreenBridge.App;

public partial class MediaLayoutEditor
{
    private readonly HashSet<string> _widgetSelection = [];
    private MarqueeSelection? _marqueeSelection;
    private SelectionDrag? _selectionDrag;
    private Rect? _marqueeBox;
    private IEnumerable<MediaWidget> SelectedWidgets => _widgets.Where(widget =>
        _widgetSelection.Contains(widget.Id) || widget.Id == _selectedWidgetId);
    private int SelectedItemCount => _selection.Count + SelectedWidgets.Count();

    private void ClearSelection()
    {
        _selection.Clear();
        _widgetSelection.Clear();
        _selected = null;
        _selectedWidgetId = null;
    }

    private void EndCanvasGesture()
    {
        _drag = null;
        _widgetDrag = null;
        _selectionDrag = null;
        _marqueeSelection = null;
        _marqueeBox = null;
        _widgetPropertiesKey = null;
        _guides.Clear();
        OverlayCanvas.ReleaseMouseCapture();
        Render();
    }

    private void Canvas_LostMouseCapture(object sender, MouseEventArgs eventArgs)
    {
        if (!OverlayCanvas.IsMouseCaptured && (_drag != null || _widgetDrag != null
            || _selectionDrag != null || _marqueeSelection != null)) EndCanvasGesture();
    }

    private void SelectOnlyWidget(MediaWidget widget)
    {
        ClearSelection();
        _widgetSelection.Add(widget.Id);
        _selectedWidgetId = widget.Id;
        _editingBackground = false;
    }

    private void RefreshSelectionPrimary()
    {
        if (_selected != null && _selection.Contains(_selected)) return;
        if (SelectedWidget is MediaWidget primary && _widgetSelection.Contains(primary.Id)) return;
        _selectedWidgetId = SelectedWidgets.LastOrDefault()?.Id;
        _selected = _selectedWidgetId == null ? _selection.LastOrDefault() : null;
    }

    private bool SelectWidget(MediaWidget widget, bool extend, bool preserve = false)
    {
        bool selected = _widgetSelection.Contains(widget.Id) || widget.Id == _selectedWidgetId;
        if (extend && selected)
        {
            _widgetSelection.Remove(widget.Id);
            if (_selectedWidgetId == widget.Id) _selectedWidgetId = null;
            RefreshSelectionPrimary();
            return false;
        }
        if (!extend && !(preserve && selected)) ClearSelection();
        _widgetSelection.Add(widget.Id);
        _selectedWidgetId = widget.Id;
        _selected = null;
        _editingBackground = false;
        return true;
    }

    private bool SelectLayer(EditorLayer layer, bool extend, bool preserve = false)
    {
        if (extend && _selection.Contains(layer))
        {
            _selection.Remove(layer);
            if (_selected == layer) _selected = null;
            RefreshSelectionPrimary();
            return false;
        }
        if (!extend && !(preserve && _selection.Contains(layer))) ClearSelection();
        _selection.Add(layer);
        _selected = layer;
        _editingBackground = layer.Cover;
        _selectedWidgetId = null;
        return true;
    }

    private void StartMarquee(Point point, bool extend)
    {
        if (!extend) ClearSelection();
        point = new Point(Math.Clamp(point.X, 0, CanvasFrame.Width),
            Math.Clamp(point.Y, 0, CanvasFrame.Height));
        _marqueeSelection = new MarqueeSelection(point, _selection.ToArray(),
            SelectedWidgets.Select(widget => widget.Id).ToArray());
        _marqueeBox = null;
        _guides.Clear();
        OverlayCanvas.CaptureMouse();
    }

    private void UpdateMarquee(Point point)
    {
        if (_marqueeSelection is not MarqueeSelection selection) return;
        point = new Point(Math.Clamp(point.X, 0, CanvasFrame.Width),
            Math.Clamp(point.Y, 0, CanvasFrame.Height));
        Rect box = new(selection.Start, point);
        _marqueeBox = box;
        ClearSelection();
        _selection.UnionWith(selection.Layers);
        _widgetSelection.UnionWith(selection.WidgetIds);
        if (box.Width >= 2 || box.Height >= 2)
        {
            _selection.UnionWith(_layers.Where(layer => !layer.Cover && box.IntersectsWith(LayerBounds(layer))));
            _widgetSelection.UnionWith(_widgets.Where(widget => box.IntersectsWith(WidgetBounds(widget)))
                .Select(widget => widget.Id));
        }
        RefreshSelectionPrimary();
        Render();
    }

    private SelectionDrag CaptureSelectionDrag(Point point)
    {
        var layers = _selection.Where(layer => !layer.Cover)
            .Select(layer => new LayerOrigin(layer, layer.CenterX, layer.CenterY)).ToArray();
        MediaWidget[] widgets = SelectedWidgets.ToArray();
        Rect bounds = Rect.Empty;
        foreach (LayerOrigin origin in layers) bounds.Union(LayerBounds(origin.Layer));
        Rect widgetBounds = Rect.Empty;
        foreach (MediaWidget widget in widgets) widgetBounds.Union(WidgetBounds(widget));
        bounds.Union(widgetBounds);
        return new SelectionDrag(point, layers, widgets, bounds, widgetBounds);
    }

    private void MoveSelection(SelectionDrag drag, Vector delta, bool snap)
    {
        if (drag.Bounds.IsEmpty) return;
        _guides.Clear();
        if (snap)
        {
            Rect moving = drag.Bounds;
            moving.Offset(delta.X, delta.Y);
            delta += SnapBounds(moving);
        }
        Vector requested = delta;
        if (!drag.WidgetBounds.IsEmpty)
        {
            if (drag.WidgetBounds.Width <= CanvasFrame.Width)
                delta.X = Math.Clamp(delta.X, -drag.WidgetBounds.Left, CanvasFrame.Width - drag.WidgetBounds.Right);
            if (drag.WidgetBounds.Height <= CanvasFrame.Height)
                delta.Y = Math.Clamp(delta.Y, -drag.WidgetBounds.Top, CanvasFrame.Height - drag.WidgetBounds.Bottom);
        }
        if (Math.Abs(delta.X - requested.X) > 1e-9) _guides.RemoveAll(guide => guide.Vertical);
        if (Math.Abs(delta.Y - requested.Y) > 1e-9) _guides.RemoveAll(guide => !guide.Vertical);
        foreach (LayerOrigin origin in drag.Layers)
        {
            origin.Layer.CenterX = origin.X + delta.X / CanvasFrame.Width;
            origin.Layer.CenterY = origin.Y + delta.Y / CanvasFrame.Height;
        }
        foreach (MediaWidget origin in drag.Widgets)
            ReplaceWidget(origin with { CenterX = origin.CenterX + delta.X / CanvasFrame.Width,
                CenterY = origin.CenterY + delta.Y / CanvasFrame.Height });
        Touch();
        Render();
    }

    private void RenderGroupSelection()
    {
        if (SelectedItemCount > 1)
        {
            Rect box = CaptureSelectionDrag(new Point()).Bounds;
            if (!box.IsEmpty) AddSelectionBox(box, false);
        }
        if (_marqueeBox is Rect marquee) AddSelectionBox(marquee, true);
    }

    private void AddSelectionBox(Rect box, bool filled)
    {
        var border = new Rectangle
        {
            Width = box.Width, Height = box.Height, Stroke = (Brush)FindResource("AccentBrush"),
            StrokeThickness = 1, IsHitTestVisible = false,
            Fill = filled ? new SolidColorBrush(Color.FromArgb(32, 20, 125, 142)) : null,
            StrokeDashArray = filled ? null : new DoubleCollection([4, 3]),
        };
        Canvas.SetLeft(border, box.X);
        Canvas.SetTop(border, box.Y);
        OverlayCanvas.Children.Add(border);
    }

    private bool TryHandleSelectionKey(Key key, ModifierKeys modifiers)
    {
        if (key == Key.A && modifiers == ModifierKeys.Control)
        {
            ClearSelection();
            _selection.UnionWith(_layers);
            _widgetSelection.UnionWith(_widgets.Select(widget => widget.Id));
            RefreshSelectionPrimary();
            Render();
            return true;
        }
        if (key == Key.Escape && modifiers == ModifierKeys.None)
        {
            ClearSelection();
            EndCanvasGesture();
            return true;
        }
        if (SelectedItemCount == 0) return false;
        if (key == Key.Delete && modifiers == ModifierKeys.None)
        {
            string[] ids = SelectedWidgets.Select(widget => widget.Id).ToArray();
            _layers.RemoveAll(_selection.Contains);
            _widgets.RemoveAll(widget => ids.Contains(widget.Id));
            ClearSelection();
            Touch();
            Render();
            return true;
        }
        if (key is not (Key.Left or Key.Right or Key.Up or Key.Down)
            || modifiers is not (ModifierKeys.None or ModifierKeys.Shift)) return false;
        double step = modifiers == ModifierKeys.Shift ? 5 : 1;
        Vector delta = key switch
        {
            Key.Left => new Vector(-step, 0), Key.Right => new Vector(step, 0),
            Key.Up => new Vector(0, -step), _ => new Vector(0, step),
        };
        _widgetPropertiesKey = null;
        MoveSelection(CaptureSelectionDrag(new Point()), delta, false);
        return true;
    }

    private sealed record LayerOrigin(EditorLayer Layer, double X, double Y);
    private sealed record SelectionDrag(Point Start, LayerOrigin[] Layers, MediaWidget[] Widgets,
        Rect Bounds, Rect WidgetBounds);
    private sealed record MarqueeSelection(Point Start, EditorLayer[] Layers, string[] WidgetIds);
}
