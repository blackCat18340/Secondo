using System.Windows.Shapes;

namespace Secondo.App;

/// <summary>
/// Arranges a media panel composition: any number of stickers over an
/// optional covering background, on a canvas shaped like the target device.
/// </summary>
/// <remarks>
/// Opens simple by default: one image filling the panel, which is the common
/// case and should not have to walk through a layer editor. Advanced reveals
/// the canvas, the layer list, and saved layouts. Both are the same layout
/// underneath, so a single image is just a layout with one covering layer.
/// </remarks>
public partial class MediaLayoutEditor : Window
{
    // Used when the panel device has not reported its own screen size yet.
    private const int FallbackShortEdge = 1080;
    private const int FallbackLongEdge = 2400;
    private const double HandleSize = 11;
    private const double MinimumLayerWidth = 0.04;

    /// <summary>How close a drag must come before a guide catches it.</summary>
    private const double SnapPixels = 6;

    /// <summary>How far the rotate grip sits above the selection box.</summary>
    private const double RotateHandleReach = 26;

    /// <summary>Marks the rotate grip among the adorner's shapes.</summary>
    private const string RotateGrip = "rotate";

    // Use the Deck editor's warm selected surface for the layer list.
    private static readonly SolidColorBrush SelectedRowBrush =
        Freeze(new SolidColorBrush(Color.FromRgb(0x3A, 0x35, 0x31)));

    private static SolidColorBrush Freeze(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }

    private readonly MediaLibraryStore _store;
    private readonly MediaLayoutStore _layouts = new();
    private readonly List<EditorLayer> _layers = [];
    private readonly Dictionary<string, MediaLibraryItem> _assets =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly int _shortEdge;
    private readonly int _longEdge;

    // The primary layer drives the handles and the property panel; the
    // rest of the set only moves with it.
    private EditorLayer? _selected;
    private readonly HashSet<EditorLayer> _selection = [];
    private bool _portrait = true;
    private bool _flipped;
    private bool _updatingPicker;
    private bool _draggingFromTray;
    private bool _updatingProperties;
    private string _backgroundColor = "#000000";
    private string? _layoutId;

    private Drag? _drag;
    private readonly List<Guide> _guides = [];

    internal MediaLayoutEditor(
        MediaLibraryStore store,
        MediaLayout layout,
        int deviceWidth,
        int deviceHeight,
        VirtualDeckStorage? editorStorage = null)
    {
        _librarySettings = new(editorStorage ?? new());
        _collapsedCategories = _librarySettings.LoadCollapsedCategories();
        InitializeComponent();
        _store = store;
        bool known = deviceWidth > 0 && deviceHeight > 0;
        _shortEdge = known
            ? Math.Min(deviceWidth, deviceHeight)
            : FallbackShortEdge;
        _longEdge = known
            ? Math.Max(deviceWidth, deviceHeight)
            : FallbackLongEdge;
        ReloadAssets();
        _layoutId = string.IsNullOrWhiteSpace(layout.LayoutId)
            ? null
            : _layouts.Find(layout.LayoutId)?.Id;
        InitializeMonitorEditor();
        Apply(layout);
        RefreshLayoutPicker();
        InitializeWorkspace();
    }

    /// <summary>The composition the caller should store on the panel.</summary>
    internal MediaLayout Result { get; private set; } = new();

    // ---- model <-> editor --------------------------------------------

    private void Apply(MediaLayout layout)
    {
        layout = AsShown(layout);
        _backgroundColor = layout.BackgroundColor;
        CanvasFrame.Background = (Brush)new BrushConverter().ConvertFromString(_backgroundColor)!;
        _portrait = layout.IsPortrait;
        _flipped = layout.IsFlipped;
        _layers.Clear();
        _widgets.Clear();
        _widgets.AddRange(layout.Widgets);
        foreach (MediaLayer layer in layout.Layers)
        {
            _layers.Add(new EditorLayer(_assets[layer.Path], layer));
        }
        SelectOnly(_layers.LastOrDefault());
        _editingBackground = _layers.Count == 0 && _widgets.Count == 0 || _selected?.Cover == true;
        Render();
        InitializeWorkspace();
    }

    /// <summary>
    /// A layout as the canvas shows it: saved value widgets predate fitted
    /// boxes and are fitted as they open, and pictures no longer in the
    /// library are left out. Comparing against this is what keeps simply
    /// opening a saved layout from reading as a change.
    /// </summary>
    private MediaLayout AsShown(MediaLayout layout)
    {
        double edgeOverWidth = (double)_shortEdge / (layout.IsPortrait ? _shortEdge : _longEdge);
        return layout with
        {
            Widgets = [.. layout.Widgets.Select(widget => MediaWidgetGeometry.FitValue(widget, edgeOverWidth))],
            Layers = [.. layout.Layers.Where(layer => _assets.ContainsKey(layer.Path))],
        };
    }

