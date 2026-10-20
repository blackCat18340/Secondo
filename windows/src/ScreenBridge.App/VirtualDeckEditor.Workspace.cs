namespace ScreenBridge.App;

public partial class VirtualDeckEditor
{
    private IInputElement? _settingsReturnFocus;
    private IInputElement? _sheetReturnFocus;

    private void OpenDeckSettings_Click(object sender, RoutedEventArgs args)
    {
        args.Handled = true;
        OpenDeckSettings();
    }

    private void OpenDeckSettings()
    {
        _settingsReturnFocus = Keyboard.FocusedElement;
        CloseKeyPopovers();
        KeyActionsOverlay.Visibility = SoundEntryOverlay.Visibility = Visibility.Collapsed;
        DeckSettingsOverlay.Visibility = Visibility.Visible;
        DeviceOrientationComboBox.Focus();
    }

    private void CloseDeckSettings_Click(object sender, RoutedEventArgs args)
    {
        args.Handled = true;
        CloseDeckSettings();
    }

    private void CloseDeckSettings()
    {
        DeckSettingsOverlay.Visibility = Visibility.Collapsed;
        Keyboard.Focus(_settingsReturnFocus ?? DeckSettingsButton);
    }

    private void DeckSettingsOverlay_MouseDown(object sender, MouseButtonEventArgs args)
    {
        if (!ReferenceEquals(args.OriginalSource, DeckSettingsOverlay)) return;
        args.Handled = true;
        CloseDeckSettings();
    }

    private void DevicePreviewFrame_MouseDown(object sender, MouseButtonEventArgs args)
    {
        Point point = args.GetPosition(DeckCanvas);
        if (new Rect(0, 0, DeckCanvas.ActualWidth, DeckCanvas.ActualHeight).Contains(point)) return;
        args.Handled = true;
        OpenDeckSettings();
    }

    private void EditorPopover_Opened(object sender, EventArgs args) => EditorPopover.Open((System.Windows.Controls.Primitives.Popup)sender);

    private VirtualDeckButton? _stripSelection;
    private bool _stripQueued, _editingActiveColor;
    private Point _actionDragStart;
    private VirtualDeckAction? _dragAction;
    private sealed record ActionPresetChoice(LibraryActionDefinition Preset, string Press);

