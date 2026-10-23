using Microsoft.Win32;

namespace ScreenBridge.App;

/// <summary>
/// The asset tray and the saved layout bar: everything that brings material
/// into the canvas or takes a finished composition back out of it.
/// </summary>
public partial class MediaLayoutEditor
{
    private const double TrayTileSpacing = 10;

    private void ReloadAssets()
    {
        _assets.Clear();
        foreach (string file in _store.Enumerate())
        {
            _assets[file] = new MediaLibraryItem(file);
        }
        RenderTray();
    }

    private void RenderTray()
    {
        if (TrayPanel == null)
        {
            return;
        }
        TrayPanel.Children.Clear();
        foreach (MediaLibraryItem asset in _assets.Values
                     .OrderBy(item => item.FileName, StringComparer.CurrentCulture))
        {
            TrayPanel.Children.Add(CreateTile(asset));
        }
        bool empty = _assets.Count == 0;
        TrayEmptyText.Visibility = empty
            ? Visibility.Visible
            : Visibility.Collapsed;
        TrayScroll.Visibility = empty
            ? Visibility.Collapsed
            : Visibility.Visible;
        UpdateTrayTileWidths();
    }

    private void TrayScroll_ScrollChanged(
        object sender, ScrollChangedEventArgs eventArgs)
    {
        _ = sender;
        if (eventArgs.ViewportWidthChange != 0)
        {
            UpdateTrayTileWidths();
        }
    }

    private void UpdateTrayTileWidths()
    {
        if (TrayScroll.ViewportWidth <= 0)
        {
            return;
        }
        double width = Math.Max(1, TrayScroll.ViewportWidth - TrayTileSpacing);
        foreach (Button tile in TrayPanel.Children.OfType<Button>())
        {
            if (tile.Width != width)
            {
                tile.Width = width;
            }
        }
    }

    private Button CreateTile(MediaLibraryItem asset)
    {
        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.Children.Add(new Border
        {
            Height = 38,
            Width = 46,
            HorizontalAlignment = HorizontalAlignment.Left,
            CornerRadius = new CornerRadius(5),
            Background = new SolidColorBrush(Color.FromArgb(0x18, 0, 0, 0)),
            ClipToBounds = true,
            Child = asset.Thumbnail == null
                ? new TextBlock
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    FontFamily = new FontFamily("Segoe Fluent Icons"),
                    FontSize = 22,
                    Foreground = (Brush)FindResource("MutedTextBrush"),
                    Text = "",
                }
                : new Image
                {
                    Source = asset.Thumbnail,
                    Stretch = Stretch.Uniform,
                },
        });
        var metadata = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        metadata.Children.Add(new TextBlock
        {
            Foreground = (Brush)FindResource("TextBrush"),
            FontSize = 13,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Text = asset.DisplayName,
        });
        metadata.Children.Add(new TextBlock
        {
            Foreground = (Brush)FindResource("MutedTextBrush"),
            FontSize = 11,
            Margin = new Thickness(0, 4, 0, 0),
            Text = asset.SizeText,
        });