    private MediaLayout Current()
    {
        return new MediaLayout
        {
            Orientation = MediaLayout.ComposeOrientation(_portrait, _flipped),
            LayoutId = _layoutId ?? string.Empty,
            BackgroundColor = _backgroundColor,
            Layers = _layers.Select(layer => layer.ToModel()).ToArray(),
            Widgets = _widgets.ToArray(),
        };
    }

    /// <summary>
    /// Whether the canvas has moved away from the saved layout it came from.
    /// Compared rather than tracked: selecting something, dragging it back
    /// or opening a setting without changing it is not a change, and a
    /// panel's copy may have drifted from the layout before the editor opened.
    /// </summary>
    private bool DiffersFromSaved =>
        _layoutId != null
        && _layouts.Find(_layoutId) is SavedMediaLayout saved
        && !AsShown(saved.Layout).SameContent(Current());

    /// <summary>
    /// Collapses the selection onto one layer, or clears it. Keeping this in
    /// one place stops the set and the primary from drifting apart.
    /// </summary>
    private void SelectOnly(EditorLayer? layer)
    {
        ClearSelection();
        _selected = layer;
        // Nothing selected is not the background. Leaving the flag set meant
        // that after letting go of a cover layer the next picture dropped in
        // silently replaced the background instead of becoming a layer; the
        // Elements button used to clear it, which only hid this.
        _editingBackground = layer?.Cover == true;
        if (layer != null)
        {
            _selection.Add(layer);
        }
    }

    // ---- canvas geometry ---------------------------------------------

    private int CanvasPixelWidth => _portrait ? _shortEdge : _longEdge;

    private int CanvasPixelHeight => _portrait ? _longEdge : _shortEdge;

    /// <summary>
    /// Layer widths are a share of this. It is the same number in either
    /// orientation, so turning the canvas never resizes a sticker.
    /// </summary>
    private int CanvasShortEdge => _shortEdge;

    private void SizeCanvas()
    {
        LayerRail.MaxHeight = Math.Min(580, Math.Max(160, EditorWorkspace.ActualHeight - 48));
        double availableWidth = Math.Max(80, StageViewport.ActualWidth - 40);
        double availableHeight = Math.Max(80, StageViewport.ActualHeight - 40);
        double scale = Math.Min(
            availableWidth / CanvasPixelWidth,
            availableHeight / CanvasPixelHeight);
        double width = Math.Round(CanvasPixelWidth * scale * _canvasZoom);
        double height = Math.Round(CanvasPixelHeight * scale * _canvasZoom);
        CanvasWorkspace.Width = Math.Max(width + 40,
            CanvasScroller.ViewportWidth > 0 ? CanvasScroller.ViewportWidth : StageViewport.ActualWidth);
        CanvasWorkspace.Height = Math.Max(height + 40,
            CanvasScroller.ViewportHeight > 0 ? CanvasScroller.ViewportHeight : StageViewport.ActualHeight);
        CanvasHost.Width = width;
        CanvasHost.Height = height;
        CanvasFrame.Width = width;
        CanvasFrame.Height = height;
        OverlayCanvas.Width = width;
        OverlayCanvas.Height = height;
        // Nothing on the canvas until the view is off 100%, then the same
        // quiet link back to it that the deck editor has.
        bool resting = Math.Abs(_canvasZoom - 1) < 0.001;
        ZoomResetButton.Visibility = resting ? Visibility.Collapsed : Visibility.Visible;
        ZoomResetButton.Content = string.Create(CultureInfo.InvariantCulture, $"{_canvasZoom * 100:0}%");
    }

    /// <summary>
    /// The layer's box in canvas units. Height follows the asset's own
    /// proportions, so a layer can never be squashed by the canvas shape.
    /// </summary>
    private Rect BoxOf(EditorLayer layer)
    {
        if (layer.Cover)
        {
            return new Rect(0, 0, 1, 1);
        }
        double pixels = layer.Width * CanvasShortEdge;
        double width = pixels / CanvasPixelWidth;
        double height = pixels / layer.Asset.AspectRatio / CanvasPixelHeight;
        return new Rect(
            layer.CenterX - width / 2,
            layer.CenterY - height / 2,
            width,
            height);
    }

    // ---- rendering ----------------------------------------------------

