using Microsoft.Win32;

namespace ScreenBridge.App;

/// <summary>
/// The asset tray and the saved layout bar: everything that brings material
/// into the canvas or takes a finished composition back out of it.
/// </summary>
public partial class MediaLayoutEditor
{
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
    }

    private Button CreateTile(MediaLibraryItem asset)
    {
        var content = new StackPanel();
        content.Children.Add(new Border
        {
            Height = 86,
            Margin = new Thickness(0, 0, 0, 6),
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
        content.Children.Add(new TextBlock
        {
            Foreground = (Brush)FindResource("TextBrush"),
            FontSize = 11.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Text = asset.FileName,
        });
        content.Children.Add(new TextBlock
        {
            Foreground = (Brush)FindResource("MutedTextBrush"),
            FontSize = 10.5,
            Text = asset.SizeText,
        });

        var tile = new Button
        {
            Width = 132,
            Margin = new Thickness(0, 0, 10, 10),
            Padding = new Thickness(7),
            Style = (Style)FindResource("HoverSurface"),
            ToolTip = $"{asset.FileName} · {asset.SizeText}",
            Content = content,
        };
        tile.Click += (_, eventArgs) =>
        {
            eventArgs.Handled = true;
            AddLayer(asset, 0.5, 0.5);
        };
        tile.MouseRightButtonUp += (_, eventArgs) =>
        {
            eventArgs.Handled = true;
            RemoveAsset(asset);
        };
        // Dragging lets the user choose where the layer lands instead of
        // adding it to the middle and moving it afterwards. It only starts
        // past the system drag threshold, because starting on the first
        // pixel of movement swallowed the click that a plain tap needs.
        tile.PreviewMouseLeftButtonDown += (_, eventArgs) =>
            _tilePressed = eventArgs.GetPosition(this);
        tile.PreviewMouseMove += (_, eventArgs) =>
        {
            if (!_advanced
                || _draggingFromTray
                || eventArgs.LeftButton != MouseButtonState.Pressed
                || _tilePressed == null)
            {
                return;
            }
            Vector moved = eventArgs.GetPosition(this) - _tilePressed.Value;
            if (Math.Abs(moved.X)
                    < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(moved.Y)
                    < SystemParameters.MinimumVerticalDragDistance)
            {
                return;
            }
            _draggingFromTray = true;
            try
            {
                DragDrop.DoDragDrop(
                    tile,
                    new DataObject(TrayAssetFormat, asset.Path),
                    DragDropEffects.Copy);
            }
            finally
            {
                _draggingFromTray = false;
                _tilePressed = null;
            }
        };
        return tile;
    }

    /// <summary>Private clipboard format for a drag out of the tray.</summary>
    private const string TrayAssetFormat = "ScreenBridge.MediaAsset";

    private void Canvas_DragOver(object sender, DragEventArgs eventArgs)
    {
        _ = sender;
        eventArgs.Effects = eventArgs.Data.GetDataPresent(TrayAssetFormat)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        eventArgs.Handled = true;
    }

    private void Canvas_Drop(object sender, DragEventArgs eventArgs)
    {
        _ = sender;
        eventArgs.Handled = true;
        if (eventArgs.Data.GetData(TrayAssetFormat) is not string path
            || !_assets.TryGetValue(path, out MediaLibraryItem? asset))
        {
            return;
        }
        Point point = eventArgs.GetPosition(OverlayCanvas);
        AddLayer(
            asset,
            OverlayCanvas.Width > 0 ? point.X / OverlayCanvas.Width : 0.5,
            OverlayCanvas.Height > 0 ? point.Y / OverlayCanvas.Height : 0.5);
    }

    /// <summary>
    /// Drops a new layer where it was placed, sized so the whole asset is
    /// visible. Layers are never made to cover the canvas on their own; that
    /// is only ever something the user asks for.
    /// </summary>
    private void AddLayer(MediaLibraryItem asset, double centerX, double centerY)
    {
        if (TryReplaceSimpleLayer(asset))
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
                    $"從素材庫刪除「{asset.FileName}」？",
                    $"Delete “{asset.FileName}” from the library?"),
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
                LocalizationManager.Text("（未使用版面）", "(no saved layout)"),
            };
            entries.AddRange(_layouts.Layouts);
            LayoutPicker.ItemsSource = entries;
            LayoutPicker.SelectedItem = _layoutId == null
                ? entries[0]
                : _layouts.Find(_layoutId) ?? entries[0];
            DeleteLayoutButton.IsEnabled = _layoutId != null;
            SaveLayoutButton.IsEnabled = _layoutId != null;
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
        if (_layers.Count == 0 || (!_dirty && _layoutId != null))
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

    private void SaveLayout_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        eventArgs.Handled = true;
        if (_layoutId == null)
        {
            SaveLayoutAs_Click(sender, eventArgs);
            return;
        }
        SavedMediaLayout? existing = _layouts.Find(_layoutId);
        _layouts.Save(
            _layoutId,
            existing?.Name ?? _layouts.SuggestName(DefaultLayoutName()),
            Current() with { LayoutId = string.Empty });
        _dirty = false;
        RefreshLayoutPicker();
        Render();
    }

    private void SaveLayoutAs_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        eventArgs.Handled = true;
        if (_layers.Count == 0)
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

    private void DeleteLayout_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        eventArgs.Handled = true;
        if (_layoutId == null)
        {
            return;
        }
        SavedMediaLayout? saved = _layouts.Find(_layoutId);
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
        _layouts.Delete(_layoutId);
        _layoutId = null;
        _dirty = true;
        RefreshLayoutPicker();
        Render();
    }

    private string DefaultLayoutName()
    {
        return _layers.Count > 0
            ? Path.GetFileNameWithoutExtension(_layers[0].Asset.FileName)
            : LocalizationManager.Text("新版面", "New layout");
    }

    // ---- closing --------------------------------------------------------

    private void AcceptButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        eventArgs.Handled = true;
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
