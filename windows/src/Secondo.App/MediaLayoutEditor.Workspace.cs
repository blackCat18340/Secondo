namespace Secondo.App;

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
        BackgroundFitPanel.Visibility = _editingBackground && has ? Visibility.Visible : Visibility.Collapsed;
        SimpleHintText.Text = has && layer!.Fit == "crop" ? (string)FindResource("MediaLayout.SimpleHint") : string.Empty;
        foreach (Button button in new[] { CropButton, FitButton, FillButton })
        {
            button.Background = has && (string)button.Tag == layer!.Fit ? (Brush)FindResource("SegmentSelectedBrush") : Brushes.Transparent;
            button.Foreground = has && (string)button.Tag == layer!.Fit ? (Brush)FindResource("EditorInkBrush") : (Brush)FindResource("EditorMutedBrush");
        }
        // A widget already says what it is in its own Style field, so only a
        // picture layer needs naming here.
        SelectedLayerNameText.Text = SelectedWidget != null ? string.Empty : _selected?.Asset.DisplayName ?? string.Empty;
        SelectedLayerNameText.Visibility = SelectedLayerNameText.Text.Length == 0
            ? Visibility.Collapsed : Visibility.Visible;
        // The strip carries the selection's own settings, so like the deck's
        // key strip it is not there at all until something is selected.
        // The strip and the panel settings button stand in the same place
        // under the device, because they answer the same question: what is
        // being configured right now. Nothing selected, and that is the panel.
        bool showing = SelectedWidget != null || _selected != null;
        LayerTools.Visibility = showing ? Visibility.Visible : Visibility.Collapsed;
        PanelSettingsButton.Visibility = showing ? Visibility.Collapsed : Visibility.Visible;
        if (!showing) WidgetSectionPopup.IsOpen = false;
    }

    /// <summary>A click on the bench beside the device puts the selection
    /// down, the same as a click on an empty part of the device.</summary>
    private void Stage_MouseLeftButtonDown(object sender, MouseButtonEventArgs args)
    {
        _ = sender;
        if (SelectedItemCount == 0 && !_editingBackground) return;
        // All the way down: it used to leave the background being edited,
        // so the next click on a widget dragged the wallpaper instead and
        // the next picture dropped in replaced it.
        SelectOnly(null);
        Render();
        OverlayCanvas.Focus();
        args.Handled = true;
    }

    private void FitButton_Click(object sender, RoutedEventArgs args)
    {
        args.Handled = true;
        if (_selected is not { Cover: true } layer || sender is not Button { Tag: string fit } || layer.Fit == fit) return;
        layer.Fit = fit; Render();
    }

    private void ClearBackground_Click(object sender, RoutedEventArgs args)
    {
        args.Handled = true;
        if (_selected is not { Cover: true } layer) return;
        _layers.Remove(layer); SelectOnly(null); Render();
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
        SelectOnly(layer); Render(); return true;
    }

    private void PanelSettings_Click(object sender, RoutedEventArgs args)
    {
        WidgetSectionPopup.IsOpen = false;
        PanelSettingsOverlay.Visibility = Visibility.Visible;
        PanelBackgroundPicker.UpdateColor(VirtualDeckColor.TryParse(_backgroundColor, out int rgb) ? rgb : 0);
        ShowBackgroundHex();
        PortraitButton.Focus(); args.Handled = true;
    }

    private void ClosePanelSettings_Click(object sender, RoutedEventArgs args)
    {
        PanelBackgroundPopup.IsOpen = false;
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
        ShowBackgroundHex();
    }

    /// <summary>Set while the field and the picker are agreeing.</summary>
    private bool _syncingBackgroundHex;

    private void ShowBackgroundHex()
    {
        if (PanelBackgroundHexTextBox == null) return;
        _syncingBackgroundHex = true;
        try
        {
            PanelBackgroundHexTextBox.Text = _backgroundColor;
            PanelBackgroundSwatch.Background = (Brush)new BrushConverter().ConvertFromString(_backgroundColor)!;
        }
        finally { _syncingBackgroundHex = false; }
    }

    /// <summary>
    /// Takes the background from anywhere on screen, usually from a GIF on
    /// the canvas. The settings sheet dims everything under it, so it steps
    /// aside while the screen is captured or every colour would come out darker.
    /// </summary>
    private async void PickPanelBackground_Click(object sender, RoutedEventArgs args)
    {
        args.Handled = true;
        PanelBackgroundPopup.IsOpen = false;
        Visibility sheet = PanelSettingsOverlay.Visibility;
        PanelSettingsOverlay.Visibility = Visibility.Collapsed;
        await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Render);
        await Task.Delay(150);
        string? picked = null;
        try
        {
            picked = MediaScreenColorPicker.Pick(this);
        }
        catch (Exception error) when (error is Win32Exception or System.Runtime.InteropServices.ExternalException)
        {
            MessageBox.Show(this, LocalizationManager.Text("無法擷取螢幕顏色。", "Unable to sample the screen color."),
                (string)FindResource("MediaLayout.PickBackground"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            PanelSettingsOverlay.Visibility = sheet;
        }
        if (!VirtualDeckColor.TryParse(picked, out int rgb)) return;
        PanelBackgroundPicker.UpdateColor(rgb);
        PanelBackground_Changed(this, EventArgs.Empty);
        Render();
    }

    private void ChoosePanelBackground_Click(object sender, RoutedEventArgs args)
    {
        args.Handled = true;
        PanelBackgroundPopup.IsOpen = !PanelBackgroundPopup.IsOpen;
    }

    private void PanelBackgroundHex_TextChanged(object sender, TextChangedEventArgs args)
    {
        // Typed colours take effect as they become valid, and an incomplete
        // one is left alone rather than snapped to something else while the
        // person is still halfway through typing it.
        if (_syncingBackgroundHex) return;
        if (!VirtualDeckColor.TryParse(PanelBackgroundHexTextBox.Text, out int rgb)) return;
        if (VirtualDeckColor.Hex(rgb) == _backgroundColor) return;
        PanelBackgroundPicker.UpdateColor(rgb);
        PanelBackground_Changed(PanelBackgroundPicker, EventArgs.Empty);
    }

    private void PanelBackgroundHex_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs args) => ShowBackgroundHex();
}