    private void Render()
    {
        SizeCanvas();
        LayerCanvas.Children.Clear();
        OverlayCanvas.Children.Clear();
        double width = CanvasFrame.Width;
        double height = CanvasFrame.Height;
        foreach (EditorLayer layer in _layers)
        {
            Rect box = BoxOf(layer);
            // A covering layer is scaled and offset explicitly rather than
            // through Stretch, because Stretch always centres and would hide
            // the focal point the user drags.
            Rect painted = layer.Cover
                ? CoverRect(layer, width, height)
                : new Rect(
                    box.X * width,
                    box.Y * height,
                    Math.Max(1, box.Width * width),
                    Math.Max(1, box.Height * height));
            var image = new Image
            {
                Source = layer.Asset.Picture,
                Stretch = Stretch.Fill,
                Width = Math.Max(1, painted.Width),
                Height = Math.Max(1, painted.Height),
                Tag = layer,
            };
            RenderOptions.SetBitmapScalingMode(
                image,
                BitmapScalingMode.HighQuality);
            image.Opacity = layer.Opacity;
            if (layer.Rotation != 0)
            {
                image.RenderTransformOrigin = new Point(0.5, 0.5);
                image.RenderTransform = new RotateTransform(layer.Rotation);
            }
            Canvas.SetLeft(image, painted.X);
            Canvas.SetTop(image, painted.Y);
            LayerCanvas.Children.Add(image);
            if (layer.Asset.Thumbnail == null)
            {
                LayerCanvas.Children.Add(CreateVideoBadge(box, width, height));
            }
        }
        RenderWidgets(width, height);
        foreach (EditorLayer layer in _selection)
        {
            AddSelectionAdorner(
                layer,
                BoxOf(layer),
                width,
                height,
                ReferenceEquals(layer, _selected) && SelectedItemCount == 1);
        }
        foreach (Guide guide in _guides)
        {
            AddGuide(guide, width, height);
        }
        RenderWidgetSelection(width, height);
        RenderGroupSelection();
        RenderLayerList();
        RenderWidgetList();
        RenderProperties();
        RenderWidgetProperties();
        RenderBackgroundTools();
        // Only meaningful against a loaded layout. Without one there is
        // nothing to be unsaved from, and saying so implied the panel would
        // lose the composition, which it never does.
        // ponytail: serialises both layouts on every render, cache the saved
        // one's fingerprint if drags ever stutter.
        DirtyText.Text = DiffersFromSaved
            ? LocalizationManager.Text(
                "· 與已儲存的版面不同",
                "· differs from the saved layout")
            : string.Empty;
        UpdateLayoutButton.Visibility = DirtyText.Text.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    }

