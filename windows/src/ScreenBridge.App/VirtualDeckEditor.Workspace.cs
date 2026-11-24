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
        // Recording devices come and go while the editor is open, so the
        // microphone list is read when the sheet is, not once at startup.
        _ = RefreshDeckAudioAsync();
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
        // What the strip says has to be in it before it is measured. The
        // action count and the title are what make it as wide as it is, so
        // measuring first placed it on the previous key's width and it
        // stepped sideways the next time anything laid it out again.
        KeyStripSwatch.Background = new SolidColorBrush(ParseColor(_selected!.Color));
        KeyStripImage.Source = LoadAssetImage(_selected.Icon);
        KeyStripImage.Visibility = KeyStripImage.Source == null ? Visibility.Collapsed : Visibility.Visible;
        KeyStripIcon.Visibility = KeyStripImage.Source == null ? Visibility.Visible : Visibility.Collapsed;
        KeyStripIcon.Data = GlyphGeometryConverter.For(VirtualDeckGlyphs.For(_selected.Icon));
        KeyActionsButton.Content = LocalizationManager.Text("動作", "Actions") + " " + _selected.Actions.Count;

        KeyStrip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Size size = KeyStrip.DesiredSize;
        // Along the bottom of the workbench, not under the deck. Taking the
        // position from the deck meant the strip slid with every zoom and
        // drag until the clamp jammed it against an edge, leaving the bottom
        // of the window in two ragged halves.
        double x = (CanvasViewport.ActualWidth - size.Width) / 2;
        double y = CanvasViewport.ActualHeight - size.Height - 10;
        Canvas.SetLeft(KeyStrip, Math.Max(12, x));
        Canvas.SetTop(KeyStrip, Math.Max(8, y));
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
        // A heading shows while anything under it does.
        ListBoxItem? heading = null;
        foreach (ListBoxItem item in IconChoicesListBox.Items)
        {
            if (item.Tag is not string name)
            {
                heading = item;
                item.Visibility = search.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                continue;
            }
            bool match = search.Length == 0 || name.Contains(search, StringComparison.OrdinalIgnoreCase)
                || (item.ToolTip as string ?? "").Contains(search, StringComparison.OrdinalIgnoreCase);
            item.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
            if (match && heading != null) heading.Visibility = Visibility.Visible;
        }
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

    /// <summary>
    /// Dropping onto another trigger's group moves the action to that
    /// trigger; dropping onto a row inside the same group reorders it. That
    /// makes dragging the way an action changes when it runs.
    /// </summary>
    private void ActionList_Drop(object sender, DragEventArgs args)
    {
        if (_selected == null || args.Data.GetData("ScreenBridge.EditorAction") is not VirtualDeckAction action) return;
        object? target = (ItemsControl.ContainerFromElement(ActionsListBox, args.OriginalSource as DependencyObject) as ListBoxItem)?.DataContext;
        if (!_selected.Actions.Contains(action) || target == null) return;
        if (target is ActionListEntry entry && ReferenceEquals(entry.Action, action)) return;
        string press = PressOfRow(target);
        action.Press = press;
        _selected.Actions.Remove(action);
        int index = target is ActionListEntry row
            ? _selected.Actions.IndexOf(row.Action)
            : LastIndexOfPress(press) + 1;
        _selected.Actions.Insert(Math.Clamp(index, 0, _selected.Actions.Count), action);
        RefreshActions(_selected.Actions.IndexOf(action));
        SyncLegacyAction(); RenderDeck();
        args.Effects = DragDropEffects.Move; args.Handled = true;
    }

    /// <summary>Where a trigger's own run of actions ends in the key's list.</summary>
    private int LastIndexOfPress(string press)
    {
        int last = -1;
        for (int index = 0; index < (_selected?.Actions.Count ?? 0); index++)
            if (PressKey(_selected!.Actions[index]) == press) last = index;
        return last;
    }

    private void ActionRowUp_Click(object sender, RoutedEventArgs args) => MoveRowAction(sender, args, -1);

    private void ActionRowDown_Click(object sender, RoutedEventArgs args) => MoveRowAction(sender, args, 1);

    /// <summary>Moves a row within its own group. Which group it is in is
    /// changed in the editor, not by nudging it past a boundary.</summary>
    private void MoveRowAction(object sender, RoutedEventArgs args, int delta)
    {
        args.Handled = true;
        if (_selected == null || sender is not Button button || RowAction(button) is not { } action) return;
        string press = PressKey(action);
        int[] siblings = [.. Enumerable.Range(0, _selected.Actions.Count)
            .Where(index => PressKey(_selected.Actions[index]) == press)];
        int at = Array.IndexOf(siblings, _selected.Actions.IndexOf(action));
        if (at < 0) return;
        int next = at + delta;
        if (next >= 0 && next < siblings.Length)
        {
            int from = siblings[at];
            int to = siblings[next];
            _selected.Actions.RemoveAt(from);
            _selected.Actions.Insert(to, action);
            RefreshActions(to);
            SyncLegacyAction();
            RenderDeck();
            return;
        }
    }

    private void ActionRowRemove_Click(object sender, RoutedEventArgs args)
    {
        args.Handled = true;
        if (_selected == null || sender is not Button button || RowAction(button) is not { } action
            || _selected.Actions.Count <= 1) return;
        int index = _selected.Actions.IndexOf(action);
        if (index < 0) return;
        _selected.Actions.Remove(action);
        RefreshActions(Math.Min(index, _selected.Actions.Count - 1));
        SyncLegacyAction();
    }

    /// <summary>The action a row's own control belongs to, which is not
    /// necessarily the selected row.</summary>
    private static VirtualDeckAction? RowAction(Button button) =>
        (button.Tag as ActionListEntry)?.Action;

    /// <summary>The same choices as the row's own controls, for anyone who
    /// reaches for the right button out of habit. Which trigger an action
    /// belongs to is not here: that is which group it sits in.</summary>
    private void ActionList_ContextMenuOpening(object sender, ContextMenuEventArgs args)
    {
        if (SelectedAction() is not { } action) return;
        var menu = new ContextMenu();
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

