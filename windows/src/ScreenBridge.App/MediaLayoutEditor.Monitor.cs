using System.Windows.Shapes;
using ScreenBridge.Monitoring;

namespace ScreenBridge.App;

public partial class MediaLayoutEditor
{
    private readonly List<MediaWidget> _widgets = [];
    private readonly CancellationTokenSource _monitorLifetime = new();
    private IReadOnlyDictionary<string, double> _previewMetrics =
        new Dictionary<string, double>();
    private readonly Dictionary<string, Queue<double>> _previewHistory = new();
    private string? _selectedWidgetId;
    private string? _widgetPropertiesKey;
    private WidgetDrag? _widgetDrag;
    private readonly VirtualDeckComponentStore _librarySettings;
    private readonly HashSet<string> _collapsedCategories;
    private bool _restoringLibrary = true;
    private bool _monitorPreviewStarted;

    private MediaWidget? SelectedWidget =>
        _widgets.FirstOrDefault(widget => widget.Id == _selectedWidgetId);

    private static MonitorChoice[] WidgetKinds =>
    [
        Choice("value", "數值", "Value"),
        Choice("ring", "圓環", "Ring"),
        Choice("dual-ring", "雙環", "Dual ring"),
        Choice("arc", "半圓弧", "Arc"),
        Choice("bar", "進度條", "Progress bar"),
        Choice("chart", "曲線圖", "Chart"),
        Choice("text", "文字", "Text"),
    ];

    private static MonitorChoice[] MetricChoices =>
    [
        Choice("cpu.usage", "CPU 使用率", "CPU Usage"),
        Choice("cpu.temperature", "CPU 溫度", "CPU Temperature"),
        Choice("cpu.power", "CPU 功耗", "CPU Power", 250),
        Choice("cpu.clock", "CPU 時脈", "CPU Clock", 6000),
        Choice("gpu.usage", "GPU 使用率", "GPU Usage"),
        Choice("gpu.temperature", "GPU 溫度", "GPU Temperature"),
        Choice("gpu.power", "GPU 功耗", "GPU Power", 600),
        Choice("gpu.clock", "GPU 時脈", "GPU Clock", 3500),
        Choice("gpu.memory.usage", "顯示記憶體使用率", "VRAM Usage"),
        Choice("memory.usage", "記憶體使用率", "Memory Usage"),
        Choice("memory.used", "已用記憶體", "Memory Used", 64),
        Choice("memory.available", "可用記憶體", "Memory Available", 64),
        Choice("storage.temperature", "儲存裝置溫度", "Storage Temperature"),
        Choice("storage.usage", "儲存空間使用率", "Storage Usage"),
        Choice("network.download", "網路下載", "Network Download", 1000),
        Choice("network.upload", "網路上傳", "Network Upload", 1000),
        Choice("battery.level", "電池電量", "Battery Level"),
    ];

    /// <summary>How a widget is drawn, from MediaWidgetStyle.Looks.</summary>
    private static MonitorChoice[] LookChoices =>
    [
        Choice("instrument", "儀表", "Instrument"),
        Choice("matrix", "LED 點陣", "LED matrix"),
        Choice("minimal", "極簡", "Minimal"),
        Choice("analog", "指針", "Analog"),
        Choice("segment", "七段顯示", "Seven-segment"),
        Choice("terminal", "終端機", "Terminal"),
    ];

    private static MonitorChoice Choice(
        string key, string chinese, string english, double maximum = 100)
    {
        return new MonitorChoice(key,
            LocalizationManager.Text(chinese, english), maximum);
    }

    private void InitializeMonitorEditor()
    {
        LayerCategory.SetResourceReference(HeaderedContentControl.HeaderProperty, "MediaLayout.Layers");
        MediaCategory.Header = LocalizationManager.Text("媒體", "Media");
        WidgetCategory.Header = LocalizationManager.Text("監控元件", "Widgets");
        foreach (MonitorChoice kind in WidgetKinds)
        {
            MonitorTrayPanel.Children.Add(CreateWidgetLibraryRow(kind));
        }
        Closed += (_, _) => _monitorLifetime.Cancel();
        LayerCategory.IsExpanded = !_collapsedCategories.Contains("media.layers");
        MediaCategory.IsExpanded = !_collapsedCategories.Contains("media.assets");
        WidgetCategory.IsExpanded = !_collapsedCategories.Contains("media.widgets");
        _restoringLibrary = false;
        UpdateLibraryAvailability();
    }