    private Border CreateVideoBadge(Rect box, double width, double height)
    {
        // A video has no still to show, so the box is labelled instead.
        var badge = new Border
        {
            Width = Math.Max(1, box.Width * width),
            Height = Math.Max(1, box.Height * height),
            Background = new SolidColorBrush(Color.FromArgb(0x66, 0, 0, 0)),
            BorderBrush = (Brush)FindResource("BorderBrush"),
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                FontFamily = new FontFamily("Segoe Fluent Icons"),
                FontSize = 18,
                Foreground = (Brush)FindResource("MutedTextBrush"),
                Text = "",
            },
        };
        Canvas.SetLeft(badge, box.X * width);
        Canvas.SetTop(badge, box.Y * height);
        return badge;
    }

    /// <summary>
    /// A dashed line showing what the dragged layer just snapped to.
    /// </summary>
    private void AddGuide(Guide guide, double width, double height)
    {
        var line = new Rectangle
        {
            Fill = (Brush)FindResource("AccentBrush"),
            IsHitTestVisible = false,
            Width = guide.Vertical ? 1 : width,
            Height = guide.Vertical ? height : 1,
        };
        Canvas.SetLeft(line, guide.Vertical ? guide.Offset * width : 0);
        Canvas.SetTop(line, guide.Vertical ? 0 : guide.Offset * height);
        OverlayCanvas.Children.Add(line);
    }

    private void AddSelectionAdorner(
        EditorLayer layer,
        Rect box,
        double width,
        double height,
        bool primary)
    {
        var accent = (Brush)FindResource("AccentBrush");
        double rotation = layer.Rotation;
        Point centre = new(
            (box.X + box.Width / 2) * width,
            (box.Y + box.Height / 2) * height);
        var outline = new Rectangle
        {
            Width = Math.Max(1, box.Width * width),
            Height = Math.Max(1, box.Height * height),
            Stroke = accent,
            StrokeThickness = primary ? 1.5 : 1,
            StrokeDashArray = primary ? null : [3, 3],
            IsHitTestVisible = false,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new RotateTransform(rotation),
        };
        Canvas.SetLeft(outline, box.X * width);
        Canvas.SetTop(outline, box.Y * height);
        OverlayCanvas.Children.Add(outline);
        if (!primary || layer.Cover)
        {
            // Only the primary layer is resizable, and a covering layer has
            // no free geometry at all.
            return;
        }
        foreach (Corner corner in Enum.GetValues<Corner>())
        {
            bool east = corner is Corner.NorthEast or Corner.SouthEast;
            bool south = corner is Corner.SouthWest or Corner.SouthEast;
            Point at = Rotate(
                new Point(
                    (box.X + (east ? box.Width : 0)) * width,
                    (box.Y + (south ? box.Height : 0)) * height),
                centre,
                rotation);
            var handle = new Rectangle
            {
                Width = HandleSize,
                Height = HandleSize,
                RadiusX = 3,
                RadiusY = 3,
                Fill = (Brush)FindResource("TextBrush"),
                Stroke = accent,
                StrokeThickness = 1.5,
                Cursor = east == south
                    ? Cursors.SizeNWSE
                    : Cursors.SizeNESW,
                Tag = corner,
            };
            Canvas.SetLeft(handle, at.X - HandleSize / 2);
            Canvas.SetTop(handle, at.Y - HandleSize / 2);
            OverlayCanvas.Children.Add(handle);
        }

        // The rotate grip rides above the top edge and turns with the box,
        // so the gesture is the same one every image editor uses.
        Point top = Rotate(
            new Point(centre.X, box.Y * height - RotateHandleReach),
            centre,
            rotation);
        Point anchor = Rotate(
            new Point(centre.X, box.Y * height),
            centre,
            rotation);
        var stem = new System.Windows.Shapes.Line
        {
            X1 = anchor.X,
            Y1 = anchor.Y,
            X2 = top.X,
            Y2 = top.Y,
            Stroke = accent,
            StrokeThickness = 1,
            IsHitTestVisible = false,
        };
        OverlayCanvas.Children.Add(stem);
        var grip = new Ellipse
        {
            Width = HandleSize + 1,
            Height = HandleSize + 1,
            Fill = (Brush)FindResource("TextBrush"),
            Stroke = accent,
            StrokeThickness = 1.5,
            Cursor = Cursors.Hand,
            ToolTip = LocalizationManager.Text(
                "拖曳旋轉，按住 Shift 以 15° 為單位",
                "Drag to rotate; hold Shift for 15° steps"),
            Tag = RotateGrip,
        };
        Canvas.SetLeft(grip, top.X - (HandleSize + 1) / 2);
        Canvas.SetTop(grip, top.Y - (HandleSize + 1) / 2);
        OverlayCanvas.Children.Add(grip);
    }

    /// <summary>
    /// How a covering layer fills the canvas. WPF has a direct equivalent
    /// for each of the three modes.
    /// </summary>
    /// <summary>
    /// Where a covering layer actually paints, in canvas pixels. This is the
    /// same arithmetic the receiver applies, so the preview and the panel
    /// agree on what the crop keeps in view.
    /// </summary>
    private Rect CoverRect(EditorLayer layer, double width, double height)
    {
        double ratio = layer.Asset.AspectRatio;
        double scaleX;
        double scaleY;
        if (layer.Fit == "fill")
        {
            scaleX = width;
            scaleY = height;
        }
        else
        {
            double byWidth = width;
            double byHeight = height * ratio;
            double painted = layer.Fit == "fit"
                ? Math.Min(byWidth, byHeight)
                : Math.Max(byWidth, byHeight);
            scaleX = painted;
            scaleY = painted / ratio;
        }
        return new Rect(
            (width - scaleX) * layer.CenterX,
            (height - scaleY) * layer.CenterY,
            scaleX,
            scaleY);
    }

    /// <summary>Turns a point about a centre, in degrees clockwise.</summary>
    private static Point Rotate(Point point, Point centre, double degrees)
    {
        if (degrees == 0)
        {
            return point;
        }
        double radians = degrees * Math.PI / 180;
        double sin = Math.Sin(radians);
        double cos = Math.Cos(radians);
        double dx = point.X - centre.X;
        double dy = point.Y - centre.Y;
        return new Point(
            centre.X + dx * cos - dy * sin,
            centre.Y + dx * sin + dy * cos);
    }

    private void RenderLayerList()
    {
        LayerListPanel.Children.Clear();
        if (_layers.Count == 0 && _widgets.Count == 0)
        {
            LayerListPanel.Children.Add(new TextBlock
            {
                Margin = new Thickness(8, 14, 8, 8),
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)FindResource("MutedTextBrush"),
                FontSize = 12,
                Text = LocalizationManager.Text(
                    "還沒有圖層。從素材庫加入。",
                    "No layers yet. Add one from the library."),
            });
            return;
        }
        // Topmost first, matching how they overlap on screen.
        foreach (EditorLayer layer in Enumerable.Reverse(_layers))
        {
            LayerListPanel.Children.Add(CreateLayerRow(layer));
        }
    }

    private Border CreateLayerRow(EditorLayer layer)
    {
        bool selected = _selection.Contains(layer);
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = new GridLength(38),
        });
        row.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = new GridLength(1, GridUnitType.Star),
        });
        row.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = GridLength.Auto,
        });

        var thumb = new Border
        {
            Width = 34,
            Height = 28,
            CornerRadius = new CornerRadius(5),
            Background = (Brush)FindResource("CardBrush"),
            BorderBrush = (Brush)FindResource("BorderBrush"),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = new Image
            {
                Source = layer.Asset.Thumbnail,
                Stretch = Stretch.UniformToFill,
            },
        };
        row.Children.Add(thumb);

        var text = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
        };
        text.Children.Add(new TextBlock
        {
            Foreground = (Brush)FindResource("TextBrush"),
            FontSize = 12.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Text = layer.Asset.DisplayName,
        });
        text.Children.Add(new TextBlock
        {
            Foreground = (Brush)FindResource("MutedTextBrush"),
            FontSize = 11,
            Text = layer.Cover
                ? LocalizationManager.Text("鋪滿", "Cover")
                : string.Create(
                    CultureInfo.CurrentCulture,
                    $"{layer.Width * 100:F0}%"),
        });
        Grid.SetColumn(text, 1);
        row.Children.Add(text);

        // Keep selection and the destructive row tools as separate controls.
        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
        content.ColumnDefinitions.Add(new ColumnDefinition());
        row.Children.Remove(thumb);
        row.Children.Remove(text);
        content.Children.Add(thumb);
        content.Children.Add(text);
        var select = new Button
        {
            Content = content, Padding = new Thickness(0), Margin = new Thickness(0), MinHeight = 36, Tag = "layer-select",
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Style = (Style)FindResource("EditorLibraryRow"),
        };
        System.Windows.Automation.AutomationProperties.SetName(select, layer.Asset.DisplayName);
        System.Windows.Automation.AutomationProperties.SetItemStatus(select,
            selected ? LocalizationManager.Text("已選取", "Selected") : string.Empty);
        Grid.SetColumnSpan(select, 2);
        row.Children.Add(select);

        var tools = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        tools.Children.Add(CreateRowTool("", "上移", "Move up", layer, 1));
        tools.Children.Add(
            CreateRowTool("", "下移", "Move down", layer, -1));
        tools.Children.Add(
            CreateRowTool("", "移除", "Remove", layer, 0));
        Grid.SetColumn(tools, 2);
        row.Children.Add(tools);

        var container = new Border
        {
            Margin = new Thickness(0, 1, 0, 1),
            Padding = new Thickness(8, 7, 6, 7),
            CornerRadius = new CornerRadius(7),
            Background = selected
                ? SelectedRowBrush
                : Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            Tag = layer,
            Child = row,
        };
        select.Click += (_, eventArgs) =>
        {
            eventArgs.Handled = true;
            SelectLayer(layer, (Keyboard.Modifiers & ModifierKeys.Control) != 0);
            Render();
            FocusLayerRow(layer);
        };
        container.MouseLeftButtonUp += (_, eventArgs) =>
        {
            eventArgs.Handled = true;
            OverlayCanvas.Focus();
            SelectLayer(layer, (Keyboard.Modifiers & ModifierKeys.Control) != 0);
            Render();
        };
        return container;
    }

    private void FocusLayerRow(object tag)
    {
        if (LayerListPanel.Children.OfType<Border>().FirstOrDefault(row => Equals(row.Tag, tag))?.Child is Panel panel)
            panel.Children.OfType<Button>().FirstOrDefault(button => Equals(button.Tag, "layer-select"))?.Focus();
    }

    private Button CreateRowTool(
        string glyph,
        string chinese,
        string english,
        EditorLayer layer,
        int direction)
    {
        var button = new Button
        {
            Width = 24,
            Height = 24,
            Padding = new Thickness(0),
            Style = (Style)FindResource("IconButton"),
            ToolTip = LocalizationManager.Text(chinese, english),
            Content = new TextBlock
            {
                FontFamily = new FontFamily("Segoe Fluent Icons"),
                FontSize = 10,
                Text = glyph,
            },
        };
        button.Click += (_, eventArgs) =>
        {
            eventArgs.Handled = true;
            int index = _layers.IndexOf(layer);
            if (direction == 0)
            {
                _layers.RemoveAt(index);
                _selection.Remove(layer);
                if (ReferenceEquals(_selected, layer))
                {
                    _selected = null;
                }
                RefreshSelectionPrimary();
            }
            else
            {
                int target = index + direction;
                if (target < 0 || target >= _layers.Count)
                {
                    return;
                }
                _layers.RemoveAt(index);
                _layers.Insert(target, layer);
                SelectLayer(layer, false, true);
            }
            Render();
        };
        return button;
    }

    private void RenderProperties()
    {
        bool has = _selected != null;
        CentreButton.IsEnabled = has && _selected?.Cover == false;
        CoverButton.IsEnabled = has;
        OpacitySlider.IsEnabled = has;
        _updatingProperties = true;
        try
        {
            OpacitySlider.Value = _selected?.Opacity ?? 1;
        }
        finally
        {
            _updatingProperties = false;
        }
        OpacityValueText.Text = has
            ? string.Create(
                CultureInfo.CurrentCulture,
                $"{(_selected?.Opacity ?? 1) * 100:F0}%")
            : "—";
    }

    private void OpacitySlider_ValueChanged(
        object sender,
        RoutedPropertyChangedEventArgs<double> eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_updatingProperties || _selected == null)
        {
            return;
        }
        // Every selected layer follows, so fading a group needs one drag.
        foreach (EditorLayer layer in _selection)
        {
            layer.Opacity = OpacitySlider.Value;
        }
        Render();
    }

    // ---- canvas interaction -------------------------------------------

    private void Canvas_MouseLeftButtonDown(
        object sender,
        MouseButtonEventArgs eventArgs)
    {
        OverlayCanvas.Focus();
        Point point = eventArgs.GetPosition(OverlayCanvas);
        // What sits on the wallpaper is reached through it: a widget or a
        // picture under the pointer is picked even while the wallpaper is
        // the selection, rather than the click dragging the wallpaper.
        if (TryStartWidgetDrag(point, eventArgs))
        {
            return;
        }
        if (_editingBackground && HitTest(point) is not { Cover: false })
        {
            if (BackgroundLayer is EditorLayer simple && simple.Fit != "fill")
            {
                _drag = new Drag(simple, null, point, BoxOf(simple));
                OverlayCanvas.CaptureMouse();
            }
            eventArgs.Handled = true;
            return;
        }
        bool extend = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        if (eventArgs.OriginalSource is Ellipse { Tag: RotateGrip }
            && _selected is { Cover: false })
        {
            _drag = new Drag(_selected, null, point, BoxOf(_selected))
            {
                Rotating = true,
            };
        }
        else if (eventArgs.OriginalSource is Rectangle { Tag: Corner corner }
            && _selected is { Cover: false })
        {
            _drag = new Drag(_selected, corner, point, BoxOf(_selected));
        }
        else
        {
            EditorLayer? hit = HitTest(point);
            if (hit == null || hit.Cover)
            {
                StartMarquee(point, extend);
                Render();
                eventArgs.Handled = true;
                return;
            }
            if (!SelectLayer(hit, extend, true))
            {
                Render();
                eventArgs.Handled = true;
                return;
            }
            if (SelectedItemCount > 1 && !hit.Cover)
            {
                _selectionDrag = CaptureSelectionDrag(point);
            }
            else
            {
                _drag = new Drag(hit, null, point, BoxOf(hit));
                _drag.Origins.AddRange(_selection.Select(layer => (layer, layer.CenterX, layer.CenterY)));
            }
        }
        OverlayCanvas.CaptureMouse();
        Render();
        eventArgs.Handled = true;
    }

    private EditorLayer? HitTest(Point point)
    {
        double width = CanvasFrame.Width;
        double height = CanvasFrame.Height;
        // Topmost wins, so search the list backwards.
        for (int index = _layers.Count - 1; index >= 0; index--)
        {
            EditorLayer layer = _layers[index];
            Rect box = BoxOf(layer);
            var pixels = new Rect(
                box.X * width,
                box.Y * height,
                box.Width * width,
                box.Height * height);
            // Undo the layer's rotation instead of rotating the rectangle,
            // so the test stays a plain bounds check.
            Point local = Rotate(
                point,
                new Point(
                    pixels.X + pixels.Width / 2,
                    pixels.Y + pixels.Height / 2),
                -layer.Rotation);
            if (pixels.Contains(local))
            {
                return layer;
            }
        }
        return null;
    }

    private void Canvas_MouseMove(object sender, MouseEventArgs eventArgs)
    {
        if (_marqueeSelection != null)
        {
            if (eventArgs.LeftButton == MouseButtonState.Pressed)
                UpdateMarquee(eventArgs.GetPosition(OverlayCanvas));
            else EndCanvasGesture();
            return;
        }
        if (_selectionDrag is SelectionDrag selectionDrag)
        {
            if (eventArgs.LeftButton == MouseButtonState.Pressed)
                MoveSelection(selectionDrag, eventArgs.GetPosition(OverlayCanvas) - selectionDrag.Start, true);
            else EndCanvasGesture();
            return;
        }
        if (TryMoveWidget(eventArgs))
        {
            return;
        }
        if (_drag == null || eventArgs.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }
        Point point = eventArgs.GetPosition(OverlayCanvas);
        double dx = (point.X - _drag.Start.X) / CanvasFrame.Width;
        double dy = (point.Y - _drag.Start.Y) / CanvasFrame.Height;
        EditorLayer layer = _drag.Layer;
        _guides.Clear();
        if (_editingBackground)
        {
            // Track the pointer one to one. How far the focal point has to
            // move for a given drag depends on the free travel, and its sign
            // flips between cropping and letterboxing, so both come out of
            // the painted rectangle rather than being assumed.
            Rect painted = CoverRect(layer, CanvasFrame.Width, CanvasFrame.Height);
            double freeX = CanvasFrame.Width - painted.Width;
            double freeY = CanvasFrame.Height - painted.Height;
            if (Math.Abs(freeX) > 0.5)
            {
                layer.CenterX = Math.Clamp(
                    (painted.X + dx * CanvasFrame.Width) / freeX,
                    0,
                    1);
            }
            if (Math.Abs(freeY) > 0.5)
            {
                layer.CenterY = Math.Clamp(
                    (painted.Y + dy * CanvasFrame.Height) / freeY,
                    0,
                    1);
            }
            _drag = new Drag(
                layer,
                null,
                eventArgs.GetPosition(OverlayCanvas),
                BoxOf(layer));
            Render();
            return;
        }
        if (_drag.Rotating)
        {
            Rect box = BoxOf(layer);
            var centre = new Point(
                (box.X + box.Width / 2) * CanvasFrame.Width,
                (box.Y + box.Height / 2) * CanvasFrame.Height);
            // The grip starts above the centre, which is -90 degrees on
            // screen, so that offset comes back out here.
            double degrees = Math.Atan2(
                point.Y - centre.Y,
                point.X - centre.X) * 180 / Math.PI + 90;
            degrees = (Keyboard.Modifiers & ModifierKeys.Shift) != 0
                ? Math.Round(degrees / 15) * 15
                : SnapToRightAngle(degrees);
            foreach (EditorLayer selected in _selection)
            {
                if (!selected.Cover)
                {
                    selected.Rotation =
                        MediaLayoutRules.Rotation(degrees);
                }
            }
            Render();
            return;
        }
        if (_drag.Corner == null)
        {
            if (layer.Cover)
            {
                return;
            }
            // Snap the layer being dragged, then move the rest of the
            // selection by the same corrected amount so the group holds its
            // relative arrangement.
            (double snappedX, double snappedY) = Snap(
                layer,
                _drag.OriginCenterX + dx,
                _drag.OriginCenterY + dy);
            double shiftX = snappedX - _drag.OriginCenterX;
            double shiftY = snappedY - _drag.OriginCenterY;
            foreach ((EditorLayer other, double originX, double originY)
                     in _drag.Origins)
            {
                if (other.Cover)
                {
                    continue;
                }
                other.CenterX = originX + shiftX;
                other.CenterY = originY + shiftY;
            }
        }
        else
        {
            // Resizing pins the opposite corner and derives the height, so
            // the sticker keeps its shape no matter how it is dragged.
            bool east = _drag.Corner
                is Corner.NorthEast or Corner.SouthEast;
            bool south = _drag.Corner
                is Corner.SouthWest or Corner.SouthEast;
            double width = Math.Clamp(
                east ? _drag.Box.Width + dx : _drag.Box.Width - dx,
                MinimumLayerWidth,
                4.0);
            double height = width
                * CanvasPixelWidth
                / layer.Asset.AspectRatio
                / CanvasPixelHeight;
            layer.Width = width * CanvasPixelWidth / CanvasShortEdge;
            layer.CenterX = east
                ? _drag.Box.X + width / 2
                : _drag.Box.X + _drag.Box.Width - width / 2;
            layer.CenterY = south
                ? _drag.Box.Y + height / 2
                : _drag.Box.Y + _drag.Box.Height - height / 2;
        }
        Render();
    }

    /// <summary>
    /// Quarter turns are what people actually want, so they get a little
    /// pull. Everything else stays exactly where the pointer is.
    /// </summary>
    private static double SnapToRightAngle(double degrees)
    {
        double wrapped = MediaLayoutRules.Rotation(degrees);
        double nearest = Math.Round(wrapped / 90) * 90;
        return Math.Abs(wrapped - nearest) <= 3 ? nearest : wrapped;
    }

    private (double X, double Y) Snap(
        EditorLayer moving,
        double centerX,
        double centerY)
    {
        Rect bounds = LayerBounds(moving);
        bounds.Offset((centerX - moving.CenterX) * CanvasFrame.Width,
            (centerY - moving.CenterY) * CanvasFrame.Height);
        Vector offset = SnapBounds(bounds, movingLayer: moving);
        return (centerX + offset.X / CanvasFrame.Width, centerY + offset.Y / CanvasFrame.Height);
    }

    private void Canvas_MouseLeftButtonUp(
        object sender,
        MouseButtonEventArgs eventArgs)
    {
        _ = eventArgs;
        EndCanvasGesture();
    }

    private void Window_PreviewKeyDown(
        object sender,
        KeyEventArgs eventArgs)
    {
        if (PresetOverlay.Visibility == Visibility.Visible)
        {
            if (eventArgs.Key == Key.Escape) ClosePresets_Click(this, eventArgs);
            return;
        }
        if (PanelSettingsOverlay.Visibility == Visibility.Visible)
        {
            if (eventArgs.Key == Key.Escape)
            {
                if (PanelBackgroundPopup.IsOpen)
                {
                    PanelBackgroundPopup.IsOpen = false;
                    PanelBackgroundSwatchButton.Focus();
                    eventArgs.Handled = true;
                }
                else ClosePanelSettings_Click(this, eventArgs);
            }
            return;
        }
        if (TryHandleCanvasZoom(eventArgs.Key, Keyboard.Modifiers))
        {
            eventArgs.Handled = true;
            return;
        }
        if (TryHandleWidgetClipboard(eventArgs.Key, Keyboard.Modifiers, eventArgs.OriginalSource))
        {
            eventArgs.Handled = true;
            return;
        }
        if (IsWidgetTextInput(eventArgs.OriginalSource) || IsWidgetTextInput(Keyboard.FocusedElement))
        {
            return;
        }
        if (TryHandleSelectionKey(eventArgs.Key, Keyboard.Modifiers)) eventArgs.Handled = true;
    }

    // ---- toolbar ------------------------------------------------------

    private void OrientationButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        eventArgs.Handled = true;
        bool portrait = ReferenceEquals(sender, PortraitButton);
        if (_portrait == portrait)
        {
            return;
        }
        _portrait = portrait;
        Render();
    }

    private void FlipButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        eventArgs.Handled = true;
        _flipped = !_flipped;
        Render();
    }

    private void CentreLayer_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        eventArgs.Handled = true;
        if (SelectedWidget != null || SelectedItemCount > 1)
        {
            AlignSelectedWidget(HorizontalAlignment.Center, VerticalAlignment.Center);
            return;
        }
        if (_selected == null)
        {
            return;
        }
        _selected.CenterX = 0.5;
        _selected.CenterY = 0.5;
        Render();
    }

    private void CoverLayer_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        eventArgs.Handled = true;
        if (_selected == null)
        {
            return;
        }
        if (!_selected.Cover)
            foreach (EditorLayer other in _layers.Where(layer => layer.Cover)) other.Cover = false;
        _selected.Cover = !_selected.Cover;
        _editingBackground = _selected.Cover;
        if (!_selected.Cover)
        {
            _selected.CenterX = 0.5;
            _selected.CenterY = 0.5;
            _selected.Width = 0.6;
        }
        Render();
    }

    private void StageHost_SizeChanged(
        object sender,
        SizeChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        Render();
    }

    protected override void OnSourceInitialized(EventArgs eventArgs)
    {
        base.OnSourceInitialized(eventArgs);
        DarkWindowChrome.Apply(this);
    }
}