    private void QueueKeyStrip()
    {
        if (_stripQueued || KeyStrip == null) return;
        _stripQueued = true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
        {
            _stripQueued = false;
            PositionKeyStrip();
        }));
    }

    private void PositionKeyStrip()
    {
        if (!ReferenceEquals(_stripSelection, _selected))
        {
            KeyAppearancePopup.IsOpen = KeyIconPopup.IsOpen = KeyColorPopup.IsOpen = false;
            _stripSelection = _selected;
        }
        Border? view = DeckCanvas.Children.OfType<Border>().FirstOrDefault(v => ReferenceEquals(v.Tag, _selected) && _selected != null);
        KeyStrip.Visibility = view == null ? Visibility.Collapsed : Visibility.Visible;
        DeckSettingsButton.Visibility = view == null ? Visibility.Visible : Visibility.Collapsed;
        if (view == null)
        {
            KeyActionsOverlay.Visibility = Visibility.Collapsed;
            return;
        }
        KeyStrip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Size size = KeyStrip.DesiredSize;
        // Under the device and centred on it, where the deck's own settings
        // button stands when nothing is selected: one bar, one place, and it
        // never covers the keys you are comparing against.
        Point deck = DevicePreviewFrame.TranslatePoint(
            new Point(0, DevicePreviewFrame.ActualHeight), SelectionToolsLayer);
        // The deck scales; the strip does not. Centring it on the deck means
        // centring it on how wide the deck is drawn, which past a hundred
        // per cent is not how wide it was laid out.
        double x = deck.X + DevicePreviewFrame.ActualWidth * DeckZoom / 2 - size.Width / 2;
        x = Math.Clamp(x, 12, Math.Max(12, CanvasViewport.ActualWidth - size.Width - 12));
        double y = Math.Min(deck.Y + 16, CanvasViewport.ActualHeight - size.Height - 10);
        Canvas.SetLeft(KeyStrip, x);
        Canvas.SetTop(KeyStrip, Math.Max(8, y));
        KeyStripSwatch.Background = new SolidColorBrush(ParseColor(_selected!.Color));
        KeyStripImage.Source = LoadAssetImage(_selected.Icon);
        KeyStripImage.Visibility = KeyStripImage.Source == null ? Visibility.Collapsed : Visibility.Visible;
        KeyStripIcon.Visibility = KeyStripImage.Source == null ? Visibility.Visible : Visibility.Collapsed;
        KeyStripIcon.Data = GlyphGeometryConverter.For(VirtualDeckGlyphs.For(_selected.Icon));
        KeyActionsButton.Content = LocalizationManager.Text("動作", "Actions") + " " + _selected.Actions.Count;
    }

    /// <summary>
    /// The sheet is about one action, so it says which one.
    /// </summary>
    private void ShowActionSheetTitle()
    {
        if (ActionSheetTitleText == null) return;
        VirtualDeckAction? action = SelectedAction();
        int count = _selected?.Actions.Count ?? 0;
        int index = action == null ? -1 : (_selected?.Actions.IndexOf(action) ?? -1);
        ActionSheetTitleText.Text = action == null
            ? (string)FindResource("VirtualDeck.Actions")
            : ActionDisplayName(action);
        ActionSheetSubtitleText.Text = action == null || _selected == null
            ? string.Empty
            : string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                LocalizationManager.Text("{0} 的第 {1} 個動作，共 {2} 個", "{0} · action {1} of {2}"),
                _selected.Title.Length > 0 ? _selected.Title : LocalizationManager.Text("這顆鍵", "this key"),
                index + 1,
                count);
    }

    private void KeyActions_Click(object sender, RoutedEventArgs args)
    {
        if (_selected == null) return;
        _sheetReturnFocus = Keyboard.FocusedElement;
        CloseKeyPopovers();
        SelectSound(null);
        UpdateInspector();
        KeyActionsOverlay.Visibility = Visibility.Visible;
        ShowActionSheetTitle();
        UpdateDevicePreview();
        KeyActionsOverlay.UpdateLayout();
        if (ActionValueTextBox.IsVisible) ActionValueTextBox.Focus();
        else ActionsListBox.Focus();
        args.Handled = true;
    }

    /// <summary>
    /// Pressing the workbench rather than a key stops editing that key.
    /// </summary>
    /// <remarks>
    /// A key's own handler marks the event handled, so this only ever runs
    /// for the space around the deck.
    /// </remarks>
    private void DeckCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs args)
    {
        _ = sender;
        if (OnFooter(args.OriginalSource)) return;
        _panOrigin = args.GetPosition(CanvasViewport);
        _panMoved = false;
        _panning = true;
        CanvasViewport.CaptureMouse();
        if (_selected == null && _selectedSound == null) return;
        if (KeyActionsOverlay.Visibility == Visibility.Visible
            || DeckSettingsOverlay.Visibility == Visibility.Visible
            || SoundEntryOverlay.Visibility == Visibility.Visible)
        {
            return;
        }
        CloseKeyPopovers();
        SelectSound(null);
        _selected = null;
        UpdateInspector();
        RenderDeck();
        Keyboard.Focus(DeckCanvas);
        args.Handled = true;
    }

    private void KeyAppearance_Click(object sender, RoutedEventArgs args)
    {
        bool open = !KeyAppearancePopup.IsOpen;
        CloseKeyPopovers(); KeyAppearancePopup.IsOpen = open;
        if (open) ShowKeyPreview();
        args.Handled = true;
    }

    private void KeyIcon_Click(object sender, RoutedEventArgs args)
    {
        bool open = !KeyIconPopup.IsOpen;
        CloseKeyPopovers(); KeyIconPopup.IsOpen = open;
        if (open) IconSearchTextBox.Focus();
        args.Handled = true;
    }

    private void KeyColor_Click(object sender, RoutedEventArgs args)
    {
        bool open = !KeyColorPopup.IsOpen;
        CloseKeyPopovers(); _editingActiveColor = false;
        SetColorTarget(active: false);
        KeyColorPopup.IsOpen = open; args.Handled = true;
    }

    private void CloseKeyPopovers() => KeyAppearancePopup.IsOpen = KeyIconPopup.IsOpen = KeyColorPopup.IsOpen = false;

    private void CloseEditorSheet_Click(object sender, RoutedEventArgs args)
    {
        if (SoundEntryOverlay.Visibility == Visibility.Visible) SelectSound(null);
        KeyActionsOverlay.Visibility = SoundEntryOverlay.Visibility = Visibility.Collapsed;
        Keyboard.Focus(_sheetReturnFocus ?? KeyActionsButton); args.Handled = true;
    }

    private void EditorSheetBackdrop_MouseDown(object sender, MouseButtonEventArgs args)
    {
        if (ReferenceEquals(args.OriginalSource, sender)) CloseEditorSheet_Click(sender, args);
    }

    private bool HandleWorkspaceKey(KeyEventArgs args)
    {
        if (args.Key == Key.Escape && (KeyColorPopup.IsOpen || KeyIconPopup.IsOpen || KeyAppearancePopup.IsOpen))
        {
            var target = KeyColorPopup.IsOpen ? KeyColorButton : KeyIconPopup.IsOpen ? KeyIconButton : KeyAppearanceButton;
            CloseKeyPopovers(); target.Focus(); args.Handled = true; return true;
        }
        if (KeyActionsOverlay.Visibility != Visibility.Visible && SoundEntryOverlay.Visibility != Visibility.Visible) return false;
        if (args.Key == Key.Escape && !_capturingHotkey) { CloseEditorSheet_Click(this, args); return true; }
        // The key capture handler must still see hotkeys. Other sheet shortcuts must not delete canvas keys.
        return !_capturingHotkey;
    }

    private void DuplicateKey_Click(object sender, RoutedEventArgs args)
    {
        if (_selected == null || _page == null) return;
        VirtualDeckButton copy = CloneButton(_selected);
        copy.Id = Guid.NewGuid().ToString("N");
        if (!TryFindOpenPosition(copy, out int column, out int row))
        {
            MessageBox.Show(this, LocalizationManager.Text("沒有足夠的空間放置副本。", "There is not enough space for a duplicate."), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        copy.Column = column; copy.Row = row; _page.Buttons.Add(copy); _selected = copy;
        UpdateInspector(); RenderDeck(); args.Handled = true;
    }

    private string SelectedIconTag(string current) => (IconChoicesListBox.SelectedItem as ListBoxItem)?.Tag as string ?? current;
    private void SelectIconTag(string name) => IconChoicesListBox.SelectedItem = IconChoicesListBox.Items.OfType<ListBoxItem>().FirstOrDefault(item => string.Equals(item.Tag as string, name, StringComparison.OrdinalIgnoreCase));

    private void IconChoice_Changed(object sender, SelectionChangedEventArgs args)
    {
        if (_updatingInspector || _selected == null || IconChoicesListBox.SelectedItem is not ListBoxItem { Tag: string icon }) return;
        _selected.Icon = icon;
        PruneAssets(); RenderDeck(); UpdateInspector();
    }

    private void IconSearch_TextChanged(object sender, TextChangedEventArgs args)
    {
        if (IconChoicesListBox == null) return;
        string search = IconSearchTextBox.Text.Trim();
        foreach (ListBoxItem item in IconChoicesListBox.Items)
            item.Visibility = search.Length == 0 || (item.Tag as string ?? "").Contains(search, StringComparison.OrdinalIgnoreCase)
                || (item.ToolTip as string ?? "").Contains(search, StringComparison.OrdinalIgnoreCase) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void KeyPicker_ColorChanged(object? sender, EventArgs args)
    {
        string value = VirtualDeckColor.Hex(KeyColorPicker.SelectedColor);
        if (_selected == null) return;
        if (_editingActiveColor) _selected.ActiveColor = value;
        else _selected.Color = value;
        RenderDeck();
    }

    private void SetColorTarget(bool active)
    {
        _editingActiveColor = active;
        string color = active && !string.IsNullOrWhiteSpace(_selected?.ActiveColor) ? _selected!.ActiveColor : _selected?.Color ?? "#FFFFFF";
        IconColourRow.Background = !active ? (Brush)FindResource("EditorRuleBrush") : Brushes.Transparent;
        ActiveColourRow.Background = active ? (Brush)FindResource("EditorRuleBrush") : Brushes.Transparent;
        ResetActiveColorButton.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        if (VirtualDeckColor.TryParse(color, out int rgb)) KeyColorPicker.UpdateColor(rgb);
    }

    private void ResetActiveColor_Click(object sender, RoutedEventArgs args)
    {
        if (_selected == null) return;
        _selected.ActiveColor = string.Empty;
        SetColorTarget(active: true); RenderDeck();
    }

    private void ActionList_PreviewMouseDown(object sender, MouseButtonEventArgs args)
    {
        _actionDragStart = args.GetPosition(ActionsListBox);
        _dragAction = (ItemsControl.ContainerFromElement(ActionsListBox, args.OriginalSource as DependencyObject) as ListBoxItem)?.DataContext is ActionListEntry entry ? entry.Action : null;
    }

    private void ActionList_PreviewMouseMove(object sender, MouseEventArgs args)
    {
        if (args.LeftButton != MouseButtonState.Pressed || _dragAction == null) return;
        Point point = args.GetPosition(ActionsListBox);
        if (Math.Abs(point.X - _actionDragStart.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(point.Y - _actionDragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var action = _dragAction; _dragAction = null;
        DragDrop.DoDragDrop(ActionsListBox, new DataObject("ScreenBridge.EditorAction", action), DragDropEffects.Move);
    }

    private void ActionList_Drop(object sender, DragEventArgs args)
    {
        if (_selected == null || args.Data.GetData("ScreenBridge.EditorAction") is not VirtualDeckAction action) return;
        var target = (ItemsControl.ContainerFromElement(ActionsListBox, args.OriginalSource as DependencyObject) as ListBoxItem)?.DataContext as ActionListEntry;
        if (!_selected.Actions.Contains(action) || target == null || ReferenceEquals(target.Action, action)) return;
        int index = _selected.Actions.IndexOf(target.Action);
        _selected.Actions.Remove(action); _selected.Actions.Insert(index, action);
        RefreshActions(index); SyncLegacyAction(); args.Effects = DragDropEffects.Move; args.Handled = true;
    }

    private void ActionList_ContextMenuOpening(object sender, ContextMenuEventArgs args)
    {
        if (SelectedAction() is not { } action) return;
        var menu = new ContextMenu();
        foreach (var entry in new[] { (VirtualDeckAction.SinglePress, "VirtualDeck.PressSingle"), (VirtualDeckAction.DoublePress, "VirtualDeck.PressDouble"), (VirtualDeckAction.LongPress, "VirtualDeck.PressLong") })
        {
            var item = new MenuItem { Header = FindResource(entry.Item2), IsCheckable = true, IsChecked = action.Press == entry.Item1 };
            item.Click += (_, _) => { action.Press = entry.Item1; ActionsListBox.Items.Refresh(); SyncLegacyAction(); RenderDeck(); };
            menu.Items.Add(item);
        }
        // Dragging reorders, so the menu carries what dragging cannot say:
        // when the action fires, and taking it off the key.
        int index = _selected?.Actions.IndexOf(action) ?? -1;
        int count = _selected?.Actions.Count ?? 0;
        menu.Items.Add(new Separator());
        var up = new MenuItem { Header = FindResource("VirtualDeck.MoveUp"), IsEnabled = index > 0 };
        up.Click += (_, _) => MoveActionUpButton_Click(this, new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        menu.Items.Add(up);
        var down = new MenuItem { Header = FindResource("VirtualDeck.MoveDown"), IsEnabled = index >= 0 && index < count - 1 };
        down.Click += (_, _) => MoveActionDownButton_Click(this, new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        menu.Items.Add(down);
        var remove = new MenuItem { Header = FindResource("Common.Remove"), IsEnabled = count > 1 };
        remove.Click += (_, _) => RemoveActionButton_Click(this, new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        menu.Items.Add(remove);
        ActionsListBox.ContextMenu = menu;
        menu.PlacementTarget = ActionsListBox;
        menu.IsOpen = true;
        args.Handled = true;
    }
}