    private Button CreateWidgetLibraryRow(MonitorChoice kind)
    {
        // A tile: the widget drawn small above its name, three to a row.
        var content = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
        };
        bool round = kind.Key is "ring" or "dual-ring";
        double glyphWidth = round ? 32 : 42;
        double glyphHeight = kind.Key switch
        {
            "ring" or "dual-ring" => 32,
            "arc" => 24,
            "chart" => 27,
            _ => 23,
        };
        var glyph = new MediaWidgetPreview(new MediaWidget
        {
            Kind = kind.Key,
            Style = new MediaWidgetStyle { Alignment = "center" }.Normalized(kind.Key),
            Metric = kind.Key == "value" || kind.Key == "arc" ? "gpu.temperature" : "gpu.usage",
            SecondaryMetric = "cpu.usage",
            Text = "Aa",
            ShowTitle = false,
            ShowLegend = false,
            Color = "#f2a93b",
            SecondaryColor = "#a1a1a6",
            TrackColor = "#2a2a2d",
            StrokeWidth = 0.1,
        }, new Dictionary<string, double>
        {
            ["gpu.usage"] = 73,
            ["gpu.temperature"] = 67,
            ["cpu.usage"] = 42,
        }, [20, 26, 25, 49, 43, 70, 55, 76, 66])
        {
            Width = glyphWidth,
            Height = glyphHeight,
        };
        content.Children.Add(new Border
        {
            Height = 36,
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = glyph,
        });
        content.Children.Add(new TextBlock
        {
            Text = kind.Label,
            Margin = new Thickness(0, 6, 0, 0),
            FontSize = 12,
            Foreground = (Brush)FindResource("MutedTextBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        var button = new Button
        {
            Width = 82,
            Height = 76,
            Margin = new Thickness(0, 0, 6, 6),
            Padding = new Thickness(4),
            Background = (Brush)FindResource("WellBrush"),
            Style = (Style)FindResource("EditorLibraryRow"),
            Content = content,
            ToolTip = LocalizationManager.Text($"加入{kind.Label}", $"Add {kind.Label}"),
        };
        ConfigureLibraryDrag(button, TrayWidgetFormat, kind.Key, () => AddWidget(kind.Key));
        return button;
    }

    private void LibraryCategory_Changed(object sender, RoutedEventArgs eventArgs)
    {
        eventArgs.Handled = true;
        if (_restoringLibrary || sender is not Expander category) return;
        string key = ReferenceEquals(category, LayerCategory) ? "media.layers"
            : ReferenceEquals(category, MediaCategory) ? "media.assets" : "media.widgets";
        if (category.IsExpanded) _collapsedCategories.Remove(key); else _collapsedCategories.Add(key);
        try { _librarySettings.SaveCollapsedCategories(_collapsedCategories, mediaCategories: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { System.Diagnostics.Trace.TraceWarning("Cannot save media library preferences: {0}", error.Message); }
    }

    private void UpdateLibraryAvailability()
    {
        if (MonitorTrayScroll == null)
        {
            return;
        }
        MonitorTrayScroll.Visibility = Visibility.Visible;
        TrayScroll.Visibility = _assets.Count > 0
            ? Visibility.Visible : Visibility.Collapsed;
        TrayEmptyText.Visibility = _assets.Count == 0
            ? Visibility.Visible : Visibility.Collapsed;
        UploadButton.Visibility = Visibility.Visible;
        LayerCategory.Tag = _layers.Count + _widgets.Count;
        MediaCategory.Tag = _assets.Count;
        WidgetCategory.Tag = WidgetKinds.Count();
        foreach (Button button in MonitorTrayPanel.Children.OfType<Button>())
        {
            button.IsEnabled = _widgets.Count < MediaLayout.MaximumWidgets;
        }
    }

    private static bool IsLibraryWidgetKind(string kind) =>
        kind is "value" or "ring" or "dual-ring" or "arc" or "bar" or "chart" or "text";

    private void AddWidget(string kind) => AddWidgetAt(kind, 0.5, 0.5);

    private void AddWidgetAt(string kind, double centerX, double centerY)
    {
        if (_widgets.Count >= MediaLayout.MaximumWidgets || !IsLibraryWidgetKind(kind))
        {
            return;
        }
        _editingBackground = false;
        string source = kind switch
        {
            "ring" or "dual-ring" => "gpu.usage",
            "arc" => "gpu.temperature",
            "bar" => "memory.usage",
            _ => "cpu.usage",
        };
        MediaWidget widget = FitWidget(new MediaWidget
        {
            Kind = kind,
            Style = new MediaWidgetStyle
            {
                Alignment = kind is "ring" or "dual-ring" or "arc" ? "center" : "left",
                CenterMetric = kind == "dual-ring" ? "gpu.temperature" : string.Empty,
                CenterLabel = kind == "dual-ring"
                    ? MetricChoices.First(choice => choice.Key == "gpu.temperature").Label : string.Empty,
                OuterLabel = MetricChoices.First(choice => choice.Key == source).Label,
            }.Normalized(kind),
            Color = "#f2a93b",
            ShowBorder = false,
            SecondaryColor = "#ededed",
            TrackColor = string.Empty,
            StrokeWidth = kind switch
            {
                "ring" => 0.06, "dual-ring" or "arc" => 0.04,
                "bar" => 0.10, "chart" => 3.0 / 180, _ => 0.06,
            },
            InnerStrokeWidth = 5.0 / 150,
            Metric = source,
            Title = MetricChoices.First(choice => choice.Key == source).Label,
            SecondaryMetric = kind == "dual-ring" ? "cpu.usage" : string.Empty,
            SecondaryTitle = kind == "dual-ring"
                ? MetricChoices.First(choice => choice.Key == "cpu.usage").Label
                : string.Empty,
            Text = kind == "text" ? "ScreenBridge" : string.Empty,
            CenterX = Math.Clamp(centerX, 0, 1),
            CenterY = Math.Clamp(centerY, 0, 1),
            Width = 0.4,
        });
        widget = ClampWidget(MediaWidgetGeometry.FitValue(widget, EdgeOverWidth, anchor: false));
        _widgets.Add(widget);
        SelectOnlyWidget(widget);
        if (kind != "text")
        {
            StartMonitorPreview();
        }
        Touch();
        Render();
    }

    private static MediaWidget FitWidget(MediaWidget widget)
    {
        double ratio = widget.Kind switch
        {
            "ring" or "dual-ring" => 1,
            "arc" => 105.0 / 200,
            "bar" => 0.28,
            "chart" => 0.5,
            "text" => 0.16,
            _ => 0.25,
        };
        return widget with { Height = widget.Width * ratio };
    }

    private void StartMonitorPreview()
    {
        if (_monitorPreviewStarted)
        {
            return;
        }
        _monitorPreviewStarted = true;
        string[] metrics = MetricChoices.Select(choice => choice.Key).ToArray();
        _ = Task.Run(async () =>
        {
            try
            {
                await using var collector = await HardwareMetricsSession.OpenAsync(
                    metrics, _monitorLifetime.Token, mayElevate: false);
                using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
                do
                {
                    _monitorLifetime.Token.ThrowIfCancellationRequested();
                    IReadOnlyDictionary<string, double> values =
                        await collector.ReadAsync(_monitorLifetime.Token);
                    await Dispatcher.InvokeAsync(() =>
                    {
                        if (_monitorLifetime.IsCancellationRequested)
                        {
                            return;
                        }
                        _previewMetrics = values;
                        foreach (string metric in metrics)
                        {
                            if (!_previewHistory.TryGetValue(metric, out Queue<double>? points))
                            {
                                points = new Queue<double>();
                                _previewHistory[metric] = points;
                            }
                            points.Enqueue(values.GetValueOrDefault(metric, double.NaN));
                            while (points.Count > 60)
                            {
                                points.Dequeue();
                            }
                        }
                        Render();
                    });
                }
                while (await timer.WaitForNextTickAsync(_monitorLifetime.Token));
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                DiagnosticLog.Warning("MonitorPreviewUnavailable", error.Message);
            }
        });
    }

    private Rect WidgetBox(MediaWidget widget, double width, double height)
    {
        return MediaWidgetGeometry.Frame(widget, new Size(width, height));
    }

    private void RenderWidgets(double width, double height)
    {
        if (_widgets.Any(widget => widget.Kind != "text"))
        {
            StartMonitorPreview();
        }
        foreach (MediaWidget widget in _widgets)
        {
            Rect box = WidgetBox(widget, width, height);
            var preview = new MediaWidgetPreview(widget, _previewMetrics,
                _previewHistory.GetValueOrDefault(widget.Metric)?.ToArray() ?? [])
            {
                Width = box.Width,
                Height = box.Height,
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(preview, box.X);
            Canvas.SetTop(preview, box.Y);
            LayerCanvas.Children.Add(preview);
        }
        UpdateLibraryAvailability();
    }

    private void RenderWidgetSelection(double width, double height)
    {
        foreach (MediaWidget widget in SelectedWidgets)
            RenderWidgetAdorner(widget, width, height, widget.Id == _selectedWidgetId && SelectedItemCount == 1);
    }

    private void RenderWidgetAdorner(MediaWidget widget, double width, double height, bool handles)
    {
        Rect frame = WidgetBox(widget, width, height);
        Rect box = MediaWidgetGeometry.Bounds(widget, new Size(width, height));
        Shape border = MediaWidgetGeometry.Round(widget) ? new Ellipse()
            : new Rectangle { RadiusX = widget.Style.BorderRadius, RadiusY = widget.Style.BorderRadius };
        border.Width = box.Width;
        border.Height = box.Height;
        border.Stroke = (Brush)FindResource("AccentBrush");
        border.StrokeThickness = 1;
        border.StrokeDashArray = new DoubleCollection([4, 3]);
        border.IsHitTestVisible = false;
        Canvas.SetLeft(border, box.X);
        Canvas.SetTop(border, box.Y);
        OverlayCanvas.Children.Add(border);
        if (!handles) return;
        bool rule = MediaWidgetGeometry.Rule(widget) && !widget.ShowBorder;
        foreach (Corner corner in rule ? new[] { Corner.SouthWest, Corner.SouthEast } : Enum.GetValues<Corner>())
        {
            AddWidgetHandle(MediaWidgetGeometry.HandlePoint(widget, box, corner),
                new WidgetResizeHandle(corner), rule ? Cursors.SizeWE : corner is Corner.NorthWest or Corner.SouthEast
                    ? Cursors.SizeNWSE : Cursors.SizeNESW,
                LocalizationManager.Text("拖曳調整元件大小", "Drag to resize the widget"));
        }
        if (MediaWidgetGeometry.Graphic(widget))
        {
            Rect graphic = MediaWidgetGeometry.GraphicBox(widget, frame.Width, frame.Height);
            graphic.Offset(frame.X, frame.Y);
            AddWidgetHandle(new Point(graphic.Right, graphic.Top + graphic.Height / 2),
                "widget-graphic-resize", Cursors.SizeWE,
                LocalizationManager.Text("拖曳調整圖形大小", "Drag to resize the graphic"));
        }
    }

    private void AddWidgetHandle(Point point, object tag, Cursor cursor, string tooltip)
    {
        var handle = new Ellipse
        {
            Width = HandleSize, Height = HandleSize,
            Fill = (Brush)FindResource("TextBrush"),
            Stroke = (Brush)FindResource("AccentBrush"), StrokeThickness = 2,
            Cursor = cursor, Tag = tag, ToolTip = tooltip,
        };
        Canvas.SetLeft(handle, point.X - HandleSize / 2);
        Canvas.SetTop(handle, point.Y - HandleSize / 2);
        OverlayCanvas.Children.Add(handle);
    }

    private bool TryStartWidgetDrag(Point point, MouseButtonEventArgs eventArgs)
    {
        if (eventArgs.OriginalSource is Rectangle { Tag: Corner }
            or Ellipse { Tag: RotateGrip }) return false;
        Corner? corner = eventArgs.OriginalSource is Ellipse { Tag: WidgetResizeHandle handle }
            ? handle.Corner : null;
        bool graphicResize = eventArgs.OriginalSource is Ellipse { Tag: "widget-graphic-resize" };
        bool extend = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        MediaWidget? widget = corner != null || graphicResize ? SelectedWidget : null;
        if (corner == null && !graphicResize)
        {
            MediaWidget[] stack = _widgets.AsEnumerable().Reverse().Where(entry =>
                MediaWidgetGeometry.Hit(entry, WidgetBox(entry, CanvasFrame.Width, CanvasFrame.Height), point)).ToArray();
            int current = Array.FindIndex(stack, entry => entry.Id == _selectedWidgetId);
            widget = stack.Length == 0 ? null : stack[!extend && SelectedItemCount <= 1
                && current >= 0 ? (current + 1) % stack.Length : 0];
        }
        if (widget == null) return false;
        if (corner == null && !graphicResize && !SelectWidget(widget, extend, true))
        {
            Render();
            eventArgs.Handled = true;
            return true;
        }
        _guides.Clear();
        if (SelectedItemCount > 1 && corner == null && !graphicResize)
            _selectionDrag = CaptureSelectionDrag(point);
        else _widgetDrag = new WidgetDrag(widget, point, corner, graphicResize);
        OverlayCanvas.CaptureMouse();
        Render();
        eventArgs.Handled = true;
        return true;
    }

    private bool TryMoveWidget(MouseEventArgs eventArgs)
    {
        if (_widgetDrag == null) return false;
        if (eventArgs.LeftButton != MouseButtonState.Pressed)
        {
            EndCanvasGesture();
            return true;
        }
        Point point = eventArgs.GetPosition(OverlayCanvas);
        Vector delta = point - _widgetDrag.Start;
        MediaWidget origin = _widgetDrag.Widget;
        double edge = Math.Min(CanvasFrame.Width, CanvasFrame.Height);
        _guides.Clear();
        MediaWidget changed;
        if (_widgetDrag.GraphicResize)
        {
            double dx = delta.X / (origin.Width * edge);
            double dy = delta.Y / (origin.Height * edge);
            double size = Math.Clamp(origin.Style.GraphicSize
                + (Math.Abs(dx) >= Math.Abs(dy) ? dx : dy), 0.25, 1);
            changed = origin with { Style = origin.Style with { GraphicSize = size } };
        }
        else if (_widgetDrag.Corner is Corner resizeCorner)
        {
            changed = MediaWidgetGeometry.Resize(origin,
                new Size(CanvasFrame.Width, CanvasFrame.Height), delta, resizeCorner);
        }
        else
        {
            changed = SnapWidget(origin with
            {
                CenterX = origin.CenterX + delta.X / CanvasFrame.Width,
                CenterY = origin.CenterY + delta.Y / CanvasFrame.Height,
            });
        }
        ReplaceWidget(ClampWidget(changed));
        Touch();
        Render();
        eventArgs.Handled = true;
        return true;
    }

    /// <summary>The canvas short edge over its width: Width's unit in CenterX's.</summary>
    private double EdgeOverWidth => Math.Min(CanvasFrame.Width, CanvasFrame.Height) / Math.Max(1, CanvasFrame.Width);

    private MediaWidget ClampWidget(MediaWidget widget)
    {
        widget = MediaWidgetGeometry.FitValue(widget, EdgeOverWidth);
        Rect bounds = WidgetBounds(widget);
        double scale = Math.Min(1, Math.Min(CanvasFrame.Width / bounds.Width,
            CanvasFrame.Height / bounds.Height));
        if (scale < 1)
        {
            widget = widget with { Width = widget.Width * scale, Height = widget.Height * scale };
            bounds = WidgetBounds(widget);
        }
        double dx = bounds.Left < 0 ? -bounds.Left
            : bounds.Right > CanvasFrame.Width ? CanvasFrame.Width - bounds.Right : 0;
        double dy = bounds.Top < 0 ? -bounds.Top
            : bounds.Bottom > CanvasFrame.Height ? CanvasFrame.Height - bounds.Bottom : 0;
        return widget with { CenterX = widget.CenterX + dx / CanvasFrame.Width,
            CenterY = widget.CenterY + dy / CanvasFrame.Height };
    }

    private void ReplaceWidget(MediaWidget widget)
    {
        int index = _widgets.FindIndex(entry => entry.Id == widget.Id);
        if (index >= 0)
        {
            _widgets[index] = widget;
        }
    }

    private void ChangeWidget(Func<MediaWidget, MediaWidget> change, bool rebuild = false)
    {
        if (SelectedWidget is not MediaWidget widget)
        {
            return;
        }
        ReplaceWidget(ClampWidget(change(widget)));
        if (rebuild)
        {
            _widgetPropertiesKey = null;
        }
        Touch();
        Render();
    }

    private void RenderWidgetList()
    {
        int offset = 0;
        foreach (MediaWidget widget in Enumerable.Reverse(_widgets))
        {
            var row = new DockPanel();
            string kind = WidgetKinds.FirstOrDefault(choice => choice.Key == widget.Kind)?.Label ?? widget.Kind;
            string title = widget.Kind == "text" ? widget.Text : widget.Title;
            if (string.IsNullOrWhiteSpace(title)) title = kind;
            var remove = new Button
            {
                Width = 32,
                Height = 32,
                Padding = new Thickness(0),
                Content = new TextBlock { FontFamily = new FontFamily("Segoe Fluent Icons"), FontSize = 11, Text = "\uE711" },
                Style = (Style)FindResource("IconButton"),
                ToolTip = LocalizationManager.Text($"移除 {title}", $"Remove {title}"),
            };
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            Button Order(string glyph, string chinese, string english, bool front)
            {
                var button = new Button
                {
                    Width = 32, Height = 32, Padding = new Thickness(0),
                    Content = new TextBlock { FontFamily = new FontFamily("Segoe Fluent Icons"), FontSize = 11, Text = glyph },
                    Style = (Style)FindResource("IconButton"),
                    ToolTip = LocalizationManager.Text(chinese, english),
                };
                button.Click += (_, eventArgs) =>
                {
                    eventArgs.Handled = true;
                    SelectWidget(widget, false, true);
                    MoveWidget(front);
                };
                DockPanel.SetDock(button, Dock.Right);
                return button;
            }
            row.Children.Add(Order("", "下移", "Move down", false));
            row.Children.Add(Order("", "上移", "Move up", true));
            var content = new DockPanel();
            var icon = new Border
            {
                Width = 32, Height = 32, Margin = new Thickness(0, 0, 12, 0),
                CornerRadius = new CornerRadius(4), Background = (Brush)FindResource("EditorWellBrush"),
                Child = new TextBlock { FontFamily = new FontFamily("Segoe Fluent Icons"), FontSize = 15,
                    Text = widget.Kind == "text" ? "\uE8D2" : "\uE9D9", HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("EditorMutedBrush") },
            };
            DockPanel.SetDock(icon, Dock.Left);
            content.Children.Add(icon);
            var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            labels.Children.Add(new TextBlock
            {
                Text = title,
                Foreground = (Brush)FindResource("EditorInkBrush"),
                FontSize = 13,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            labels.Children.Add(new TextBlock { Text = kind, FontSize = 11,
                Foreground = (Brush)FindResource("EditorMutedBrush"), TextTrimming = TextTrimming.CharacterEllipsis });
            content.Children.Add(labels);
            var select = new Button
            {
                Content = content, MinHeight = 36, Padding = new Thickness(0), Margin = new Thickness(0), Tag = "layer-select",
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Style = (Style)FindResource("EditorLibraryRow"),
            };
            System.Windows.Automation.AutomationProperties.SetName(select, title);
            System.Windows.Automation.AutomationProperties.SetItemStatus(select,
                _widgetSelection.Contains(widget.Id) ? LocalizationManager.Text("已選取", "Selected") : string.Empty);
            row.Children.Add(select);
            var container = new Border
            {
                Padding = new Thickness(8, 7, 6, 7),
                Margin = new Thickness(0, 1, 0, 1),
                CornerRadius = new CornerRadius(7),
                Background = _widgetSelection.Contains(widget.Id) || widget.Id == _selectedWidgetId
                    ? SelectedRowBrush : Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Tag = widget.Id,
                Child = row,
            };
            select.Click += (_, eventArgs) =>
            {
                eventArgs.Handled = true;
                SelectWidget(widget, (Keyboard.Modifiers & ModifierKeys.Control) != 0);
                Render();
                FocusLayerRow(widget.Id);
            };
            container.MouseLeftButtonUp += (_, eventArgs) =>
            {
                eventArgs.Handled = true;
                OverlayCanvas.Focus();
                SelectWidget(widget, (Keyboard.Modifiers & ModifierKeys.Control) != 0);
                Render();
            };
            remove.Click += (_, eventArgs) =>
            {
                eventArgs.Handled = true;
                _widgets.RemoveAll(entry => entry.Id == widget.Id);
                _widgetSelection.Remove(widget.Id);
                if (_selectedWidgetId == widget.Id)
                {
                    _selectedWidgetId = null;
                }
                RefreshSelectionPrimary();
                Touch();
                Render();
            };
            LayerListPanel.Children.Insert(offset++, container);
        }
    }

    private void ChangeWidgetStyle(Func<MediaWidgetStyle, MediaWidgetStyle> change, bool rebuild = false)
    {
        ChangeWidget(entry => entry with { Style = change(entry.Style).Normalized(entry.Kind) }, rebuild);
    }

    private void RenderWidgetProperties()
    {
        MediaWidget? widget = SelectedWidget;
        MediaProperties.Visibility = widget == null ? Visibility.Visible : Visibility.Collapsed;
        WidgetLinksRule.Visibility = widget != null ? Visibility.Visible : Visibility.Collapsed;
        string? key = widget == null ? null : widget.Id + ":" + widget.Kind;
        if (key == _widgetPropertiesKey) return;
        _widgetPropertiesKey = key;
        _widgetFieldPanel = null;
        // Rebuilding the strip pulls the open section out from under whoever
        // has it, so it closes with the widget it belonged to.
        WidgetSectionPopup.IsOpen = false;
        WidgetSectionBody.Content = null;
        WidgetStripFields.Children.Clear();
        WidgetStripLinks.Children.Clear();
        if (widget == null) return;
        MediaWidgetStyle style = widget.Style;

        BeginWidgetSection("元件", "Widget", onStrip: true);
        AddWidgetChoice("樣式", "Style", WidgetKinds, widget.Kind,
            choice => ChangeWidget(entry => FitWidget(entry with
            {
                Kind = choice.Key,
                Style = (entry.Style with
                {
                    FontSize = 0, GraphicSize = 1, GraphicX = 0, GraphicY = 0,
                    CenterMetric = choice.Key == "dual-ring" && string.IsNullOrEmpty(entry.Style.CenterMetric)
                        ? "gpu.temperature" : entry.Style.CenterMetric,
                    CenterLabel = choice.Key == "dual-ring" && string.IsNullOrEmpty(entry.Style.CenterMetric)
                        ? MetricChoices.First(source => source.Key == "gpu.temperature").Label : entry.Style.CenterLabel,
                }).Normalized(choice.Key),
            }), true));
        AddWidgetChoice("風格", "Look", LookChoices, style.Look,
            choice => ChangeWidgetStyle(entry => entry with { Look = choice.Key }, true));
        if (widget.Kind == "text")
            AddWidgetText("文字", "Text", widget.Text,
                text => ChangeWidget(entry => entry with { Text = text }), true);

        if (widget.Kind != "text")
        {
            BeginWidgetSection("數值", "Values");
            AddWidgetChoice("資料來源", "Source", MetricChoices, widget.Metric,
                choice => ChangeWidget(entry => entry with
                {
                    Metric = choice.Key, Maximum = choice.Maximum,
                    Title = MetricChoices.Any(item => item.Label == entry.Title) ? choice.Label : entry.Title,
                }, true));
            if (widget.Kind == "dual-ring")
            {
                AddWidgetChoice("內環來源", "Inner source", MetricChoices, widget.SecondaryMetric,
                    choice => ChangeWidget(entry => entry with
                    {
                        SecondaryMetric = choice.Key, SecondaryTitle = choice.Label,
                        Style = entry.Style with { InnerMaximum = choice.Maximum },
                    }, true));
                AddWidgetChoice("中央數字", "Centre value", MetricChoices,
                    string.IsNullOrEmpty(style.CenterMetric) ? widget.Metric : style.CenterMetric,
                    choice => ChangeWidgetStyle(entry => entry with
                    {
                        CenterMetric = choice.Key, CenterLabel = choice.Label,
                    }, true));
            }
            PairWidgetFields(
                () => AddWidgetNumber("範圍下限", "Range minimum", widget.Minimum, -1000000000, widget.Maximum - 0.001,
                    value => ChangeWidget(entry => entry with { Minimum = value }, true)),
                () => AddWidgetNumber("範圍上限", "Range maximum", widget.Maximum, widget.Minimum + 0.001, 1000000000,
                    value => ChangeWidget(entry => entry with { Maximum = value }, true)));
            if (widget.Kind == "dual-ring")
                AddWidgetNumber("內環範圍上限", "Inner range maximum", style.InnerMaximum, 0.001, 1000000000,
                    value => ChangeWidgetStyle(entry => entry with { InnerMaximum = value }));
        }

        BeginWidgetSection("位置", "Position");
        AddWidgetAlignmentControls();
        PairWidgetFields(
            () => AddWidgetNumber("X（%）", "X (%)", widget.CenterX * 100, -100, 200,
                value => ChangeWidget(entry => entry with { CenterX = value / 100 })),
            () => AddWidgetNumber("Y（%）", "Y (%)", widget.CenterY * 100, -100, 200,
                value => ChangeWidget(entry => entry with { CenterY = value / 100 })));
        PairWidgetFields(
            () =>
            {
                // A value widget's width follows its reading; set its height.
                if (widget.Kind == "value")
                    AddWidgetReadOnly("寬度（px）", "Width (px)", (widget.Width * _shortEdge).ToString("0", CultureInfo.CurrentCulture));
                else
                    AddWidgetNumber("寬度（px）", "Width (px)", widget.Width * _shortEdge, _shortEdge * 0.04, _shortEdge * 2,
                        value => ChangeWidget(entry => MediaWidgetGeometry.Gauge(entry)
                            ? FitWidget(entry with { Width = value / _shortEdge }) : entry with { Width = value / _shortEdge }));
            },
            () =>
            {
                if (!MediaWidgetGeometry.Gauge(widget))
                    AddWidgetNumber("高度（px）", "Height (px)", widget.Height * _shortEdge, _shortEdge * 0.04, _shortEdge * 2,
                        value => ChangeWidget(entry => entry with { Height = value / _shortEdge }));
                else
                    AddWidgetReadOnly("高度（px）", "Height (px)", (widget.Height * _shortEdge).ToString("0", CultureInfo.CurrentCulture));
            });
        // Shape, colour and border are one question -- what it looks like --
        // so they are one group rather than three links in a row.
        BeginWidgetSection("外觀", "Appearance");
        if (MediaWidgetGeometry.Graphic(widget))
        {
            WidgetLabel("圖形", "Graphic", heading: true);
            AddWidgetSlider("圖形大小", "Graphic size", style.GraphicSize, 0.25, 1,
                value => ChangeWidgetStyle(entry => entry with { GraphicSize = value }));
            PairWidgetFields(
                () => AddWidgetNumber("X 位移（%）", "X offset (%)", style.GraphicX * 100, -60, 60,
                    value => ChangeWidgetStyle(entry => entry with { GraphicX = value / 100 })),
                () => AddWidgetNumber("Y 位移（%）", "Y offset (%)", style.GraphicY * 100, -60, 60,
                    value => ChangeWidgetStyle(entry => entry with { GraphicY = value / 100 })));
            if (widget.Kind == "dual-ring")
                PairWidgetFields(
                    () => AddWidgetSlider("外環粗細", "Outer thickness", widget.StrokeWidth, 0.01, 20.0 / 150,
                        value => ChangeWidget(entry => entry with { StrokeWidth = value })),
                    () => AddWidgetSlider("內環粗細", "Inner thickness", widget.InnerStrokeWidth, 0.01, 0.13,
                        value => ChangeWidget(entry => entry with { InnerStrokeWidth = value })));
            else
                AddWidgetSlider("線條粗細", "Line thickness", widget.StrokeWidth, 0.01,
                    widget.Kind switch { "arc" => 0.10, "chart" => 20.0 / 180, _ => 0.20 },
                    value => ChangeWidget(entry => entry with { StrokeWidth = value }));
        }

        WidgetLabel("顏色", "Colors", heading: true);
        if (widget.Kind == "dual-ring")
        {
            AddDualRingColorGroup(widget, WidgetColorTarget.Outer, "外環", "Outer ring");
            AddDualRingColorGroup(widget, WidgetColorTarget.Inner, "內環", "Inner ring");
            AddDualRingColorGroup(widget, WidgetColorTarget.Center, "中央數值", "Centre value");
        }
        else if (widget.Kind != "text")
        {
            AddWidgetChoice("顏色模式", "Color mode",
                [Choice("fixed", "固定色", "Fixed"), Choice("threshold", "依數值變色", "Thresholds")],
                style.ColorMode, choice => ChangeWidgetStyle(entry => entry with { ColorMode = choice.Key }, true));
            AddWidgetColor("元件顏色", "Component color", widget.Color,
                color => ChangeWidget(entry => entry with { Color = color }));
            if (style.ColorMode == "threshold") AddThresholdEditor(widget, WidgetColorTarget.Outer);
        }
        if (MediaWidgetGeometry.Graphic(widget))
            AddWidgetColor("軌道顏色", "Track color", widget.TrackColor,
                color => ChangeWidget(entry => entry with { TrackColor = color }));
        AddWidgetColor("文字顏色", "Text color", widget.TextColor,
            color => ChangeWidget(entry => entry with { TextColor = color }));
        WidgetLabel("邊框", "Border", heading: true);
        AddWidgetCheck("顯示邊框", "Show border", widget.ShowBorder,
            value => ChangeWidget(entry => entry with { ShowBorder = value }, true));
        if (widget.ShowBorder)
        {
            AddWidgetColor("邊框顏色", "Border color", style.BorderColor,
                color => ChangeWidgetStyle(entry => entry with { BorderColor = color }));
            AddWidgetSlider("邊框粗細", "Border width", style.BorderWidth, 1, 12,
                value => ChangeWidgetStyle(entry => entry with { BorderWidth = value }));
            if (!MediaWidgetGeometry.Round(widget))
                AddWidgetSlider("圓角", "Corner radius", style.BorderRadius, 0, 80,
                    value => ChangeWidgetStyle(entry => entry with { BorderRadius = value }));
        }

        BeginWidgetSection("字體", "Typography");
        if (widget.Kind != "text")
        {
            AddWidgetCheck("顯示標題", "Show title", widget.ShowTitle,
                value => ChangeWidget(entry => entry with { ShowTitle = value }, true));
            if (widget.ShowTitle)
                AddWidgetText("標題", "Title", widget.Title,
                    text => ChangeWidget(entry => entry with { Title = text }));
        }
        AddWidgetText("補充文字", "Caption", style.Caption,
            text => ChangeWidgetStyle(entry => entry with { Caption = text }));
        PairWidgetFields(
            () => AddWidgetChoice("字體", "Font",
                [Choice("system", "系統字體", "System"), Choice("sans", "無襯線", "Sans serif"),
                 Choice("mono", "等寬", "Monospace"), Choice("serif", "襯線", "Serif")],
                style.FontFamily, choice => ChangeWidgetStyle(entry => entry with { FontFamily = choice.Key })),
            () => AddWidgetChoice("字重", "Weight",
                [Choice("400", "標準", "Regular"), Choice("550", "中等", "Medium"), Choice("700", "粗體", "Bold")],
                style.FontWeight.ToString(CultureInfo.InvariantCulture),
                choice => ChangeWidgetStyle(entry => entry with { FontWeight = int.Parse(choice.Key, CultureInfo.InvariantCulture) })));
        AddWidgetSlider("字級", "Font size", style.FontSize, 0.04, 0.9,
            value => ChangeWidgetStyle(entry => entry with { FontSize = value }));
        AddWidgetChoice("文字對齊", "Text alignment",
            [Choice("left", "靠左", "Left"), Choice("center", "置中", "Centre"), Choice("right", "靠右", "Right")],
            style.Alignment, choice => ChangeWidgetStyle(entry => entry with { Alignment = choice.Key }));
        if (widget.Kind == "dual-ring")
        {
            AddWidgetText("中央說明", "Centre label", style.CenterLabel,
                text => ChangeWidgetStyle(entry => entry with { CenterLabel = text }));
            AddWidgetCheck("顯示說明", "Show legend", widget.ShowLegend,
                value => ChangeWidget(entry => entry with { ShowLegend = value }, true));
            if (widget.ShowLegend)
            {
                AddWidgetChoice("說明位置", "Legend position",
                    [Choice("top", "上方", "Top"), Choice("bottom", "下方", "Bottom"),
                     Choice("left", "左側", "Left"), Choice("right", "右側", "Right")],
                    style.LegendPosition,
                    choice => ChangeWidgetStyle(entry => entry with { LegendPosition = choice.Key }));
                PairWidgetFields(
                    () => AddWidgetText("外環說明", "Outer label",
                        string.IsNullOrEmpty(style.OuterLabel) ? widget.Title : style.OuterLabel,
                        text => ChangeWidgetStyle(entry => entry with { OuterLabel = text })),
                    () => AddWidgetText("內環說明", "Inner label", widget.SecondaryTitle,
                        text => ChangeWidget(entry => entry with { SecondaryTitle = text })));
            }
        }

        _widgetFieldPanel = null;
        void ActionButton(string chinese, string english, Action clicked)
        {
            var button = new Button
            {
                Content = LocalizationManager.Text(chinese, english),
                Style = (Style)FindResource("MediaSectionLink"),
                Height = 30, Padding = new Thickness(2, 0, 2, 0), Margin = new Thickness(0, 0, 16, 0),
            };
            button.Click += (_, _) => clicked();
            WidgetStripLinks.Children.Add(button);
        }
        // Stacking order is the layer list's job; it shows the stack.
        ActionButton("複製", "Duplicate", () => DuplicateSelection());
    }

    private void MoveWidget(bool front)
    {
        if (SelectedWidget is not MediaWidget widget) return;
        _widgets.Remove(widget);
        _widgets.Insert(front ? _widgets.Count : 0, widget);
        Touch(); Render();
    }

    private void AddWidgetNumber(string chinese, string english,
        double value, double minimum, double maximum, Action<double> changed)
    {
        AddWidgetText(chinese, english, value.ToString("0.###", CultureInfo.CurrentCulture), text =>
        {
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out double number)
                && double.IsFinite(number) && number >= minimum && number <= maximum) changed(number);
        });
    }



    private sealed record MonitorChoice(string Key, string Label, double Maximum)
    {
        public override string ToString() => Label;
    }

    private sealed record WidgetResizeHandle(Corner Corner);
    private sealed record WidgetDrag(MediaWidget Widget, Point Start, Corner? Corner, bool GraphicResize);
}
