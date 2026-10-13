namespace ScreenBridge.App;

/// <summary>
/// The two levels the editor offers. Simple covers the common case — one
/// image filling the panel — and advanced reveals the canvas, layers, and
/// saved layouts for a composition.
/// </summary>
/// <remarks>
/// One window rather than two dialogs: the library, importing, thumbnails,
/// and the device-shaped preview are identical in both, so splitting would
/// duplicate all of it to change which controls are visible.
/// </remarks>
public partial class MediaLayoutEditor
{
    /// <summary>
    /// The single layer simple mode edits, or null when the layout is empty
    /// or has grown past what simple mode can express.
    /// </summary>
    private EditorLayer? SimpleLayer =>
        _layers.Count == 1 && _layers[0].Cover ? _layers[0] : null;

    /// <summary>Library plus a preview.</summary>
    private const double SimpleWidth = 1080;

    /// <summary>The same, plus the layer rail.</summary>
    private const double AdvancedWidth = 1320;

    /// <summary>Width of the preview column in simple mode.</summary>
    private const double PreviewWidth = 244;

    /// <summary>True when the layout is already what simple mode shows.</summary>
    private bool IsSimpleLayout => _widgets.Count == 0
        && (_layers.Count == 0 || SimpleLayer != null);

    private void ApplyMode()
    {
        LayoutBar.Visibility = _advanced
            ? Visibility.Visible
            : Visibility.Collapsed;
        LayerRail.Visibility = _advanced
            ? Visibility.Visible
            : Visibility.Collapsed;
        // Simple mode gives the whole window to the library and the preview,
        // the way choosing one image used to work.
        RailColumn.Width = _advanced
            ? new GridLength(320)
            : new GridLength(0);
        // Simple mode is the library with a preview beside it, the way
        // choosing one image used to work. Advanced makes the canvas the
        // hero instead, because that is what you are arranging.
        LibraryColumn.Width = _advanced
            ? new GridLength(320)
            : new GridLength(1, GridUnitType.Star);
        UpdateTrayTileWidths();
        StageColumn.Width = _advanced
            ? new GridLength(1, GridUnitType.Star)
            : new GridLength(PreviewWidth);
        if (WindowState == WindowState.Normal)
        {
            double target = _advanced ? AdvancedWidth : SimpleWidth;
            double delta = target - Width;
            Width = target;
            // Growing only to the right would walk the window off its
            // centre. Before the window is placed, Left is not meaningful
            // yet and WindowStartupLocation handles it.
            if (IsLoaded && !double.IsNaN(Left))
            {
                Left -= delta / 2;
            }
        }
        SimpleBar.Visibility = _advanced
            ? Visibility.Collapsed
            : Visibility.Visible;
        AdvancedButton.Content = _advanced
            ? (string)FindResource("MediaLayout.Simple")
            : (string)FindResource("MediaLayout.Advanced");
    }

    /// <summary>
    /// The toggle always works. Coming back from a composition keeps the
    /// bottom layer, because that is the one a single image would be.
    /// </summary>
    private void AdvancedButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        eventArgs.Handled = true;
        if (_advanced && !IsSimpleLayout)
        {
            if (MessageBox.Show(
                    this,
                    LocalizationManager.Text(
                        "簡易模式只顯示一張圖，其餘圖層會被移除。要繼續嗎？",
                        "Simple mode shows one image, so the other layers "
                            + "will be removed. Continue?"),
                    LocalizationManager.Text("切換到簡易", "Switch to simple"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                return;
            }
            _widgets.Clear();
            if (_layers.Count == 0)
            {
                _advanced = false;
                SelectOnly(null);
                Touch();
                ApplyMode();
                Render();
                return;
            }
            EditorLayer kept = _layers[0];
            kept.Cover = true;
            kept.Rotation = 0;
            // Simple mode shows the whole image; carrying a crop over from
            // a sticker would silently cut a piece off it.
            kept.Fit = "fit";
            kept.CenterX = 0.5;
            kept.CenterY = 0.5;
            _layers.Clear();
            _layers.Add(kept);
            SelectOnly(kept);
            Touch();
        }
        else if (!_advanced)
        {
            // Going the other way, a covering layer becomes a free one.
            // Leaving it covering would hand the user a layer with no
            // handles, that fills the canvas and cannot be moved.
            foreach (EditorLayer layer in _layers.Where(entry => entry.Cover))
            {
                // Take the size and position straight from where it was
                // already painting, so the switch changes what you can do
                // to the layer and nothing about how it looks.
                Rect painted = CoverRect(
                    layer,
                    CanvasFrame.Width,
                    CanvasFrame.Height);
                layer.Cover = false;
                layer.Width = painted.Width
                    / CanvasFrame.Width
                    * CanvasPixelWidth
                    / CanvasShortEdge;
                layer.CenterX =
                    (painted.X + painted.Width / 2) / CanvasFrame.Width;
                layer.CenterY =
                    (painted.Y + painted.Height / 2) / CanvasFrame.Height;
                Touch();
            }
        }
        _advanced = !_advanced;
        ApplyMode();
        Render();
    }

    private void RenderSimplePane()
    {
        EditorLayer? layer = SimpleLayer;
        bool has = layer != null;
        CropButton.IsEnabled = has;
        FitButton.IsEnabled = has;
        FillButton.IsEnabled = has;
        SimpleCentreButton.IsEnabled = has && layer?.Fit != "fill";
        SimpleClearButton.IsEnabled = has;
        SimpleHintText.Text = has
            ? layer?.Fit == "crop"
                ? (string)FindResource("MediaLayout.SimpleHint")
                : string.Empty
            : (string)FindResource("MediaLayout.PickHint");

        Brush active = (Brush)FindResource("SegmentSelectedBrush");
        Brush activeText = (Brush)FindResource("TextBrush");
        Brush inactiveText = (Brush)FindResource("MutedTextBrush");
        foreach (Button mode in new[] { CropButton, FitButton, FillButton })
        {
            bool chosen = has && (string)mode.Tag == layer!.Fit;
            mode.Background = chosen ? active : Brushes.Transparent;
            mode.Foreground = chosen ? activeText : inactiveText;
        }
    }

    private void FitButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        eventArgs.Handled = true;
        if (SimpleLayer is not EditorLayer layer
            || sender is not Button { Tag: string fit }
            || layer.Fit == fit)
        {
            return;
        }
        layer.Fit = fit;
        Touch();
        Render();
    }

    private void SimpleClear_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        eventArgs.Handled = true;
        _layers.Clear();
        SelectOnly(null);
        Touch();
        Render();
    }

    /// <summary>
    /// In simple mode picking from the library replaces the image rather
    /// than stacking another one on top, which is the whole point of the
    /// mode. The fit and focal point carry over.
    /// </summary>
    private bool TryReplaceSimpleLayer(MediaLibraryItem asset)
    {
        if (_advanced)
        {
            return false;
        }
        EditorLayer? existing = SimpleLayer;
        var layer = new EditorLayer(
            asset,
            new MediaLayer
            {
                Path = asset.Path,
                Cover = true,
                Fit = existing?.Fit ?? "fit",
                CenterX = existing?.CenterX ?? 0.5,
                CenterY = existing?.CenterY ?? 0.5,
            });
        _layers.Clear();
        _layers.Add(layer);
        SelectOnly(layer);
        Touch();
        Render();
        return true;
    }
}
