namespace ScreenBridge.App;

/// <summary>Canvas context, panel settings and non-destructive background tools.</summary>
public partial class MediaLayoutEditor
{
    private void EditorPopover_Opened(object sender, EventArgs args) => EditorPopover.Open((System.Windows.Controls.Primitives.Popup)sender);

    private bool _editingBackground;
    private EditorLayer? BackgroundLayer => _layers.FirstOrDefault(layer => layer.Cover);

    private void InitializeWorkspace()
    {
        LibraryColumn.Width = GridLength.Auto;
        StageColumn.Width = new GridLength(1, GridUnitType.Star);
        DropSurface.Width = _libraryShut ? 0 : EditorLibraryMotion.OpenWidth;
        LibraryContent.Width = EditorLibraryMotion.OpenWidth;
        LibraryHandleOffset.X = _libraryShut ? 0 : EditorLibraryMotion.OpenWidth;
        UpdateTrayTileWidths();
    }

    private void RenderBackgroundTools()
    {
        Brush selectedBrush = (Brush)FindResource("SegmentSelectedBrush");
        PortraitButton.Background = _portrait ? selectedBrush : Brushes.Transparent;
        LandscapeButton.Background = !_portrait ? selectedBrush : Brushes.Transparent;
        FlipButton.Background = _flipped ? selectedBrush : Brushes.Transparent;
        System.Windows.Automation.AutomationProperties.SetItemStatus(PortraitButton, _portrait ? LocalizationManager.Text("已選取", "Selected") : string.Empty);
        System.Windows.Automation.AutomationProperties.SetItemStatus(LandscapeButton, !_portrait ? LocalizationManager.Text("已選取", "Selected") : string.Empty);
        EditorLayer? layer = _selected?.Cover == true ? _selected : null;
        bool has = layer != null;
        CropButton.IsEnabled = FitButton.IsEnabled = FillButton.IsEnabled = SimpleClearButton.IsEnabled = has;
        SimpleCentreButton.IsEnabled = has && layer?.Fit != "fill";
        BackgroundFitPanel.Visibility = _editingBackground && has ? Visibility.Visible : Visibility.Collapsed;
        SimpleHintText.Text = has && layer!.Fit == "crop" ? (string)FindResource("MediaLayout.SimpleHint") : string.Empty;
        foreach (Button button in new[] { CropButton, FitButton, FillButton })
        {
            button.Background = has && (string)button.Tag == layer!.Fit ? (Brush)FindResource("SegmentSelectedBrush") : Brushes.Transparent;
            button.Foreground = has && (string)button.Tag == layer!.Fit ? (Brush)FindResource("EditorInkBrush") : (Brush)FindResource("EditorMutedBrush");
        }
        BackgroundModeButton.Background = _editingBackground ? (Brush)FindResource("SegmentSelectedBrush") : Brushes.Transparent;
        ForegroundModeButton.Background = !_editingBackground ? (Brush)FindResource("SegmentSelectedBrush") : Brushes.Transparent;
        SelectedLayerNameText.Text = SelectedWidget is { } widget ? WidgetKinds.FirstOrDefault(kind => kind.Key == widget.Kind)?.Label ?? widget.Kind
            : _selected?.Asset.FileName ?? LocalizationManager.Text("選取或拖入元件", "Select or drop an element");
        LayerDisplayButton.IsEnabled = SelectedWidget != null || _selected != null;
        // Shut Display when the selection is actually gone, not merely when
        // the widget cannot be found right now: this refresh also runs while
        // the layer list is being rebuilt, and closing on that slammed the
        // popover shut under whoever had it open.
        if (_selectedWidgetId == null && _selected == null) LayerDisplayPopup.IsOpen = false;
    }

    private void FitButton_Click(object sender, RoutedEventArgs args)
    {
        args.Handled = true;
        if (_selected is not { Cover: true } layer || sender is not Button { Tag: string fit } || layer.Fit == fit) return;
        layer.Fit = fit; Touch(); Render();
    }

    private void ClearBackground_Click(object sender, RoutedEventArgs args)
    {
        args.Handled = true;
        if (_selected is not { Cover: true } layer) return;
        _layers.Remove(layer); SelectOnly(null); Touch(); Render();
    }

    private bool TryPlaceBackground(MediaLibraryItem asset)
    {
        if (!_editingBackground) return false;
        if (BackgroundLayer == null && _layers.Count >= MediaLayout.MaximumLayers) return false;
        EditorLayer? existing = BackgroundLayer;
        var layer = new EditorLayer(asset, new MediaLayer
        {
            Path = asset.Path, Cover = true, Fit = existing?.Fit ?? "fit",
            CenterX = existing?.CenterX ?? .5, CenterY = existing?.CenterY ?? .5,
        });
        if (existing != null) _layers.Remove(existing);
        _layers.Insert(0, layer);
        SelectOnly(layer); Touch(); Render(); return true;
    }

    private void BackgroundMode_Click(object sender, RoutedEventArgs args)
    {
        LayerDisplayPopup.IsOpen = false;
        _editingBackground = true; SelectOnly(BackgroundLayer); Render(); args.Handled = true;
    }

    private void ForegroundMode_Click(object sender, RoutedEventArgs args)
    {
        LayerDisplayPopup.IsOpen = false;
        _editingBackground = false; SelectOnly(null); Render(); args.Handled = true;
    }

    private void LayerDisplay_Click(object sender, RoutedEventArgs args)
    {
        LayerDisplayPopup.IsOpen = !LayerDisplayPopup.IsOpen; args.Handled = true;
    }

    private void PanelSettings_Click(object sender, RoutedEventArgs args)
    {
        LayerDisplayPopup.IsOpen = false;
        PanelSettingsOverlay.Visibility = Visibility.Visible;
        PanelBackgroundPicker.UpdateColor(VirtualDeckColor.TryParse(_backgroundColor, out int rgb) ? rgb : 0);
        PortraitButton.Focus(); args.Handled = true;
    }

    private void ClosePanelSettings_Click(object sender, RoutedEventArgs args)
    {
        PanelSettingsOverlay.Visibility = Visibility.Collapsed; PanelSettingsButton.Focus(); args.Handled = true;
    }

    private void PanelSettingsBackdrop_MouseDown(object sender, MouseButtonEventArgs args)
    {
        if (ReferenceEquals(args.OriginalSource, PanelSettingsOverlay)) ClosePanelSettings_Click(sender, args);
    }

    private void PanelBackground_Changed(object? sender, EventArgs args)
    {
        _backgroundColor = VirtualDeckColor.Hex(PanelBackgroundPicker.SelectedColor);
        CanvasFrame.Background = new SolidColorBrush(Color.FromRgb((byte)(PanelBackgroundPicker.SelectedColor >> 16), (byte)(PanelBackgroundPicker.SelectedColor >> 8), (byte)PanelBackgroundPicker.SelectedColor));
        Touch();
    }
}