        Grid.SetColumn(metadata, 1);
        content.Children.Add(metadata);
        var tile = new Button
        {
            Width = 250,
            MinHeight = 54,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 0, TrayTileSpacing, 4),
            Padding = new Thickness(7),
            Style = (Style)FindResource("EditorLibraryRow"),
            ToolTip = $"{asset.DisplayName} · {asset.SizeText}",
            Content = content,
        };
        ConfigureLibraryDrag(tile, TrayAssetFormat, asset.Path,
            () => AddLayer(asset, 0.5, 0.5));
        tile.MouseRightButtonUp += (_, eventArgs) =>
        {
            eventArgs.Handled = true;
            RemoveAsset(asset);
        };
        return tile;
    }

    private void ConfigureLibraryDrag(Button button, string format, string payload,
        Action clicked)
    {
        Point? pressed = null;
        bool dragged = false;
        button.Click += (_, eventArgs) =>
        {
            eventArgs.Handled = true;
            if (!dragged && !_draggingFromTray) clicked();
            dragged = false;
        };
        button.PreviewKeyDown += (_, _) => dragged = false;
        button.PreviewMouseLeftButtonDown += (_, eventArgs) =>
        {
            pressed = eventArgs.GetPosition(this);
            dragged = false;
        };
        button.PreviewMouseLeftButtonUp += (_, _) => pressed = null;
        button.PreviewMouseMove += (_, eventArgs) =>
        {
            if (_draggingFromTray
                || eventArgs.LeftButton != MouseButtonState.Pressed
                || pressed == null)
            {
                return;
            }
            Vector moved = eventArgs.GetPosition(this) - pressed.Value;
            if (Math.Abs(moved.X)
                    < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(moved.Y)
                    < SystemParameters.MinimumVerticalDragDistance)
            {
                return;
            }
            dragged = true;
            _draggingFromTray = true;
            pressed = null;
            eventArgs.Handled = true;
            button.ReleaseMouseCapture();
            try
            {
                DragDrop.DoDragDrop(
                    button,
                    new DataObject(format, payload),
                    DragDropEffects.Copy);
            }
            finally
            {
                _draggingFromTray = false;
            }
        };
    }

    /// <summary>Private clipboard format for a drag out of the tray.</summary>
    private const string TrayAssetFormat = "ScreenBridge.MediaAsset";
    private const string TrayWidgetFormat = "ScreenBridge.MediaWidgetKind";

    private (MediaLibraryItem? Asset, string? Kind) GetLibraryDragItem(IDataObject data)
    {
        if (data.GetDataPresent(TrayWidgetFormat, false)
            && data.GetData(TrayWidgetFormat, false) is string kind
            && IsLibraryWidgetKind(kind) && _widgets.Count < MediaLayout.MaximumWidgets)
        {
            return (null, kind);
        }
        if (data.GetDataPresent(TrayAssetFormat, false)
            && data.GetData(TrayAssetFormat, false) is string path
            && _assets.TryGetValue(path, out MediaLibraryItem? asset)
            && (_layers.Count < MediaLayout.MaximumLayers || _editingBackground && BackgroundLayer != null))
        {
            return (asset, null);
        }
        return (null, null);
    }

    private void Canvas_DragOver(object sender, DragEventArgs eventArgs)
    {
        _ = sender;
        (MediaLibraryItem? asset, string? kind) = GetLibraryDragItem(eventArgs.Data);
        eventArgs.Effects = (eventArgs.AllowedEffects & DragDropEffects.Copy) != 0
            && (asset != null || kind != null) ? DragDropEffects.Copy : DragDropEffects.None;
        eventArgs.Handled = true;
    }

    private void Canvas_Drop(object sender, DragEventArgs eventArgs)
    {
        _ = sender;
        eventArgs.Handled = true;
        eventArgs.Effects = DragDropEffects.None;
        if ((eventArgs.AllowedEffects & DragDropEffects.Copy) == 0) return;
        bool added = AddLibraryDrop(eventArgs.Data, eventArgs.GetPosition(OverlayCanvas));
        eventArgs.Effects = added ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private bool AddLibraryDrop(IDataObject data, Point point)
    {
        (MediaLibraryItem? asset, string? kind) = GetLibraryDragItem(data);
        double x = OverlayCanvas.Width > 0 ? point.X / OverlayCanvas.Width : 0.5;
        double y = OverlayCanvas.Height > 0 ? point.Y / OverlayCanvas.Height : 0.5;
        if (!double.IsFinite(x) || !double.IsFinite(y)) return false;
        if (kind != null)
        {
            AddWidgetAt(kind, x, y);
            OverlayCanvas.Focus();
            return true;
        }
        if (asset == null) return false;
        AddLayer(asset, x, y);
        OverlayCanvas.Focus();
        return true;
    }

    /// <summary>
    /// Drops a new layer where it was placed, sized so the whole asset is
    /// visible. Layers are never made to cover the canvas on their own; that
    /// is only ever something the user asks for.
    /// </summary>
    private void AddLayer(MediaLibraryItem asset, double centerX, double centerY)
    {
        if (TryPlaceBackground(asset))
        {
            return;
        }
        if (_layers.Count >= MediaLayout.MaximumLayers)
        {
            MessageBox.Show(
                this,
                LocalizationManager.Text(
                    $"一個版面最多 {MediaLayout.MaximumLayers} 個圖層。",
                    $"A layout holds at most {MediaLayout.MaximumLayers} layers."),
                LocalizationManager.Text("圖層已滿", "Layer limit reached"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }
        var layer = new EditorLayer(
            asset,
            new MediaLayer
            {
                Path = asset.Path,
                CenterX = Math.Clamp(centerX, 0, 1),
                CenterY = Math.Clamp(centerY, 0, 1),
                Width = FittedWidth(asset),
            });
        _layers.Add(layer);
        SelectOnly(layer);
        Touch();
        Render();
    }

    /// <summary>
    /// Sizes a new sticker so the whole thing is visible with a little room
    /// around it, instead of the fixed fraction that left tall images tiny
    /// and wide ones cramped.
    /// </summary>
    private double FittedWidth(MediaLibraryItem asset)
    {
        const double margin = 0.8;
        double byWidth = margin * CanvasPixelWidth;
        double byHeight = margin * CanvasPixelHeight * asset.AspectRatio;
        return Math.Min(byWidth, byHeight) / CanvasShortEdge;
    }

    private void RemoveAsset(MediaLibraryItem asset)
    {
        if (_layers.Any(layer => ReferenceEquals(layer.Asset, asset)))
        {
            MessageBox.Show(
                this,
                LocalizationManager.Text(
                    "這個素材正在版面中使用，請先移除該圖層。",
                    "This asset is used by a layer. Remove the layer first."),
                LocalizationManager.Text("素材使用中", "Asset in use"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }
        if (MessageBox.Show(
                this,
                LocalizationManager.Text(
                    $"從素材庫刪除「{asset.DisplayName}」？",
                    $"Delete “{asset.DisplayName}” from the library?"),
                LocalizationManager.Text("刪除素材", "Delete asset"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }
        _store.Delete(asset.Path);
        ReloadAssets();
        Render();
    }

    private void Upload_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        eventArgs.Handled = true;
        var dialog = new OpenFileDialog
        {
            Multiselect = true,
            Filter = LocalizationManager.Text(
                "支援的媒體|*.jpg;*.jpeg;*.png;*.gif;*.webp;*.mp4;*.webm",
                "Supported media|*.jpg;*.jpeg;*.png;*.gif;*.webp;*.mp4;*.webm"),
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        Import(dialog.FileNames);
    }

    private void Import(IEnumerable<string> files)
    {
        string? last = null;
        foreach (string file in files)
        {
            try
            {
                last = _store.Import(file);
            }
            catch (Exception error) when (
                error is IOException
                    or UnauthorizedAccessException
                    or InvalidOperationException)
            {
                MessageBox.Show(
                    this,
                    error.Message,
                    LocalizationManager.Text("無法加入素材", "Import failed"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                break;
            }
        }
        ReloadAssets();
        if (last != null
            && _assets.TryGetValue(last, out MediaLibraryItem? asset))
        {
            AddLayer(asset, 0.5, 0.5);
            return;
        }
        Render();
    }

    // ---- drag and drop onto the window --------------------------------

    private void Window_DragOver(object sender, DragEventArgs eventArgs)
    {
        _ = sender;
        bool accepted = MediaLibraryStore.GetDroppedFile(eventArgs) != null;
        eventArgs.Effects = accepted
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        DropSurface.BorderBrush = accepted
            ? (Brush)FindResource("AccentBrush")
            : (Brush)FindResource("BorderBrush");
        eventArgs.Handled = true;
    }

    private void Window_DragLeave(object sender, DragEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        DropSurface.BorderBrush = (Brush)FindResource("BorderBrush");
    }

    private void Window_Drop(object sender, DragEventArgs eventArgs)
    {
        _ = sender;
        eventArgs.Handled = true;
        DropSurface.BorderBrush = (Brush)FindResource("BorderBrush");
        if (eventArgs.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            Import(files.Where(MediaLibraryStore.IsSupported));
        }
    }

    // ---- saved layouts -------------------------------------------------

    private void RefreshLayoutPicker()
    {
        _updatingPicker = true;
        try
        {
            // "No saved layout" is a normal state, not a blank box, so the
            // picker never looks like something failed to load.
            var entries = new List<object>
            {
                new UnsavedMediaLayout(
                    LocalizationManager.Text("（未使用版面）", "(no saved layout)")),
            };
            entries.AddRange(_layouts.Layouts);
            entries.Add(NewLayoutRow());
            LayoutPicker.ItemsSource = entries;
            LayoutPicker.SelectedItem = _layoutId == null
                ? entries[0]
                : _layouts.Find(_layoutId) ?? entries[0];
        }
        finally
        {
            _updatingPicker = false;
        }
    }

    private void LayoutPicker_SelectionChanged(
        object sender,
        SelectionChangedEventArgs eventArgs)
    {
        _ = sender;
        eventArgs.Handled = true;
        if (_updatingPicker)
        {
            return;
        }
        if (LayoutPicker.SelectedItem is ComboBoxItem { Tag: NewLayoutTag })
        {
            // Not a layout: put back the one that was showing, then ask for
            // a name for a new one.
            object? previous = _layoutId == null ? null : _layouts.Find(_layoutId);
            Dispatcher.BeginInvoke(() =>
            {
                _updatingPicker = true;
                LayoutPicker.SelectedItem = previous ?? LayoutPicker.Items[0];
                _updatingPicker = false;
                SaveLayoutAs_Click(this, new RoutedEventArgs(Button.ClickEvent));
            });
            return;
        }
        if (LayoutPicker.SelectedItem is not SavedMediaLayout saved)
        {
            // Detaching keeps what is on the canvas and simply stops
            // tracking a preset, so nothing is lost by choosing this.
            _layoutId = null;
            RefreshLayoutPicker();
            Render();
            return;
        }
        if (!ConfirmReplace())
        {
            RefreshLayoutPicker();
            return;
        }
        _layoutId = saved.Id;
        Apply(saved.Layout);
        _dirty = false;
        RefreshLayoutPicker();
        Render();
    }

    /// <summary>
    /// Loading a layout replaces what is on the canvas, so an arrangement
    /// that is not already a saved layout would be gone. Asking only when
    /// there is something to lose keeps the prompt meaningful.
    /// </summary>
    private bool ConfirmReplace()
    {
        if ((_layers.Count == 0 && _widgets.Count == 0)
            || (!_dirty && _layoutId != null))
        {
            return true;
        }
        return MessageBox.Show(
            this,
            LocalizationManager.Text(
                "載入版面會取代畫布上目前的內容，要繼續嗎？",
                "Loading a layout replaces what is on the canvas. Continue?"),
            LocalizationManager.Text("載入版面", "Load layout"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question) == MessageBoxResult.Yes;
    }

    private void SaveLayoutAs_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        eventArgs.Handled = true;
        if (_layers.Count == 0 && _widgets.Count == 0)
        {
            return;
        }
        var prompt = new TextPromptDialog(
            LocalizationManager.Text("儲存版面", "Save layout"),
            LocalizationManager.Text("版面名稱", "Layout name"),
            _layouts.SuggestName(DefaultLayoutName()))
        {
            Owner = this,
        };
        if (ModalBlur.ShowDialog(prompt, this) != true)
        {
            return;
        }
        SavedMediaLayout saved = _layouts.Save(
            null,
            prompt.Value,
            Current() with { LayoutId = string.Empty });
        _layoutId = saved.Id;
        _dirty = false;
        RefreshLayoutPicker();
        Render();
    }

    private const string NewLayoutTag = "new-layout";

    /// <summary>The row at the bottom of the picker that makes another
    /// layout, so the list is both where one is chosen and where one comes
    /// from.</summary>
    private ComboBoxItem NewLayoutRow()
    {
        var plus = new TextBlock
        {
            Text = "+", FontSize = 15, Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.TextProperty, "MediaLayout.SaveAs");
        var row = new ComboBoxItem
        {
            Tag = NewLayoutTag,
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { plus, label } },
        };
        row.SetResourceReference(ForegroundProperty, "MutedTextBrush");
        return row;
    }

    /// <summary>Only a saved layout can be deleted; the placeholder row
    /// has nothing behind it.</summary>
    private void LayoutRowRemove_Loaded(object sender, RoutedEventArgs eventArgs)
    {
        _ = eventArgs;
        if (sender is Button button)
            button.Visibility = button.Tag is SavedMediaLayout ? Visibility.Visible : Visibility.Collapsed;
    }

    private void LayoutRowRemove_Click(object sender, RoutedEventArgs eventArgs)
    {
        eventArgs.Handled = true;
        if (sender is not Button { Tag: SavedMediaLayout row }) return;
        LayoutPicker.IsDropDownOpen = false;
        DeleteLayout(row);
    }

    private void DeleteLayout(SavedMediaLayout? saved)
    {
        if (saved == null
            || MessageBox.Show(
                this,
                LocalizationManager.Text(
                    $"刪除版面「{saved.Name}」？目前面板上的內容不受影響。",
                    $"Delete the layout “{saved.Name}”? "
                        + "The panel keeps what it is showing."),
                LocalizationManager.Text("刪除版面", "Delete layout"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }
        _layouts.Delete(saved.Id);
        if (_layoutId == saved.Id)
        {
            _layoutId = null;
            _dirty = true;
        }
        RefreshLayoutPicker();
        Render();
    }

    private string DefaultLayoutName()
    {
        return _layers.Count > 0
            ? Path.GetFileNameWithoutExtension(_layers[0].Asset.DisplayName)
            : LocalizationManager.Text("新版面", "New layout");
    }

    // ---- closing --------------------------------------------------------

    /// <summary>
    /// The one Save, in the corner the deck editor keeps its own: an open
    /// saved layout is written back and the composition goes to the panel.
    /// Panel settings carries no Save of its own because of this.
    /// </summary>
    private void AcceptButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        eventArgs.Handled = true;
        if (_layoutId != null && _dirty)
        {
            SavedMediaLayout? existing = _layouts.Find(_layoutId);
            _layouts.Save(
                _layoutId,
                existing?.Name ?? _layouts.SuggestName(DefaultLayoutName()),
                Current() with { LayoutId = string.Empty });
            _dirty = false;
        }
        Result = Current();
        DialogResult = true;
    }

    /// <summary>
    /// Leaves the panel showing whatever it showed before. Saved layouts are
    /// untouched either way, because saving one is always explicit.
    /// </summary>
    private void CancelButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        eventArgs.Handled = true;
        DialogResult = false;
    }
}