internal enum Corner
{
    NorthWest,
    NorthEast,
    SouthWest,
    SouthEast,
}

/// <summary>Mutable working copy of a layer while the editor is open.</summary>
internal sealed class EditorLayer
{
    internal EditorLayer(MediaLibraryItem asset, MediaLayer layer)
    {
        Asset = asset;
        CenterX = layer.CenterX;
        CenterY = layer.CenterY;
        Width = layer.Width;
        Cover = layer.Cover;
        Fit = layer.Fit;
        Opacity = layer.Opacity;
        Rotation = layer.Rotation;
    }

    internal MediaLibraryItem Asset { get; }

    internal double CenterX { get; set; }

    internal double CenterY { get; set; }

    internal double Width { get; set; }

    internal bool Cover { get; set; }

    internal string Fit { get; set; } = "fit";

    internal double Opacity { get; set; }

    internal double Rotation { get; set; }

    internal MediaLayer ToModel()
    {
        return new MediaLayer
        {
            Path = Asset.Path,
            CenterX = CenterX,
            CenterY = CenterY,
            Width = Width,
            Cover = Cover,
            Fit = Fit,
            Opacity = Opacity,
            Rotation = Rotation,
        };
    }
}

internal sealed record Drag(
    EditorLayer Layer,
    Corner? Corner,
    Point Start,
    Rect Box)
{
    internal double OriginCenterX { get; } = Layer.CenterX;

    internal double OriginCenterY { get; } = Layer.CenterY;

    /// <summary>Every moving layer and where it started.</summary>
    internal List<(EditorLayer Layer, double X, double Y)> Origins { get; } =
        [];

    /// <summary>Set when the grab started on the rotate grip.</summary>
    internal bool Rotating { get; init; }
}

/// <summary>An alignment line the drag snapped to.</summary>
internal readonly record struct Guide(bool Vertical, double Offset);
