using Microsoft.Win32;
using ScreenBridge.Audio;
using ScreenBridge.Host.Input;
using ScreenBridge.Monitoring;

namespace ScreenBridge.App;

public partial class VirtualDeckEditor : Window
{
    /// <summary>
    /// Derived from the cell rather than fixed, so spacing scales with the
    /// keys exactly as it does on the receiver and the desktop overlay.
    /// </summary>
    private double _gap = 12;
    private const double DragThreshold = 5;
    private VirtualDeckLayout _layout;
    private VirtualDeckProfile? _profile;
    private VirtualDeckPage? _page;
    private VirtualDeckButton? _selected;
    private Border? _draggedView;
    private Point _dragOrigin;
    private int _dragStartColumn;
    private int _dragStartRow;
    private bool _updatingInspector;
    private IReadOnlyList<SpotifyClient.SpotifyPlaylist>? _spotifyLibrary;
    private bool _updatingGridSize;
    private bool _capturingHotkey;
    private VirtualDeckButton? _clipboardButton;
    private Point _actionDragOrigin;
    private Button? _actionDragSource;
    private Button? _suppressLibraryClickSource;
    private bool _libraryDragActive;
    private readonly string _deviceName;
    private readonly int _deviceWidth;
    private readonly int _deviceHeight;
    private readonly List<MonitorSensorChoice> _monitorSensors = [];
    private readonly VirtualDeckStorage _storage;
    private readonly VirtualDeckComponentStore _componentStore;
    private IReadOnlyList<VirtualDeckComponentEntry> _componentEntries = [];
    private IReadOnlyList<LibraryActionDefinition> _libraryActions = [];
    private VirtualDeckNetworkActions.ObsCatalog? _obsCatalog;

    internal VirtualDeckEditor(
        VirtualDeckLayout source,
        string deviceName,
        int deviceWidth,
        int deviceHeight,
        VirtualDeckStorage? storage = null)
    {
        _storage = storage ?? new();
        _componentStore = new(_storage);
        InitializeTrackListPreview();
        _layout = Clone(source);
        _layout.DisplayLanguage = LocalizationManager.CurrentLanguage;
        ScreenBridge.Host.SmartHome.SmartHomeText.UseEnglish = LocalizationManager.IsEnglish;
        _deviceName = string.IsNullOrWhiteSpace(deviceName)
            ? "Android"
            : deviceName.Trim();
        _deviceWidth = deviceWidth > 0 ? deviceWidth : 1080;
        _deviceHeight = deviceHeight > 0 ? deviceHeight : 2400;
        _layout.Orientation = string.Equals(
            _layout.Orientation,
            "portrait",
            StringComparison.OrdinalIgnoreCase)
                ? "portrait"
                : "landscape";
        EnsureProfiles();
        ScreenBridge.Host.SmartHome.SmartHomeDeckControls.Normalize(_layout);
        _updatingInspector = true;
        InitializeComponent();
        ButtonTitleTextBox.TextChanged += ButtonTitle_Fit;
        ThresholdList.ItemsSource = _thresholds;
        _shellReady = true;
        ShowPhoneFrame();
        PopulateIconChoices();
        InitializeActionLibrary();
        RefreshComponentLibrary();
        RefreshSoundLibrary();
        ObsOperationComboBox.ItemsSource = ObsActionChoices();
        ObsMediaActionComboBox.ItemsSource = ObsMediaChoices();
        SyncDeckAppearanceControls();
        DeviceOrientationComboBox.Items.Clear();
        DeviceOrientationComboBox.Items.Add(new ComboBoxItem
        {
            Content = FindResource("VirtualDeck.Landscape"),
            Tag = "landscape",
        });
        DeviceOrientationComboBox.Items.Add(new ComboBoxItem
        {
            Content = FindResource("VirtualDeck.Portrait"),
            Tag = "portrait",
        });
        _updatingGridSize = true;
        ShowGridDimensions();
        _updatingGridSize = false;
        RefreshProfiles(_layout.Profiles.FirstOrDefault(
            profile => profile.Id.Equals(
                _layout.DefaultProfileId,
                StringComparison.OrdinalIgnoreCase))
            ?? _layout.Profiles[0]);
        SyncGridSizeSelectors();
        RefreshButtonSizeChoices();
        UpdateInspector();
        Loaded += (_, _) =>
        {
            UpdateDevicePreview();
            RenderKeyIcons();
            RenderDeck();
            _ = LoadMonitorSensorsAsync();
            // The device list on disk is whatever was true the last time
            // somebody scanned. Re-reading the ones already known is a round
            // trip each, and it is the difference between a bulb that is on
            // and a bulb the editor still believes is unplugged.
            _ = RefreshKnownSmartHomeAsync();
        };
        Closed += (_, _) => _spotifyTargetLifetime.Cancel();
    }

    internal VirtualDeckLayout Layout => Clone(_layout);

    private void EnsureProfiles()
    {
        _layout.Profiles ??= [];
        _layout.Pages ??= [];
        _layout.Assets ??= [];
        if (_layout.Profiles.Count == 0)
        {
            _layout.Profiles.Add(new VirtualDeckProfile
            {
                Name = "Default",
                Pages = _layout.Pages.Count > 0
                    ? _layout.Pages
                    : [new VirtualDeckPage { Name = "Main" }],
            });
        }
        if (!_layout.Profiles.Any(profile => profile.Id.Equals(
                _layout.DefaultProfileId,
                StringComparison.OrdinalIgnoreCase)))
        {
            _layout.DefaultProfileId = _layout.Profiles[0].Id;
        }
        _layout.Pages = _layout.Profiles.First(profile => profile.Id.Equals(
            _layout.DefaultProfileId,
            StringComparison.OrdinalIgnoreCase)).Pages;
    }

    private void ProfileComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (ProfileComboBox.SelectedItem is ComboBoxItem { Tag: NewProfileTag })
        {
            // Not a profile: restore the one that was showing, then add.
            VirtualDeckProfile? previous = _profile;
            Dispatcher.BeginInvoke(() =>
            {
                ProfileComboBox.SelectedItem = previous;
                AddProfile();
            });
            return;
        }
        _profile = ProfileComboBox.SelectedItem as VirtualDeckProfile;
        RefreshPages(_profile?.Pages.FirstOrDefault());
    }

    /// <summary>
    /// One row of the profile list, in whichever state it is in.
    /// </summary>
    /// <remarks>
    /// A row shows a name and three glyphs, and the row being edited shows
    /// its name in a box with the application that switches to it underneath.
    /// The parts come from the template that made the row, so each row knows
    /// only about its own profile and there is no second window anywhere.
    /// </remarks>
    private void ProfileRow_Loaded(object sender, RoutedEventArgs eventArgs)
    {
        _ = eventArgs;
        if ((sender as FrameworkElement)?.DataContext is VirtualDeckProfile profile)
        {
            ApplyProfileRow(sender, profile);
        }
    }

    private void ApplyProfileRow(object part, VirtualDeckProfile profile)
    {
        bool editing = ReferenceEquals(profile, _editingProfile);
        if (RowPart<TextBlock>(part, "ProfileRowName") is { } label)
            label.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        if (RowPart<Grid>(part, "ProfileRowApplication") is { } application)
            application.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        if (RowPart<TextBox>(part, "ProfileRowApplicationBox") is { } applicationBox)
        {
            bool previous = _updatingInspector;
            _updatingInspector = true;
            try { applicationBox.Text = profile.Application; }
            finally { _updatingInspector = previous; }
        }
        if (RowPart<TextBox>(part, "ProfileRowNameBox") is { } box)
        {
            box.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
            if (editing)
            {
                bool previous = _updatingInspector;
                _updatingInspector = true;
                try { box.Text = profile.Name; }
                finally { _updatingInspector = previous; }
                box.Focus();
                box.SelectAll();
            }
        }
    }

    /// <summary>A named part of the row that raised this event.</summary>
    private static T? RowPart<T>(object part, string name)
        where T : FrameworkElement
    {
        DependencyObject? node = part as DependencyObject;
        while (node != null && node is not ContentPresenter)
        {
            node = VisualTreeHelper.GetParent(node);
        }
        return node is ContentPresenter presenter
            ? presenter.ContentTemplate?.FindName(name, presenter) as T
            : null;
    }

    private void ProfileRowEdit_Click(object sender, RoutedEventArgs eventArgs)
    {
        eventArgs.Handled = true;
        if ((sender as FrameworkElement)?.Tag is not VirtualDeckProfile profile) return;
        _editingProfile = ReferenceEquals(profile, _editingProfile) ? null : profile;
        ProfileComboBox.SelectedItem = profile;
        ProfileComboBox.Items.Refresh();
    }

    private void ProfileRowName_TextChanged(object sender, TextChangedEventArgs eventArgs)
    {
        _ = eventArgs;
        if (_updatingInspector
            || sender is not TextBox { Tag: VirtualDeckProfile profile } box) return;
        string name = box.Text.Trim();
        if (name.Length == 0 || name.Equals(profile.Name, StringComparison.Ordinal)) return;
        profile.Name = name;
        RenderDeck();
    }

    private void ProfileRowName_KeyDown(object sender, KeyEventArgs eventArgs)
    {
        if (eventArgs.Key is not (Key.Enter or Key.Escape)) return;
        eventArgs.Handled = true;
        _editingProfile = null;
        ProfileComboBox.Items.Refresh();
        _ = sender;
    }

    /// <summary>
    /// A field inside a list row takes the click, instead of the row taking
    /// it as a choice and shutting the list.
    /// </summary>
    private void ProfileRowField_MouseDown(object sender, MouseButtonEventArgs eventArgs)
    {
        if (sender is not TextBox box || box.IsKeyboardFocusWithin) return;
        eventArgs.Handled = true;
        box.Focus();
        box.SelectAll();
    }

    private void ProfileRowDefault_Loaded(object sender, RoutedEventArgs eventArgs)
    {
        _ = eventArgs;
        if (sender is FrameworkElement { Tag: VirtualDeckProfile profile } star)
        {
            star.Opacity = profile.Id.Equals(
                _layout.DefaultProfileId, StringComparison.OrdinalIgnoreCase) ? 1 : .3;
        }
    }

    private void ProfileRowDefault_Click(object sender, RoutedEventArgs eventArgs)
    {
        eventArgs.Handled = true;
        if ((sender as FrameworkElement)?.Tag is not VirtualDeckProfile profile) return;
        _layout.DefaultProfileId = profile.Id;
        _layout.Pages = profile.Pages;
        ProfileComboBox.Items.Refresh();
    }

    private void ProfileRowRemove_Loaded(object sender, RoutedEventArgs eventArgs)
    {
        _ = eventArgs;
        if (sender is FrameworkElement remove)
        {
            // Nothing to fall back to: a deck always has one profile.
            remove.Visibility = _layout.Profiles.Count > 1
                ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void ProfileRowRemove_Click(object sender, RoutedEventArgs eventArgs)
    {
        eventArgs.Handled = true;
        if ((sender as FrameworkElement)?.Tag is not VirtualDeckProfile profile
            || _layout.Profiles.Count <= 1) return;
        int index = _layout.Profiles.IndexOf(profile);
        bool removedDefault = profile.Id.Equals(
            _layout.DefaultProfileId,
            StringComparison.OrdinalIgnoreCase);
        _layout.Profiles.Remove(profile);
        if (ReferenceEquals(profile, _editingProfile)) _editingProfile = null;
        VirtualDeckProfile selected = _layout.Profiles[
            Math.Min(index, _layout.Profiles.Count - 1)];
        if (removedDefault)
        {
            _layout.DefaultProfileId = selected.Id;
            _layout.Pages = selected.Pages;
        }
        RefreshProfiles(selected);
        PruneAssets();
    }

    private void ProfileRowApplication_TextChanged(object sender, TextChangedEventArgs eventArgs)
    {
        _ = eventArgs;
        if (_updatingInspector
            || sender is not TextBox { Tag: VirtualDeckProfile profile } box) return;
        profile.Application = box.Text.Trim();
    }

    private void ProfileRowBrowse_Click(object sender, RoutedEventArgs eventArgs)
    {
        eventArgs.Handled = true;
        if ((sender as FrameworkElement)?.Tag is not VirtualDeckProfile profile) return;
        var dialog = new OpenFileDialog
        {
            Filter = "Applications|*.exe|All files|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != true) return;
        profile.Application = dialog.FileName;
        if (RowPart<TextBox>(sender, "ProfileRowApplicationBox") is { } box)
        {
            bool previous = _updatingInspector;
            _updatingInspector = true;
            try { box.Text = profile.Application; }
            finally { _updatingInspector = previous; }
        }
    }

    /// <summary>
    /// A new profile, named straight away.
    /// </summary>
    /// <remarks>
    /// Adding one is a row at the bottom of the list that chooses them, so
    /// the list is both where a profile is picked and where another one
    /// comes from. Its settings open on the name, which is the only thing
    /// anybody wants to do with a profile called "Profile 3".
    /// </remarks>
    private void AddProfile()
    {
        if (_layout.Profiles.Count >= 32)
        {
            return;
        }
        var profile = new VirtualDeckProfile
        {
            Name = $"Profile {_layout.Profiles.Count + 1}",
            Pages = [new VirtualDeckPage { Name = "Main" }],
        };
        _layout.Profiles.Add(profile);
        _editingProfile = profile;
        RefreshProfiles(profile);
        ProfileComboBox.IsDropDownOpen = true;
    }

    /// <summary>The profiles, followed by the row that makes another one.</summary>
    /// <summary>The profile whose row is open for editing, if any.</summary>
    private VirtualDeckProfile? _editingProfile;

    private void RefreshProfiles(VirtualDeckProfile? selected)
    {
        ProfileComboBox.ItemsSource = null;
        ProfileComboBox.ItemsSource = new System.Windows.Data.CompositeCollection
        {
            new System.Windows.Data.CollectionContainer { Collection = _layout.Profiles },
            NewProfileRow(),
        };
        ProfileComboBox.SelectedItem = selected;
    }

    private ComboBoxItem NewProfileRow()
    {
        var plus = new TextBlock
        {
            Text = "+",
            Margin = new Thickness(0, 0, 8, 0),
            FontSize = 15,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.TextProperty, "VirtualDeck.AddProfile");
        var row = new ComboBoxItem
        {
            Tag = NewProfileTag,
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { plus, label } },
        };
        row.SetResourceReference(ForegroundProperty, "MutedTextBrush");
        return row;
    }

    private const string NewProfileTag = "new-profile";

    protected override void OnSourceInitialized(EventArgs eventArgs)
    {
        base.OnSourceInitialized(eventArgs);
        DarkWindowChrome.Apply(this);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs eventArgs)
    {
        if (eventArgs.Key == Key.Escape && DeckAudioMasterVolumeText is { } masterInput
            && (ReferenceEquals(eventArgs.OriginalSource, masterInput) || masterInput.IsKeyboardFocusWithin)
            && masterInput.Text != DeckAudioMasterVolumeSlider.Value.ToString("0", CultureInfo.InvariantCulture))
        {
            RefreshMasterVolumeText();
            eventArgs.Handled = true;
            return;
        }
        if (eventArgs.Key == Key.Escape && SoundboardVolumeText is { } volumeInput
            && (ReferenceEquals(eventArgs.OriginalSource, volumeInput) || volumeInput.IsKeyboardFocusWithin)
            && volumeInput.Text != SoundboardVolumeSlider.Value.ToString("0", CultureInfo.InvariantCulture))
        {
            RefreshSoundboardVolumeText();
            eventArgs.Handled = true;
            return;
        }
        if (HandleWorkspaceKey(eventArgs)) return;
        if (DeckSettingsOverlay.Visibility == Visibility.Visible)
        {
            if (eventArgs.Key == Key.Escape)
            {
                CloseDeckSettings();
                eventArgs.Handled = true;
                return;
            }
            base.OnPreviewKeyDown(eventArgs);
            return;
        }
        if (_capturingHotkey)
        {
            if (TryFormatHotkey(eventArgs.Key, out string hotkey))
            {
                ActionValueTextBox.Text = hotkey;
                _capturingHotkey = false;
                CaptureHotkeyButton.Content = FindResource(
                    "VirtualDeck.RecordKeys");
            }
            eventArgs.Handled = true;
            return;
        }
        if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase)
        {
            base.OnPreviewKeyDown(eventArgs);
            return;
        }
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)
            && eventArgs.Key == Key.C
            && _selected != null)
        {
            _clipboardButton = CloneButton(_selected);
            eventArgs.Handled = true;
        }
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)
            && eventArgs.Key == Key.V
            && _clipboardButton != null
            && _page != null)
        {
            VirtualDeckButton copy = CloneButton(_clipboardButton);
            copy.Id = Guid.NewGuid().ToString("N");
            if (TryFindOpenPosition(copy, out int column, out int row))
            {
                copy.Column = column;
                copy.Row = row;
                _page.Buttons.Add(copy);
                _selected = copy;
                UpdateInspector();
                RenderDeck();
            }
            eventArgs.Handled = true;
        }
        else if (eventArgs.Key == Key.Delete && _selected != null)
        {
            DeleteButton_Click(this, new RoutedEventArgs());
            eventArgs.Handled = true;
        }
        base.OnPreviewKeyDown(eventArgs);
    }

    private static bool TryFormatHotkey(Key key, out string value)
    {
        value = string.Empty;
        if (key is Key.LeftCtrl or Key.RightCtrl
            or Key.LeftShift or Key.RightShift
            or Key.LeftAlt or Key.RightAlt
            or Key.LWin or Key.RWin)
        {
            return false;
        }
        var parts = new List<string>();
        ModifierKeys modifiers = Keyboard.Modifiers;
        if (modifiers.HasFlag(ModifierKeys.Control))
        {
            parts.Add("CTRL");
        }
        if (modifiers.HasFlag(ModifierKeys.Shift))
        {
            parts.Add("SHIFT");
        }
        if (modifiers.HasFlag(ModifierKeys.Alt))
        {
            parts.Add("ALT");
        }
        if (modifiers.HasFlag(ModifierKeys.Windows))
        {
            parts.Add("WIN");
        }
        string keyName = key switch
        {
            >= Key.A and <= Key.Z => key.ToString().ToUpperInvariant(),
            >= Key.D0 and <= Key.D9 => key.ToString()[1..],
            >= Key.F1 and <= Key.F24 => key.ToString().ToUpperInvariant(),
            Key.Return => "ENTER",
            Key.Escape => "ESC",
            Key.Space => "SPACE",
            Key.Tab => "TAB",
            Key.Back => "BACKSPACE",
            Key.Delete => "DELETE",
            Key.Home => "HOME",
            Key.End => "END",
            Key.PageUp => "PAGEUP",
            Key.PageDown => "PAGEDOWN",
            Key.Up => "UP",
            Key.Down => "DOWN",
            Key.Left => "LEFT",
            Key.Right => "RIGHT",
            Key.Insert => "INSERT",
            Key.PrintScreen => "PRINTSCREEN",
            Key.Pause => "PAUSE",
            Key.CapsLock => "CAPSLOCK",
            Key.NumLock => "NUMLOCK",
            Key.Scroll => "SCROLLLOCK",
            Key.Apps => "APPS",
            >= Key.NumPad0 and <= Key.NumPad9 =>
                "NUMPAD" + ((int)key - (int)Key.NumPad0).ToString(
                    CultureInfo.InvariantCulture),
            Key.Multiply => "MULTIPLY",
            Key.Add => "ADD",
            Key.Subtract => "SUBTRACT",
            Key.Decimal => "DECIMAL",
            Key.Divide => "DIVIDE",
            Key.VolumeMute => "VOLUME_MUTE",
            Key.VolumeDown => "VOLUME_DOWN",
            Key.VolumeUp => "VOLUME_UP",
            Key.MediaNextTrack => "MEDIA_NEXT",
            Key.MediaPreviousTrack => "MEDIA_PREVIOUS",
            Key.MediaStop => "MEDIA_STOP",
            Key.MediaPlayPause => "MEDIA_PLAY_PAUSE",
            Key.BrowserBack => "BROWSER_BACK",
            Key.BrowserForward => "BROWSER_FORWARD",
            Key.BrowserRefresh => "BROWSER_REFRESH",
            Key.BrowserStop => "BROWSER_STOP",
            Key.BrowserSearch => "BROWSER_SEARCH",
            Key.BrowserFavorites => "BROWSER_FAVORITES",
            Key.BrowserHome => "BROWSER_HOME",
            Key.LaunchMail => "LAUNCH_MAIL",
            Key.SelectMedia => "LAUNCH_MEDIA",
            Key.LaunchApplication1 => "LAUNCH_APP1",
            Key.LaunchApplication2 => "LAUNCH_APP2",
            Key.OemSemicolon => "SEMICOLON",
            Key.OemPlus => "PLUS",
            Key.OemComma => "COMMA",
            Key.OemMinus => "MINUS",
            Key.OemPeriod => "PERIOD",
            Key.OemQuestion => "SLASH",
            Key.OemTilde => "BACKTICK",
            Key.OemOpenBrackets => "LBRACKET",
            Key.OemPipe => "BACKSLASH",
            Key.OemCloseBrackets => "RBRACKET",
            Key.OemQuotes => "QUOTE",
            _ => VirtualKeyName(key),
        };
        if (keyName.Length == 0)
        {
            return false;
        }
        parts.Add(keyName);
        value = string.Join('+', parts);
        return true;
    }

    private static string VirtualKeyName(Key key)
    {
        int virtualKey = KeyInterop.VirtualKeyFromKey(key);
        return virtualKey is > 0 and <= 0xFE
            ? $"VK_{virtualKey:X2}"
            : string.Empty;
    }

    private static VirtualDeckButton CloneButton(VirtualDeckButton source)
    {
        return JsonSerializer.Deserialize<VirtualDeckButton>(
                JsonSerializer.SerializeToUtf8Bytes(source))
            ?? throw new InvalidDataException(
                "The Virtual Deck button could not be copied.");
    }

    private void PageComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (PageComboBox.SelectedItem is ComboBoxItem { Tag: NewPageTag })
        {
            VirtualDeckPage? previous = _page;
            Dispatcher.BeginInvoke(() =>
            {
                PageComboBox.SelectedItem = previous;
                AddPageButton_Click(this, new RoutedEventArgs());
            });
            return;
        }
        _page = PageComboBox.SelectedItem as VirtualDeckPage;
        _selected = null;
        UpdateInspector();
        RenderDeck();
    }

    /// <summary>The page whose row is open for renaming, if any.</summary>
    private VirtualDeckPage? _editingPage;

    private void PageRow_Loaded(object sender, RoutedEventArgs eventArgs)
    {
        _ = eventArgs;
        if ((sender as FrameworkElement)?.DataContext is not VirtualDeckPage page) return;
        bool editing = ReferenceEquals(page, _editingPage);
        if (RowPart<TextBlock>(sender, "PageRowName") is { } label)
            label.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        if (RowPart<TextBox>(sender, "PageRowNameBox") is { } box)
        {
            box.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
            if (!editing) return;
            bool previous = _updatingInspector;
            _updatingInspector = true;
            try { box.Text = page.Name; }
            finally { _updatingInspector = previous; }
            box.Focus();
            box.SelectAll();
        }
    }

    private void PageRowEdit_Click(object sender, RoutedEventArgs eventArgs)
    {
        eventArgs.Handled = true;
        if ((sender as FrameworkElement)?.Tag is not VirtualDeckPage page) return;
        _editingPage = ReferenceEquals(page, _editingPage) ? null : page;
        PageComboBox.SelectedItem = page;
        PageComboBox.Items.Refresh();
    }

    private void PageRowName_TextChanged(object sender, TextChangedEventArgs eventArgs)
    {
        _ = eventArgs;
        if (_updatingInspector
            || sender is not TextBox { Tag: VirtualDeckPage page } box) return;
        string name = box.Text.Trim();
        if (name.Length == 0 || name.Equals(page.Name, StringComparison.Ordinal)) return;
        page.Name = name;
        RenderDeck();
    }

    private void PageRowName_KeyDown(object sender, KeyEventArgs eventArgs)
    {
        if (eventArgs.Key is not (Key.Enter or Key.Escape)) return;
        eventArgs.Handled = true;
        _editingPage = null;
        PageComboBox.Items.Refresh();
        _ = sender;
    }

    private void PageRowGrip_MouseDown(object sender, MouseButtonEventArgs eventArgs)
    {
        // The press starts a drag, not a pick of the page.
        eventArgs.Handled = true;
        if (sender is FrameworkElement { Tag: VirtualDeckPage page } grip)
            DragDrop.DoDragDrop(grip, new DataObject(typeof(VirtualDeckPage), page), DragDropEffects.Move);
    }

    private void PageRow_DragOver(object sender, DragEventArgs eventArgs)
    {
        _ = sender;
        eventArgs.Effects = eventArgs.Data.GetDataPresent(typeof(VirtualDeckPage))
            ? DragDropEffects.Move : DragDropEffects.None;
        eventArgs.Handled = true;
    }

    private void PageRow_Drop(object sender, DragEventArgs eventArgs)
    {
        eventArgs.Handled = true;
        if (eventArgs.Data.GetData(typeof(VirtualDeckPage)) is VirtualDeckPage page
            && (sender as FrameworkElement)?.DataContext is VirtualDeckPage target)
            MovePage(page, target);
    }

    /// <summary>
    /// Puts a page where another one is, the way a dragged row takes the
    /// place of the row it is dropped on. Order is what the deck pages
    /// through, and the first page is home; page keys find their page by id,
    /// so they still land on the same one.
    /// </summary>
    private void MovePage(VirtualDeckPage page, VirtualDeckPage target)
    {
        if (_profile == null || ReferenceEquals(page, target)) return;
        int to = _profile.Pages.IndexOf(target);
        if (to < 0 || !_profile.Pages.Remove(page)) return;
        _profile.Pages.Insert(to, page);
        RefreshPages(_page);
    }

    private void PageRowRemove_Loaded(object sender, RoutedEventArgs eventArgs)
    {
        _ = eventArgs;
        if (sender is FrameworkElement remove)
        {
            // A profile always keeps one page to put keys on.
            remove.Visibility = _profile?.Pages.Count > 1
                ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void PageRowRemove_Click(object sender, RoutedEventArgs eventArgs)
    {
        eventArgs.Handled = true;
        if ((sender as FrameworkElement)?.Tag is not VirtualDeckPage page
            || _profile == null || _profile.Pages.Count <= 1) return;
        int index = _profile.Pages.IndexOf(page);
        _profile.Pages.Remove(page);
        if (ReferenceEquals(page, _editingPage)) _editingPage = null;
        RefreshPages(_profile.Pages[Math.Min(index, _profile.Pages.Count - 1)]);
    }

    private void DeckCanvas_SizeChanged(
        object sender,
        SizeChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        RenderDeck();
    }

    private void CanvasViewport_SizeChanged(
        object sender,
        SizeChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        UpdateDevicePreview();
    }

    /// <summary>
    /// One key, off the phone, is this many pixels at one hundred per cent.
    /// </summary>
    private const double FixedDeckCell = VirtualDeckStyle.DesktopCell;

    /// <summary>
    /// Keep the deck centred and its resting rulers within reach.
    /// </summary>
    /// <remarks>
    /// Only the rulers reserve gutters. The frame itself lives in an
    /// unconstrained Canvas so its keys survive zooming and panning intact.
    /// </remarks>
    private void ApplyDeckGutters()
    {
        if (DevicePreviewFrame == null || CanvasViewport == null || DeviceRulerHost == null) return;
        double width = DevicePreviewFrame.Width, height = DevicePreviewFrame.Height;
        if (double.IsNaN(width) || double.IsNaN(height)) return;
        bool overruns =
            (width + DeckGutterLeft + DeckGutterRight) * DeckZoom > CanvasViewport.ActualWidth
            || (height + DeckGutterVertical * 2) * DeckZoom > CanvasViewport.ActualHeight;
        double resting = (DeckGutterLeft + DeckGutterRight) / 2;
        double left = overruns ? DeckGutterEdge : resting;
        double right = left;
        // Symmetric, because the deck is centred with no margin of its own.
        // An uneven gutter moved the rules' centre off the deck's by half
        // the difference, and they sat ten pixels to its left.
        DeviceRulerHost.Margin = new Thickness(left, 0, right, 0);
        PositionDeckFrame();
    }

    /// <summary>The gutters the deck sits inside while it still fits.</summary>
    private const double DeckGutterLeft = 124;
    private const double DeckGutterRight = 44;
    private const double DeckGutterVertical = 18;

    /// <summary>What is left of them once the deck is larger than the bench.</summary>
    private const double DeckGutterEdge = 12;

    /// <summary>The margin the deck canvas keeps inside the frame.</summary>
    private const double DeckCanvasInset = 18;

    /// <summary>
    /// The panel the keys sit on, as RenderDeck last drew it.
    /// </summary>
    /// <remarks>
    /// Not the same thing as the device around it. With the phone frame on,
    /// the frame is the phone's screen fitted to the bench by aspect ratio
    /// and has nothing to do with rows by columns, so counting off its edges
    /// put the rules out where they labelled empty screen.
    /// </remarks>
    private Size _deckPanelSize;

    private void UpdateDevicePreview()
    {
        if (CanvasViewport == null || DevicePreviewFrame == null)
        {
            return;
        }
        // The workbench keeps a gutter around the device: the library's
        // handle stands in the left one, and the device reads as an object
        // sitting on a surface rather than a panel bolted to the window.
        foreach (Border card in KeyActionsOverlay.Children.OfType<Border>().Concat(SoundEntryOverlay.Children.OfType<Border>()))
            card.MaxHeight = Math.Max(160, Math.Min(600, EditorWorkspace.ActualHeight - 56));
        double availableWidth = Math.Max(1,
            CanvasViewport.ActualWidth - (DeckGutterLeft + DeckGutterRight));
        double availableHeight = Math.Max(1, CanvasViewport.ActualHeight - 176);
        int nativeLongEdge = Math.Max(_deviceWidth, _deviceHeight);
        int nativeShortEdge = Math.Min(_deviceWidth, _deviceHeight);
        int previewWidth = _layout.Orientation == "portrait"
            ? nativeShortEdge
            : nativeLongEdge;
        int previewHeight = _layout.Orientation == "portrait"
            ? nativeLongEdge
            : nativeShortEdge;
        double width;
        double height;
        if (PhoneFrameCheckBox?.IsChecked == false && _layout.Rows > 0 && _layout.Columns > 0)
        {
            // Without the phone, this is the deck itself, and a key on a deck
            // is a fixed size: adding keys makes the deck bigger, it does not
            // make every key smaller. Three by eight and twenty-five by
            // twenty-five have the same key; only the panel differs, and
            // whatever will not fit on the workbench is reached by zooming
            // out or dragging, which is what those are for. Scaling it to
            // fit instead shrank the cell, and every floor in the key
            // painter -- the ten pixel icon, the four pixel bar -- then held
            // while the cell went on shrinking, so the contents burst their
            // tiles. A fixed cell is what keeps the arrangement still.
            double cell = FixedDeckCell;
            double gap = cell * VirtualDeckStyle.GapRatio;
            double padding = cell * VirtualDeckStyle.PanelPaddingRatio;
            width = _layout.Columns * cell
                + (_layout.Columns - 1) * gap + padding * 2 + DeckCanvasInset * 2;
            height = _layout.Rows * cell
                + (_layout.Rows - 1) * gap + padding * 2 + DeckCanvasInset * 2;
        }
        else
        {
            // Inside the phone, the screen is the limit: that is the whole
            // point of looking at it this way.
            double aspect = (double)previewWidth / previewHeight;
            width = Math.Min(availableWidth, availableHeight * aspect);
            height = width / aspect;
            if (height > availableHeight)
            {
                height = availableHeight;
                width = height * aspect;
            }
        }
        DevicePreviewFrame.Width = width;
        DevicePreviewFrame.Height = height;
        // A new deck size is a new hundred per cent.
        MeasureFit();
        DeckSettingsCard.MaxHeight = Math.Max(160, CanvasViewport.ActualHeight - 48);
        // One place decides what the device looks like. This used to run
        // after the phone-frame switch had set the background, the border
        // and the margin, and overwrote all three with the framed values --
        // so turning the phone off changed nothing anybody could see.
        bool framed = PhoneFrameCheckBox?.IsChecked != false;
        ApplyDeckGutters();
        if (framed)
        {
            DevicePreviewFrame.Background = new SolidColorBrush(
                VirtualDeckStyle.FromSpec(VirtualDeckStyle.DeckBackground));
            DevicePreviewFrame.BorderBrush = new SolidColorBrush(
                Color.FromArgb(0x66, 0, 0, 0));
            DevicePreviewFrame.BorderThickness = new Thickness(1);
            DevicePreviewFrame.CornerRadius = new CornerRadius(18);
        }
        else
        {
            // Off the phone there is no screen and no body: what is left is
            // the panel the keys sit on, which RenderDeck draws itself.
            DevicePreviewFrame.Background = Brushes.Transparent;
            DevicePreviewFrame.BorderThickness = new Thickness(0);
            DevicePreviewFrame.CornerRadius = new CornerRadius(0);
        }
        SyncRulers();
        QueueDeckViewLayout();
    }

    private void ActionSearchTextBox_TextChanged(
        object sender,
        TextChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (ActionLibraryPanel == null || _libraryActions.Count == 0)
        {
            return;
        }
        ApplyActionLibraryFilter(ActionSearchTextBox.Text.Trim());
        RefreshSoundLibrary();
    }

    private void InitializeActionLibrary()
    {
        string text(string key) => FindResource(key) as string ?? key;
        string both(string traditionalChinese, string english) =>
            LocalizationManager.Text(traditionalChinese, english);
        _libraryActions =
        [
            new("hotkey", text("VirtualDeck.Hotkey"), "hotkey", "general"),
            new("hotkeySwitch", both("快捷鍵切換", "Hotkey switch"), "hotkey", "general"),
            new("keydown", both("按住按鍵", "Hold key down"), "hotkey", "general"),
            new("keyup", both("放開按鍵", "Release key"), "hotkey", "general"),
            new("launch.application", text("VirtualDeck.OpenApplication"), "launch", "general"),
            new("launch.folder", text("VirtualDeck.OpenWindowsFolder"), "folder", "general"),
            new("url", text("VirtualDeck.Website"), "url", "general"),
            new("text", text("VirtualDeck.TypeText"), "text", "general"),

            new("media.playPause", text("VirtualDeck.PlayPause"), "play", "media"),
            new("media.previous", text("VirtualDeck.PreviousTrack"), "previous", "media"),
            new("media.next", text("VirtualDeck.NextTrack"), "next", "media"),
            new("media.stop", text("VirtualDeck.StopPlayback"), "stop", "media"),
            new("volume.mute", text("VirtualDeck.Mute"), "mute", "media"),
            new("volume.up", text("VirtualDeck.VolumeUp"), "volumeup", "media"),
            new("volume.down", text("VirtualDeck.VolumeDown"), "volumedown", "media"),
            new("volume.set", both("系統音量", "System volume"), "volumeup", "media", "#FFD7E2EA", 1, 2),
            new("microphone.toggle", text("VirtualDeck.ToggleMicrophone"), "mic", "media"),
            new("microphone.mute", text("VirtualDeck.MuteMicrophone"), "micoff", "media"),
            new("microphone.unmute", text("VirtualDeck.UnmuteMicrophone"), "micon", "media"),
            new("soundboard.play", text("VirtualDeck.SoundboardPlay"), "soundboard-play", "media", "#FFFFB45E"),
            new("soundboard.stop", text("VirtualDeck.SoundboardStop"), "soundboard-stop", "media", "#FFFF6B6B"),

            new("system.showDesktop", text("VirtualDeck.ShowDesktop"), "desktop", "system"),
            new("system.taskManager", text("VirtualDeck.TaskManager"), "tasklist", "system"),
            new("system.lock", text("VirtualDeck.LockWindows"), "lock", "system"),
            new("system.sleep", both("睡眠", "Sleep"), "sleep", "system"),
            new("system.displayOff", both("關閉螢幕", "Turn displays off"), "displayoff", "system"),
            new("system.restart", both("重新啟動", "Restart Windows"), "restart", "system"),
            new("system.shutdown", both("關機", "Shut down Windows"), "shutdown", "system"),
            new("system.signOut", both("登出 Windows", "Sign out of Windows"), "signout", "system"),
            new("system.extend", both("延伸畫面", "Extend displays"), "displayextend", "system"),
            new("system.duplicate", both("複製畫面", "Duplicate displays"), "displayduplicate", "system"),
            new("system.internal", both("只用主螢幕", "Primary screen only"), "displayinternal", "system"),
            new("system.external", both("只用外接螢幕", "Second screen only"), "monitor", "system"),
            new("brightness.set", both("螢幕亮度", "Screen brightness"), "brightness", "system", "#FFD7E2EA", 1, 2),
            new("appvolume.set", both("應用程式音量", "App volume"), "appvolume", "media", "#FFD7E2EA", 1, 2),
            new("midi.note", both("MIDI 音符", "MIDI note"), "midi", "automation"),
            new("midi.cc", both("MIDI 控制訊息", "MIDI control change"), "midi", "automation"),
            new("midi.program", both("MIDI 音色切換", "MIDI program change"), "midi", "automation"),
            new("close", text("VirtualDeck.CloseApp"), "close", "system"),
            new("windowmove", text("VirtualDeck.MoveWindow"), "windowmove", "system"),
            new("windowplace", both("視窗放到指定位置", "Place a window exactly"), "windowmove", "system"),
            new("windowmove.topleft", both("視窗左上四分之一", "Window to the top left quarter"), "windowmove", "system"),
            new("windowmove.topright", both("視窗右上四分之一", "Window to the top right quarter"), "windowmove", "system"),
            new("audiodevice", text("VirtualDeck.AudioDevice"), "audiodevice", "system"),
            new("windowhotkey", text("VirtualDeck.WindowHotkey"), "windowhotkey", "general"),
            new("script", text("VirtualDeck.RunScript"), "script", "automation"),
            new("spotify.playPause", both("Spotify 播放／暫停", "Spotify play / pause"), "play", "spotify", "#FF1DB954"),
            new("spotify.next", both("Spotify 下一首", "Spotify next"), "next", "spotify", "#FF1DB954"),
            new("spotify.previous", both("Spotify 上一首", "Spotify previous"), "previous", "spotify", "#FF1DB954"),
            new("spotify.like", both("Spotify 收藏", "Spotify save track"), "spotifylike", "spotify", "#FF1DB954"),
            new("spotify.shuffle", both("Spotify 隨機播放", "Spotify shuffle"), "spotifyshuffle", "spotify", "#FF1DB954"),
            new("spotify.volume", both("Spotify 音量", "Spotify volume"), "spotifyvolume", "spotify", "#FF1DB954", 1, 2),
            new("spotify.play", both("Spotify 播放清單", "Spotify playlist"), "spotifylist", "spotify", "#FF1DB954"),
            new("spotify.nowPlaying", both("Spotify 目前播放", "Spotify now playing"), "spotifynow", "spotify", "#FF1DB954", 2, 1),
            new("spotify.trackList", both("歌曲清單", "Track list"), "spotifylist", "spotify", "#FF1DB954", 3, 3),
            new("spotify.repeat", both("Spotify 循環模式", "Spotify repeat"), "spotifyrepeat", "spotify", "#FF1DB954"),
            new("spotify.volumeUp", both("Spotify 音量增加", "Spotify volume up"), "volumeup", "spotify", "#FF1DB954"),
            new("spotify.volumeDown", both("Spotify 音量減少", "Spotify volume down"), "volumedown", "spotify", "#FF1DB954"),
            new("spotify.seekForward", both("Spotify 快轉", "Spotify seek forward"), "seekforward", "spotify", "#FF1DB954"),
            new("spotify.seekBack", both("Spotify 倒轉", "Spotify seek back"), "seekback", "spotify", "#FF1DB954"),

            new("page", text("VirtualDeck.JumpToPage"), "jump", "navigation"),
            new("deckFolder", text("VirtualDeck.DeckFolder"), "folder", "navigation"),
            new("back", text("VirtualDeck.Back"), "back", "navigation"),
            new("home", text("VirtualDeck.Home"), "home", "navigation"),

            // Styles, not a handful of metrics. There are two dozen things
            // to watch and this listed five of them, so anything else meant
            // adding a CPU key and changing what it watched; the icon stayed
            // whatever that key was born with, which is how a GPU key came
            // to wear a screen. Pick how it should look -- the same way the
            // media panel's widget tray works -- and say what to watch in
            // the inspector, where the icon then follows the metric.
            new("monitor.text", both("監控 · 數值", "Monitor · Value"), "text", "monitoring", "#FF63DFC9"),
            new("monitor.circle", both("監控 · 環形", "Monitor · Ring"), "gauge", "monitoring", "#FF63DFC9"),
            new("monitor.linear-bar", both("監控 · 長條", "Monitor · Bar"), "chart-bar", "monitoring", "#FF63DFC9"),
            new("monitor.sparkline", both("監控 · 折線", "Monitor · Sparkline"), "chart-line", "monitoring", "#FF63DFC9"),

            new("obs.toggleStream", both("開始／停止串流", "Start / stop streaming"), "broadcast", "obs", "#FF9147FF"),
            new("obs.toggleRecord", both("開始／停止錄影", "Start / stop recording"), "record", "obs", "#FFFF4D67"),
            new("obs.toggleRecordPause", both("暫停／繼續錄影", "Pause / resume recording"), "pause", "obs", "#FFFFA64D"),
            new("obs.toggleReplayBuffer", both("切換重播緩衝", "Toggle replay buffer"), "replay", "obs", "#FF9147FF"),
            new("obs.saveReplay", both("儲存重播", "Save replay"), "save", "obs", "#FF9147FF"),
            new("obs.scene", both("切換場景", "Switch scene"), "scene", "obs", "#FF9147FF"),
            new("obs.previewScene", both("預覽場景", "Preview scene"), "preview", "obs", "#FF9147FF"),
            new("obs.sceneCollection", both("場景集合", "Scene collection"), "layers", "obs", "#FF9147FF"),
            new("obs.sourceVisibility", both("顯示／隱藏來源", "Show / hide source"), "visibility", "obs", "#FF9147FF"),
            new("obs.inputMute", both("音訊靜音", "Mute audio input"), "mute", "obs", "#FF9147FF"),
            new("obs.inputVolume", both("設定音訊音量", "Set audio input volume"), "volume", "obs", "#FF9147FF"),
            new("obs.inputVolumeUp", both("提高音訊音量", "Increase audio input volume"), "volumeup", "obs", "#FF9147FF"),
            new("obs.inputVolumeDown", both("降低音訊音量", "Decrease audio input volume"), "volumedown", "obs", "#FF9147FF"),
            new("obs.media", both("媒體來源控制", "Media source control"), "play", "obs", "#FF9147FF"),
            new("obs.studioMode", both("工作室模式", "Studio mode"), "studiomode", "obs", "#FF9147FF"),
            new("obs.transition", both("執行轉場", "Run transition"), "transition", "obs", "#FF9147FF"),
            new("obs.filter", both("顯示／隱藏濾鏡", "Enable / disable filter"), "filter", "obs", "#FF9147FF"),
            new("obs.screenshot", both("儲存螢幕截圖", "Save screenshot"), "screenshot", "obs", "#FF9147FF"),
            new("obs.chapterMarker", both("加入章節標記", "Add chapter marker"), "marker", "obs", "#FF9147FF"),
            new("obs.virtualCamera", both("虛擬攝影機", "Virtual camera"), "camera", "obs", "#FF9147FF"),

            new("http", text("VirtualDeck.HttpRequest"), "cloud", "automation"),
            new("delay", text("VirtualDeck.DelayAction"), "delay", "automation"),
            new("plugin", text("VirtualDeck.PluginAction"), "plugin", "automation"),
            new("multiActionSwitch", both("多重動作切換", "Multi Action switch"), "switch", "automation"),
            new("randomAction", both("隨機動作", "Random action"), "shuffle", "automation"),
        ];
        AppendSmartHomeLibrary();
        ApplyActionLibraryFilter(string.Empty);
    }

    private void ApplyActionLibraryFilter(string search)
    {
        if (CustomLibraryItems != null) SetLibraryGroup(CustomLibraryGroup, CustomLibraryItems, "custom", search);
        SetLibraryGroup(GeneralLibraryGroup, GeneralLibraryItems, "general", search);
        SetLibraryGroup(MediaLibraryGroup, MediaLibraryItems, "media", search);
        SetLibraryGroup(SystemLibraryGroup, SystemLibraryItems, "system", search);
        SetLibraryGroup(NavigationLibraryGroup, NavigationLibraryItems, "navigation", search);
        SetLibraryGroup(MonitoringLibraryGroup, MonitoringLibraryItems, "monitoring", search);
        SetLibraryGroup(ObsLibraryGroup, ObsLibraryItems, "obs", search);
        SetLibraryGroup(SpotifyLibraryGroup, SpotifyLibraryItems, "spotify", search);
        RefreshSpotifyConnectLabels();
        SetLibraryGroup(
            SmartHomeLibraryGroup,
            SmartHomeLibraryItems,
            "smarthome",
            search);

        // This group holds the scan button, so it stays visible when it is empty.
        // Collapsing it before a first scan hides the only way to run one.
        if (search.Length == 0 && SmartHomeLibraryGroup != null)
        {
            SmartHomeLibraryGroup.Visibility = Visibility.Visible;
        }
        RefreshSmartHomeLabels();
        SetLibraryGroup(AutomationLibraryGroup, AutomationLibraryItems, "automation", search);
        if (LibraryCountText != null)
        {
            int shown = _libraryActions.Count(action => search.Length == 0
                || action.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                || action.Id.Contains(search, StringComparison.OrdinalIgnoreCase));
            LibraryCountText.Text = string.Format(
                CultureInfo.CurrentCulture,
                LocalizationManager.Text("{0} 個", "{0}"),
                shown);
        }
    }

    private void SetLibraryGroup(
        FrameworkElement group,
        ItemsControl items,
        string groupName,
        string search)
    {
        LibraryActionDefinition[] matches = _libraryActions
            .Where(action => action.Group.Equals(
                groupName,
                StringComparison.OrdinalIgnoreCase))
            .Where(action => search.Length == 0
                || action.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                || action.Id.Contains(search, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        items.ItemsSource = matches;
        group.Visibility = matches.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        ShowLibraryGroupState(group, groupName, items, matches.Length, search.Length > 0);
    }

    /// <summary>
    /// How many components a category holds, and whether it is open.
    /// </summary>
    /// <remarks>
    /// A search opens every category that still has a match, because hiding
    /// a result inside a closed category is the same as not finding it.
    /// Otherwise only the open ones are (ShowLibraryInUse).
    /// </remarks>
    private void ShowLibraryGroupState(
        FrameworkElement group,
        string groupName,
        ItemsControl items,
        int count,
        bool searching)
    {
        if (group is not Panel panel
            || panel.Children.OfType<System.Windows.Controls.Primitives.ToggleButton>().FirstOrDefault() is not { } header)
        {
            return;
        }
        header.Tag = count.ToString(CultureInfo.CurrentCulture);
        header.DataContext = groupName;
        bool open = searching || _openLibraryGroups.Contains(groupName);
        _updatingLibraryGroups = true;
        try { header.IsChecked = open; }
        finally { _updatingLibraryGroups = false; }
        items.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        foreach (UIElement child in panel.Children.Cast<UIElement>().Skip(1))
            child.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
    }

    private readonly HashSet<string> _openLibraryGroups = new(StringComparer.OrdinalIgnoreCase);
    private bool _updatingLibraryGroups;
    private string? _libraryInUse;

    /// <summary>
    /// Design D's library: every category shut but the one the selected
    /// key's action comes from. It follows the selection only when that
    /// category changes, so one opened by hand stays open while you work
    /// in it.
    /// </summary>
    private void ShowLibraryInUse()
    {
        string? inUse = _selected?.Actions.FirstOrDefault() is { } action ? ActionGroup(action) : null;
        if (inUse == null || inUse == _libraryInUse) return;
        _libraryInUse = inUse;
        _openLibraryGroups.Clear();
        _openLibraryGroups.Add(inUse);
        if (ActionSearchTextBox?.Text.Length > 0) return;
        foreach (Panel group in ActionLibraryPanel.Children.OfType<Panel>())
        {
            if (group.Children.OfType<System.Windows.Controls.Primitives.ToggleButton>().FirstOrDefault()
                is not { DataContext: string name } header) continue;
            _updatingLibraryGroups = true;
            try { header.IsChecked = _openLibraryGroups.Contains(name); }
            finally { _updatingLibraryGroups = false; }
        }
    }

    private void LibraryGroup_Toggled(object sender, RoutedEventArgs eventArgs)
    {
        _ = eventArgs;
        if (sender is not System.Windows.Controls.Primitives.ToggleButton header
            || header.Parent is not Panel panel
            || panel.Children.OfType<ItemsControl>().FirstOrDefault() is not { } items)
        {
            return;
        }
        bool open = header.IsChecked == true;
        items.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        foreach (UIElement child in panel.Children.Cast<UIElement>().Skip(1))
            child.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (_updatingLibraryGroups || header.DataContext is not string groupName) return;
        if (open) _openLibraryGroups.Add(groupName);
        else _openLibraryGroups.Remove(groupName);
    }

    private void ActionLibraryButton_MouseDown(
        object sender,
        MouseButtonEventArgs eventArgs)
    {
        if (sender is not Button button)
        {
            return;
        }
        _actionDragOrigin = eventArgs.GetPosition(button);
        _actionDragSource = button;
        _suppressLibraryClickSource = null;
    }

    private void ActionLibraryButton_MouseMove(
        object sender,
        MouseEventArgs eventArgs)
    {
        if (sender is not Button button
            || !ReferenceEquals(button, _actionDragSource)
            || _libraryDragActive
            || eventArgs.LeftButton != MouseButtonState.Pressed
            || button.Tag is not string action)
        {
            return;
        }
        if ((eventArgs.GetPosition(button) - _actionDragOrigin).Length
            < DragThreshold)
        {
            return;
        }
        eventArgs.Handled = true;
        _libraryDragActive = true;
        _suppressLibraryClickSource = button;
        button.ReleaseMouseCapture();
        try
        {
            _ = DragDrop.DoDragDrop(button, action, DragDropEffects.Copy);
        }
        finally
        {
            _libraryDragActive = false;
            _actionDragSource = null;
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, () =>
            {
                if (ReferenceEquals(_suppressLibraryClickSource, button))
                    _suppressLibraryClickSource = null;
            });
        }
    }

    private void DeckCanvas_DragOver(
        object sender,
        DragEventArgs eventArgs)
    {
        _ = sender;
        eventArgs.Effects = DragDropEffects.None;
        if (eventArgs.Data.GetData(typeof(string)) is string action
            && TryGetLibraryDropCell(eventArgs.GetPosition(DeckCanvas), out int column, out int row))
        {
            var (width, height) = LibraryButtonSize(action);
            if (width > _layout.Columns || height > _layout.Rows) { eventArgs.Handled = true; return; }
            column = Math.Min(column, _layout.Columns - width);
            row = Math.Min(row, _layout.Rows - height);
            if (_page != null && !Overlaps(null, column, row, width, height))
                eventArgs.Effects = DragDropEffects.Copy;
        }
        eventArgs.Handled = true;
    }

    private void DeckCanvas_Drop(object sender, DragEventArgs eventArgs)
    {
        _ = sender;
        if (eventArgs.Handled) return;
        eventArgs.Handled = true;
        eventArgs.Effects = DragDropEffects.None;
        if (eventArgs.Data.GetData(typeof(string)) is not string action)
        {
            return;
        }
        if (TryGetLibraryDropCell(eventArgs.GetPosition(DeckCanvas), out int column, out int row)
            && TryAddLibraryButton(action, column, row))
            eventArgs.Effects = DragDropEffects.Copy;
    }

    private bool TryGetLibraryDropCell(Point point, out int column, out int row)
    {
        DeckGridMetrics grid = GetDeckGridMetrics();
        double step = grid.Step(_gap);
        column = row = 0;
        if (point.X < grid.Left || point.Y < grid.Top
            || point.X >= grid.Left + _layout.Columns * step - _gap
            || point.Y >= grid.Top + _layout.Rows * step - _gap)
            return false;
        column = Math.Min((int)Math.Floor((point.X - grid.Left + _gap / 2) / step), _layout.Columns - 1);
        row = Math.Min((int)Math.Floor((point.Y - grid.Top + _gap / 2) / step), _layout.Rows - 1);
        return true;
    }

    private (int Width, int Height) LibraryButtonSize(string action)
    {
        if (ComponentEntry(action) is { } component) return (component.Button.ColumnSpan, component.Button.RowSpan);
        LibraryActionDefinition? entry = _libraryActions.FirstOrDefault(
            entry => entry.Id.Equals(action, StringComparison.OrdinalIgnoreCase));
        return (Math.Clamp(entry?.Columns ?? 1, 1, _layout.Columns),
            Math.Clamp(entry?.Rows ?? 1, 1, _layout.Rows));
    }

    private void AddButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = eventArgs;
        if (_page == null || sender is not Button source)
        {
            return;
        }
        if (ReferenceEquals(source, _suppressLibraryClickSource))
        {
            eventArgs.Handled = true;
            return;
        }
        string action = source.Tag as string ?? "hotkey";
        // A sound tile inherits this handler from the action tile style —
        // EventSetters add up rather than replace — so clicking a sound used
        // to place a key AND select the entry, and the placement then cleared
        // the selection again, leaving no way to rename it or give it an
        // image. Clicking a sound only ever selects it; dragging places it.
        if (action.StartsWith(SoundPayloadPrefix, StringComparison.OrdinalIgnoreCase))
        {
            if (SoundById(action[SoundPayloadPrefix.Length..])
                is VirtualDeckAsset sound)
            {
                SelectSound(sound);
            }
            return;
        }
        _ = TryAddLibraryButton(action, null, null);
    }

    private bool TryAddLibraryButton(
        string action,
        int? requestedColumn,
        int? requestedRow)
    {
        if (_page == null)
        {
            return false;
        }
        if (ComponentEntry(action) is { } component) return AddComponent(component, requestedColumn, requestedRow);
        var candidate = NewButton(string.Empty, "hotkey", "hotkey", string.Empty);
        var (columnSpan, rowSpan) = LibraryButtonSize(action);
        candidate.ColumnSpan = columnSpan;
        candidate.RowSpan = rowSpan;
        int column;
        int row;
        if (requestedColumn is int targetColumn
            && requestedRow is int targetRow)
        {
            column = Math.Clamp(targetColumn, 0, _layout.Columns - columnSpan);
            row = Math.Clamp(targetRow, 0, _layout.Rows - rowSpan);
            if (Overlaps(candidate, column, row, columnSpan, rowSpan))
            {
                ReportNoRoom(columnSpan, rowSpan, occupied: true);
                return false;
            }
        }
        else if (!TryFindOpenPosition(candidate, out column, out row))
        {
            ReportNoRoom(columnSpan, rowSpan, occupied: false);
            return false;
        }
        VirtualDeckButton button = CreateButton(action);
        button.Column = column;
        button.Row = row;
        button.ColumnSpan = columnSpan;
        button.RowSpan = rowSpan;
        _page.Buttons.Add(button);
        SelectSound(null);
        _selected = button;
        UpdateInspector();
        RenderDeck();
        return true;
    }

    /// <summary>
    /// A component that will not fit used to make a beep and nothing else,
    /// which on a full page reads as the editor ignoring the click. Say what
    /// is wrong and what would fix it.
    /// </summary>
    private void ReportNoRoom(int columnSpan, int rowSpan, bool occupied)
    {
        System.Media.SystemSounds.Beep.Play();
        string size = columnSpan > 1 || rowSpan > 1
            ? $" ({columnSpan} × {rowSpan})"
            : string.Empty;
        string message = occupied
            ? LocalizationManager.Text(
                $"這個元件需要的位置有其他按鍵{size}。",
                $"This component would overlap another key{size}.")
            : LocalizationManager.Text(
                $"這一頁沒有空位可以放這個元件{size}。"
                    + "請先移除一顆按鍵、加大版面，或在「版面」分頁新增一頁。",
                $"This page has no room for that component{size}. "
                    + "Remove a key, enlarge the deck, or add a page in "
                    + "the Deck layout tab.");
        MessageBox.Show(
            this,
            message,
            (string)FindResource("VirtualDeck.AddButton"),
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private VirtualDeckButton CreateButton(string action)
    {
        LibraryActionDefinition? definition = _libraryActions
            .FirstOrDefault(candidate => candidate.Id.Equals(
                action,
                StringComparison.OrdinalIgnoreCase));
        string id = definition?.Id ?? action;
        string title = definition?.Name ?? string.Empty;
        string icon = definition?.Icon ?? "hotkey";

        if (id.StartsWith(SoundPayloadPrefix, StringComparison.OrdinalIgnoreCase)
            && SoundById(id[SoundPayloadPrefix.Length..])
                is VirtualDeckAsset sound)
        {
            return NewSoundButton(sound);
        }
        if (SmartHomeButton(id) is VirtualDeckButton device)
        {
            return device;
        }
        if (id.Equals("deckFolder", StringComparison.OrdinalIgnoreCase))
        {
            var folder = new VirtualDeckPage
            {
                Name = $"{LocalizationManager.Text("資料夾", "Folder")} "
                    + $"{(_profile?.Pages.Count ?? 0) + 1}",
            };
            _profile?.Pages.Add(folder);
            PageComboBox.Items.Refresh();
            VirtualDeckButton folderButton = NewButton(
                folder.Name,
                "folder",
                "page",
                folder.Id);
            folderButton.Actions.Add(new VirtualDeckAction
            {
                Type = "page",
                Value = folder.Id,
            });
            return folderButton;
        }

        if (id.Equals("page", StringComparison.OrdinalIgnoreCase))
        {
            // No page chosen, and the component library's own icon and name.
            // This used to arrive pointing at whichever page happened not to
            // be the one being edited, wearing a folder and that page's
            // name -- a key that looks configured and goes somewhere nobody
            // picked. A deck folder is the component that makes a page; this
            // one jumps to one that already exists, and which one is the
            // question it is there to ask.
            VirtualDeckButton pageButton = NewButton(title, "jump", "page", string.Empty);
            pageButton.Actions.Add(new VirtualDeckAction
            {
                Type = "page",
                Value = string.Empty,
            });
            return pageButton;
        }

        if (id.Equals("hotkeySwitch", StringComparison.OrdinalIgnoreCase))
        {
            return NewSwitchButton(
                title,
                "hotkey",
                "CTRL+SHIFT+1",
                "hotkey",
                "CTRL+SHIFT+2");
        }
        if (id.Equals("multiActionSwitch", StringComparison.OrdinalIgnoreCase))
        {
            return NewSwitchButton(title, "none", string.Empty, "none", string.Empty);
        }
        if (id.Equals("randomAction", StringComparison.OrdinalIgnoreCase))
        {
            VirtualDeckButton random = NewButton(title, icon, "none", string.Empty);
            random.ExecutionMode = VirtualDeckButton.RandomMode;
            random.Actions =
            [
                new VirtualDeckAction { Type = "none" },
                new VirtualDeckAction { Type = "none" },
            ];
            return random;
        }

        int dot = id.IndexOf('.');
        string type = dot < 0 ? id : id[..dot];
        string value = dot < 0 ? string.Empty : id[(dot + 1)..];

        // A knob or a fader is not its own kind of action: it drives one of
        // the actions that take a value, drawn as something to drag.
        string control = VirtualDeckButton.KeyControl;
        if (type.Equals("dial", StringComparison.OrdinalIgnoreCase)
            || type.Equals("fader", StringComparison.OrdinalIgnoreCase))
        {
            control = type.ToLowerInvariant();
            type = value;
            value = type.ToLowerInvariant() switch
            {
                "spotify" => "volume",
                "midi" => "cc",
                _ => "set",
            };
        }
        if (type.Equals("monitor", StringComparison.OrdinalIgnoreCase))
        {
            // The library offers the four ways a reading can be drawn, not a
            // few of the two dozen things there are to read. A key arrives
            // with nothing chosen to watch -- that is what the inspector is
            // for -- and takes the icon of whatever sensor is picked there.
            return MonitorVisualizations.Contains(value, StringComparer.OrdinalIgnoreCase)
                ? NewMonitorStyleButton(value)
                : NewMonitorButton(title, value);
        }
        if (title.Length == 0)
        {
            title = LocalizationManager.Text("快捷鍵", "Shortcut");
        }
        value = type switch
        {
            "launch" => string.Empty,
            "hotkey" or "windowhotkey" => "CTRL+SHIFT+1",
            "url" => "https://",
            "windowmove" when value.Length == 0 => "left",
            "windowplace" when value.Length == 0 => "0%,0%,50%,100%",
            _ => value,
        };
        VirtualDeckButton button = NewButton(title, icon, type, value);
        button.Control = control;
        // A key that exists to display something starts out showing it.
        button.ShowTitle = definition is { Columns: > 1 } or { Rows: > 1 };
        if (definition?.Color is { Length: > 0 } color)
        {
            button.Color = color.Length == 9
                && color.StartsWith("#FF", StringComparison.OrdinalIgnoreCase)
                    ? "#" + color[3..]
                    : color;
        }
        var configuredAction = new VirtualDeckAction
        {
            Type = type,
            Value = value,
        };
        if (id.Equals("launch.folder", StringComparison.OrdinalIgnoreCase))
        {
            configuredAction.Settings["targetKind"] = "folder";
        }
        if (type.Equals("obs", StringComparison.OrdinalIgnoreCase))
        {
            InitializeObsSettings(configuredAction);
        }
        else if (type.Equals("soundboard", StringComparison.OrdinalIgnoreCase))
        {
            InitializeSoundboardSettings(configuredAction);
        }
        button.Actions.Add(configuredAction);
        if (id is "appvolume.set" or "brightness.set" or "spotify.volume" or "volume.set")
            button.Control = VirtualDeckButton.FaderControl;
        if (id == "spotify.trackList")
        {
            button.Control = VirtualDeckButton.TrackListControl;
            button.ShowTitle = false;
            configuredAction.Settings["showArtist"] = "true";
            configuredAction.Settings["fontSize"] = "18";
            configuredAction.Settings["coverSize"] = "40";
        }
        button.Toggle = VirtualDeckButtonSemantics.HasToggleState(button);
        return button;
    }

    private static VirtualDeckButton NewSwitchButton(
        string title,
        string firstType,
        string firstValue,
        string secondType,
        string secondValue)
    {
        VirtualDeckButton button = NewButton(title, "switch", firstType, firstValue);
        button.Toggle = true;
        button.ExecutionMode = VirtualDeckButton.SwitchMode;
        button.Actions =
        [
            new VirtualDeckAction
            {
                Type = firstType,
                Value = firstValue,
                Condition = new VirtualDeckCondition { Type = "active" },
            },
            new VirtualDeckAction
            {
                Type = secondType,
                Value = secondValue,
                Condition = new VirtualDeckCondition { Type = "inactive" },
            },
        ];
        return button;
    }

    private static void InitializeObsSettings(VirtualDeckAction action)
    {
        SetDefault(action, "url", "ws://127.0.0.1:4455");
        SetDefault(action, "password", string.Empty);
        SetDefault(action, "operation", string.IsNullOrWhiteSpace(action.Value)
            ? "toggleStream" : action.Value);
        SetDefault(action, "scene", string.Empty);
        SetDefault(action, "source", string.Empty);
        SetDefault(action, "filter", string.Empty);
        SetDefault(action, "input", string.Empty);
        SetDefault(action, "transition", string.Empty);
        SetDefault(action, "transitionDuration", "300");
        SetDefault(action, "volume", "100");
        SetDefault(action, "collection", string.Empty);
        SetDefault(action, "mediaAction", "toggle");
    }

    private static void InitializeSoundboardSettings(VirtualDeckAction action)
    {
        SetDefault(action, "operation", string.IsNullOrWhiteSpace(action.Value)
            ? "play" : action.Value);
        SetDefault(action, "file", string.Empty);
        SetDefault(action, "volume", "100");
        SetDefault(action, "sound", string.Empty);
    }

    private static VirtualDeckButton NewMonitorButton(
        string title,
        string metric)
    {
        if (string.IsNullOrWhiteSpace(metric))
        {
            metric = "gpu.usage";
        }
        VirtualDeckButton button = NewButton(
            string.IsNullOrWhiteSpace(title) ? MetricLabel(metric) : title,
            MonitorButtonIcon(metric),
            "monitor",
            metric);
        var action = new VirtualDeckAction
        {
            Type = "monitor",
            Value = metric,
        };
        button.Actions.Add(action);
        InitializeMonitorSettings(action);
        MonitorSensorChoice? sensor = DefaultMonitorSensors()
            .FirstOrDefault(item => item.Key.Equals(
                metric,
                StringComparison.OrdinalIgnoreCase));
        if (sensor != null)
        {
            action.Settings["minimum"] = sensor.Minimum.ToString(
                CultureInfo.InvariantCulture);
            action.Settings["maximum"] = sensor.Maximum.ToString(
                CultureInfo.InvariantCulture);
            action.Settings["unit"] = sensor.Unit;
            action.Settings["label"] = sensor.Caption;
            action.Settings["labelMode"] = "auto";
            button.Title = sensor.Caption;
        }
        return button;
    }

    private static VirtualDeckButton NewButton(
        string title,
        string icon,
        string action,
        string value)
    {
        return new VirtualDeckButton
        {
            Title = title,
            ShowTitle = false,
            Icon = icon,
            Color = "#66E3FF",
            Action = action,
            Value = value,
        };
    }

    private void AddPageButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_profile == null || _profile.Pages.Count >= 32)
        {
            return;
        }
        var page = new VirtualDeckPage
        {
            Name = LocalizationManager.Text("頁面", "Page") + $" {_profile.Pages.Count + 1}",
        };
        _profile.Pages.Add(page);
        _editingPage = page;
        RefreshPages(page);
        PageComboBox.IsDropDownOpen = true;
    }

    /// <summary>The pages, followed by the row that makes another one.</summary>
    private void RefreshPages(VirtualDeckPage? selected)
    {
        PageComboBox.ItemsSource = null;
        if (_profile == null) return;
        PageComboBox.ItemsSource = new System.Windows.Data.CompositeCollection
        {
            new System.Windows.Data.CollectionContainer { Collection = _profile.Pages },
            NewPageRow(),
        };
        PageComboBox.SelectedItem = selected;
    }

    private ComboBoxItem NewPageRow()
    {
        var plus = new TextBlock
        {
            Text = "+",
            Margin = new Thickness(0, 0, 8, 0),
            FontSize = 15,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.TextProperty, "VirtualDeck.AddPage");
        var row = new ComboBoxItem
        {
            Tag = NewPageTag,
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { plus, label } },
        };
        row.SetResourceReference(ForegroundProperty, "MutedTextBrush");
        return row;
    }

    private const string NewPageTag = "new-page";

    private void RefreshHeaderNames()
    {
        // Profile/page names are plain persisted models, not observable view
        // models. Inline renaming must also refresh the compact closed label.
        foreach (ComboBox selector in new[] { ProfileComboBox, PageComboBox })
        {
            if (selector.Template?.FindName("SelectedName", selector) is TextBlock name)
                name.GetBindingExpression(TextBlock.TextProperty)?.UpdateTarget();
            selector.GetBindingExpression(ToolTipProperty)?.UpdateTarget();
        }
    }

    private void RenderDeck()
    {
        RefreshHeaderNames();
        if (DeckCanvas == null)
        {
            return;
        }
        DeckCanvas.Children.Clear();
        QueueKeyStrip();
        if (_page == null
            || DeckCanvas.ActualWidth <= 0
            || DeckCanvas.ActualHeight <= 0)
        {
            return;
        }
        EmptyHintText.Visibility = _page.Buttons.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        DeckGridMetrics grid = GetDeckGridMetrics();
        double panelPadding = grid.CellSize
            * VirtualDeckStyle.PanelPaddingRatio;
        double panelWidth = _layout.Columns * grid.CellSize
            + (_layout.Columns - 1) * _gap
            + panelPadding * 2;
        double panelHeight = _layout.Rows * grid.CellSize
            + (_layout.Rows - 1) * _gap
            + panelPadding * 2;
        _deckPanelSize = new Size(panelWidth, panelHeight);
        Color panelColor = ParseColor(_layout.FrameColor);
        var panel = new Border
        {
            Width = panelWidth,
            Height = panelHeight,
            CornerRadius = new CornerRadius(
                grid.CellSize * VirtualDeckStyle.PanelCornerRatio),
            Background = new SolidColorBrush(Color.FromArgb(
                (byte)Math.Round(_layout.PanelOpacity * 255),
                panelColor.R,
                panelColor.G,
                panelColor.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0, 0, 0)),
            BorderThickness = new Thickness(Math.Max(
                1,
                grid.CellSize * 0.006)),
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(panel, grid.Left - panelPadding);
        Canvas.SetTop(panel, grid.Top - panelPadding);
        DeckCanvas.Children.Add(panel);
        if (!_layout.HideEmptyKeys)
        {
            for (int row = 0; row < _layout.Rows; row++)
            {
                for (int column = 0; column < _layout.Columns; column++)
                {
                    bool occupied = _page.Buttons.Any(button =>
                        column >= button.Column
                        && column < button.Column + button.ColumnSpan
                        && row >= button.Row
                        && row < button.Row + button.RowSpan);
                    if (occupied)
                    {
                        continue;
                    }
                    var emptyKey = new VirtualDeckButton
                    {
                        Column = column,
                        Row = row,
                        Icon = string.Empty,
                    };
                    var emptyView = new Border
                    {
                        Child = new Grid { Children = { VirtualDeckStyle.Glass(_layout.LcdStyle, grid.CellSize) } },
                        IsHitTestVisible = false,
                    };
                    emptyView.Width = Math.Max(
                        1,
                        grid.CellSize);
                    emptyView.Height = emptyView.Width;
                    Canvas.SetLeft(
                        emptyView,
                        grid.Left + column * grid.Step(_gap));
                    Canvas.SetTop(
                        emptyView,
                        grid.Top + row * grid.Step(_gap));
                    ApplyKeyFace(emptyView, grid.CellSize, emptyKey, empty: true);
                    DeckCanvas.Children.Add(emptyView);
                }
            }
        }
        foreach (VirtualDeckButton button in _page.Buttons)
        {
            Border view = CreateButtonView(button);
            double rawWidth = button.ColumnSpan * grid.CellSize
                + (button.ColumnSpan - 1) * _gap;
            double rawHeight = button.RowSpan * grid.CellSize
                + (button.RowSpan - 1) * _gap;
            view.Width = Math.Max(1, rawWidth);
            view.Height = Math.Max(1, rawHeight);
            Canvas.SetLeft(
                view,
                grid.Left + button.Column * grid.Step(_gap));
            Canvas.SetTop(
                view,
                grid.Top + button.Row * grid.Step(_gap));
            ApplyKeyFace(view, grid.CellSize, button);
            DeckCanvas.Children.Add(view);
        }
        // The panel just changed size, and the rules are drawn from it.
        SyncRulers();
        // Anything that redraws the deck has changed the selected key, and
        // the popover is showing that key.
        if (KeyAppearancePopup?.IsOpen == true) ShowKeyPreview();
    }

    private DeckGridMetrics GetDeckGridMetrics()
    {
        double ratio = VirtualDeckStyle.GapRatio;
        double padding = VirtualDeckStyle.PanelPaddingRatio;
        double cellSize = Math.Max(
            1,
            Math.Min(
                DeckCanvas.ActualWidth
                    / (_layout.Columns
                        + ratio * (_layout.Columns - 1)
                        + padding * 2),
                DeckCanvas.ActualHeight
                    / (_layout.Rows
                        + ratio * (_layout.Rows - 1)
                        + padding * 2)));
        _gap = cellSize * ratio;
        double width = _layout.Columns * cellSize
            + (_layout.Columns - 1) * _gap;
        double height = _layout.Rows * cellSize
            + (_layout.Rows - 1) * _gap;
        return new DeckGridMetrics(
            Math.Max(0, (DeckCanvas.ActualWidth - width) / 2),
            Math.Max(0, (DeckCanvas.ActualHeight - height) / 2),
            cellSize);
    }

    private readonly record struct DeckGridMetrics(
        double Left,
        double Top,
        double CellSize)
    {
        internal double Step(double gap) => CellSize + gap;
    }

    private Border CreateButtonView(VirtualDeckButton button)
    {
        Color accent = PreviewControlAccent(button);
        // The preview in the appearance popover shows the key the way the
        // phone will draw it, so the editor's own selection glow is off.
        bool selected = !_previewingKey && ReferenceEquals(button, _selected);
        bool monitor = MonitorAction(button) != null;
        FrameworkElement icon = CreateButtonIcon(button, accent);
        var grid = new Grid();
        grid.Children.Add(icon);
        if (!monitor
            && !IsDisplayAction(button)
            && button.Control.Equals(
                VirtualDeckButton.KeyControl,
                StringComparison.OrdinalIgnoreCase)
            && VirtualDeckButtonSemantics.HasVisibleTitle(button))
        {
            grid.Children.Add(new TextBlock
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Foreground = new SolidColorBrush(
                    VirtualDeckStyle.FromSpec(VirtualDeckStyle.TitleColor)),
                FontWeight = FontWeights.SemiBold,
                Effect = VirtualDeckStyle.TitleShadow(),
                Text = VirtualDeckButtonSemantics.IsLightMode(button) ? PreviewLightModeTitle(button) : button.Title,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Tag = "title",
            });
            // A title saved before titles were held to their key's width:
            // the editor marks it rather than cutting it.
            if (!_previewingKey && !VirtualDeckButtonSemantics.IsLightMode(button) && TitleOverflows(button))
            {
                grid.Children.Add(new System.Windows.Shapes.Ellipse
                {
                    Width = 8,
                    Height = 8,
                    Fill = OverInk,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, 5, 5, 0),
                    Tag = "titleover",
                    ToolTip = LocalizationManager.Text(
                        "標題比這顆鍵放得下的長，選這顆鍵改短",
                        "This title is longer than the key fits; select the key to shorten it"),
                });
            }
        }
        // The glass over the art, under the editor's own marks; a knob, drawn
        // on the panel, has none.
        if (button.Control != VirtualDeckButton.DialControl)
        {
            int marks = grid.Children.OfType<FrameworkElement>().Count(mark => mark.Tag as string == "titleover");
            grid.Children.Insert(grid.Children.Count - marks,
                VirtualDeckStyle.Glass(_layout.LcdStyle, _previewCell ?? GetDeckGridMetrics().CellSize));
        }
        var result = new Border
        {
            Tag = button,
            Child = grid,
            Cursor = Cursors.Hand,
        };
        // Selection is the editor's own affordance, in its own amber, and
        // sits outside the shared key face, so a selected key still looks
        // like the key the receiver will draw. Keys themselves never glow.
        result.Effect = selected
            ? new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 10,
                ShadowDepth = 0,
                Opacity = 1,
                Color = Color.FromRgb(0xF2, 0xA9, 0x3B),
            }
            : VirtualDeckStyle.CapShadow();
        result.PreviewMouseLeftButtonDown += DeckButton_MouseDown;
        result.PreviewMouseMove += DeckButton_MouseMove;
        result.PreviewMouseLeftButtonUp += DeckButton_MouseUp;
        return result;
    }

    /// <summary>
    /// Paints a key using the shared spec, scaled to the cell it occupies.
    /// The receiver and the desktop overlay run the same numbers, so a key
    /// looks the same wherever it is shown.
    /// </summary>
    private void ApplyKeyFace(
        Border view,
        double cellSize,
        VirtualDeckButton button,
        bool empty = false)
    {
        bool? toggleState = PreviewToggleState(button);
        bool toggle = VirtualDeckButtonSemantics.HasToggleState(button) && toggleState.HasValue;
        double scale = Math.Min(
            1.35,
            1 + (Math.Min(button.ColumnSpan, button.RowSpan) - 1) * 0.22);
        double visualUnit = cellSize * scale;
        double corner = cellSize * VirtualDeckStyle.CornerRatio;
        double inset = VirtualDeckStyle.LcdInset(cellSize);
        double lcdCorner = VirtualDeckStyle.LcdCorner(cellSize);
        view.CornerRadius = new CornerRadius(corner);
        // The border band is the cap; the art inside is clipped to the LCD.
        if (view.Child is FrameworkElement face)
        {
            face.Clip = new RectangleGeometry(
                new Rect(0, 0, Math.Max(0, view.Width - inset * 2), Math.Max(0, view.Height - inset * 2)),
                lcdCorner,
                lcdCorner);
        }
        view.Background = empty
            ? VirtualDeckStyle.LcdBrush(VirtualDeckStyle.LcdEmpty, VirtualDeckStyle.LcdEmpty)
            : toggle && toggleState == true && VirtualDeckColor.Mode(button).Length == 0
                ? VirtualDeckStyle.LitLcd(PreviewControlAccent(button))
                : VirtualDeckStyle.LcdBrush();
        view.BorderBrush = VirtualDeckStyle.CapBrush;
        view.BorderThickness = new Thickness(inset);
        if (!empty && button.Control == VirtualDeckButton.DialControl)
        {
            // A knob is drawn straight on the panel: no LCD, no cap.
            view.Background = Brushes.Transparent;
            view.BorderBrush = Brushes.Transparent;
            view.BorderThickness = new Thickness(0);
            if (view.Child is FrameworkElement knob) knob.Clip = null;
            if (view.Effect is System.Windows.Media.Effects.DropShadowEffect { Color: var shade } && shade == Colors.Black)
                view.Effect = null;
        }

        bool hasTitle = VirtualDeckButtonSemantics.HasVisibleTitle(button);
        double iconBox = visualUnit * (hasTitle
            ? VirtualDeckStyle.IconWithTitleRatio
            : VirtualDeckStyle.IconRatio) * button.IconSize;
        if (view.Child is Grid content)
        {
            foreach (UIElement child in content.Children)
            {
                // A photo fills the LCD; an app icon takes the icon box, a
                // logo the smaller box a built-in mark is drawn in.
                if (child is Image image && (image.Tag as string) != "keypicture")
                {
                    image.Width = image.Height = iconBox
                        * ((image.Tag as string) == "keylogo" ? VirtualDeckStyle.LogoShare : 1);
                }
                else if (child is Image picture)
                {
                    // A photo zooms about its centre; the LCD's clip crops it.
                    picture.RenderTransformOrigin = new Point(.5, .5);
                    picture.RenderTransform = new ScaleTransform(button.IconSize, button.IconSize);
                }
                else if (child is TextBlock text
                    && (text.Tag as string) == "title")
                {
                    text.FontSize = Math.Max(
                        1,
                        visualUnit * VirtualDeckStyle.TitleRatio);
                    text.Margin = new Thickness(
                        cellSize * 0.08,
                        0,
                        cellSize * 0.08,
                        cellSize * VirtualDeckStyle.TitleBaselineRatio * 0.5);
                }
                else if (child is TextBlock glyph && (glyph.Tag as string) != "statebadge")
                {
                    glyph.FontSize = iconBox;
                }
                else if (child is System.Windows.Shapes.Path shape)
                {
                    // The drawn icon was fixed at one pixel size whatever the
                    // key, so the same key looked different wherever it was
                    // drawn at a different scale — on the canvas, and in the
                    // appearance preview beside it.
                    shape.Width = shape.Height = iconBox * VirtualDeckGlyphs.InkRatio;
                }
            }
        }
    }

    /// <summary>
    /// Repaint the keys already on the canvas where they stand.
    /// </summary>
    /// <remarks>
    /// A device reporting its state is not a layout change. This used to
    /// call <c>RenderDeck</c>, which clears the canvas and builds every key
    /// again -- and because the refresh is a network round trip per device
    /// started from Loaded, it lands a second or more later, by which time
    /// the pointer may be holding a key. Rebuilding the canvas then threw
    /// away the very element being dragged, so the drag died on its own.
    /// </remarks>
    private void RepaintKeyFaces()
    {
        if (DeckCanvas == null || _page == null) return;
        double cell = GetDeckGridMetrics().CellSize;
        foreach (Border view in DeckCanvas.Children.OfType<Border>())
        {
            if (view.Tag is VirtualDeckButton button) ApplyKeyFace(view, cell, button);
        }
    }

    private static Color PreviewControlAccent(VirtualDeckButton button)
    {
        if (VirtualDeckColor.Mode(button) != "temperature") return ParseColor(button.Color);
        var (minimum, maximum) = VirtualDeckColor.TemperatureRange(button);
        return VirtualDeckColorFace.ColorFromRgb(VirtualDeckColor.Temperature((minimum + maximum) / 2));
    }

    private static bool? PreviewToggleState(VirtualDeckButton button)
    {
        // A playlist key is not a switch, and the editor has no way of
        // knowing what is playing: drawn as one it was red on every deck.
        if (VirtualDeckButtonSemantics.LightsWhenActive(button)) return null;
        VirtualDeckAction? action = button.Actions.FirstOrDefault(action =>
            action.Type.Equals("smarthome", StringComparison.OrdinalIgnoreCase));
        if (action == null) return false;
        action.Settings.TryGetValue("device", out string? deviceId);
        action.Settings.TryGetValue("capability", out string? capabilityId);
        var device = ScreenBridge.Host.SmartHome.SmartHome.Find(deviceId ?? "");
        var capability = device?.Capability(capabilityId ?? "power");
        if (device?.Readiness != ScreenBridge.Host.SmartHome.SmartHomeReadiness.Ready) return null;
        return bool.TryParse(capability?.Value, out bool active) ? active : device.IsOn;
    }

    private static string PreviewLightModeTitle(VirtualDeckButton button)
    {
        VirtualDeckAction? action = button.Actions.FirstOrDefault(action => action.Type == "smarthome");
        string? mode = ScreenBridge.Host.SmartHome.SmartHome.Find(action == null ? "" : Setting(action, "device"))?.CurrentLightMode;
        return mode switch { "rgb" => LocalizationManager.Text("彩光", "Colour"),
            "white" => LocalizationManager.Text("日光", "White"), _ => LocalizationManager.Text("模式", "Mode") };
    }

    private FrameworkElement CreateButtonIcon(
        VirtualDeckButton button,
        Color accent)
    {
        if (button.Control == VirtualDeckButton.TrackListControl)
        {
            var tracks = new VirtualDeckTrackListFace { IsHitTestVisible = false };
            tracks.Update(button, TrackListPreviewState(button), GetDeckGridMetrics().CellSize);
            return tracks;
        }
        VirtualDeckAction? monitor = MonitorAction(button);
        if (monitor != null)
        {
            VirtualDeckMonitorState state = CreateMonitorPreview(button, monitor);
            return new VirtualDeckMonitorView(
                state,
                VirtualDeckColor.Threshold(monitor, state.Value, button.Color),
                button.ShowTitle)
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
            };
        }
        if (button.Control == VirtualDeckButton.ColorControl)
            return new VirtualDeckColorFace(VirtualDeckColor.Initial(button))
            { Title = button.Title, ShowTitle = button.ShowTitle, IsHitTestVisible = false };
        if (!button.Control.Equals(
            VirtualDeckButton.KeyControl,
            StringComparison.OrdinalIgnoreCase))
        {
            var dial = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
            };
            VirtualDeckDialFace.Build(
                dial,
                button,
                0.5,
                new SolidColorBrush(accent),
                GetDeckGridMetrics().CellSize);
            return dial;
        }
        if (IsDisplayAction(button))
        {
            var face = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
            };
            BuildSpotifyDisplayPreview(face, button, accent);
            return face;
        }
        string? assetId = VirtualDeckAsset.ReferencedId(button.Icon);
        VirtualDeckAsset? asset = assetId == null
            ? null
            : _layout.Assets.FirstOrDefault(entry => entry.Id.Equals(
                assetId,
                StringComparison.OrdinalIgnoreCase));
        if (asset != null
            && !asset.Mime.Equals(
                "image/svg+xml",
                StringComparison.OrdinalIgnoreCase)
            && File.Exists(asset.Path))
        {
            // A photo is the key's face, edge to edge; an app icon or a
            // logo stands on the LCD (see VirtualDeckAsset.Art).
            return asset.Art == "photo"
                ? new Image
                {
                    Source = new System.Windows.Media.Imaging.BitmapImage(new Uri(asset.Path)),
                    Stretch = Stretch.UniformToFill,
                    Tag = "keypicture",
                }
                : new Image
                {
                    Source = new System.Windows.Media.Imaging.BitmapImage(
                        new Uri(asset.Path)),
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Tag = asset.Art == "logo" ? "keylogo" : "keyimage",
                };
        }
        // A shape, sized the way the deck sizes it: the drawing fills what it
        // is given, where the font it replaced drew about two thirds of its
        // size in ink.
        return new System.Windows.Shapes.Path
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Stretch = Stretch.Uniform,
            Width = 38 * VirtualDeckGlyphs.InkRatio,
            Height = 38 * VirtualDeckGlyphs.InkRatio,
            // The key stores a colour and the component library sets one when
            // the key is made; painting every glyph the same near-white threw
            // both away, so a coloured component looked colourless the moment
            // it landed on the deck.
            // A switch the editor knows to be off greys its mark, as the deck does.
            Fill = VirtualDeckButtonSemantics.HasToggleState(button) && PreviewToggleState(button) == false
                ? VirtualDeckStyle.GlyphOffBrush
                : new SolidColorBrush(ParseColor(button.Color)),
            Data = GlyphGeometryConverter.For(VirtualDeckGlyphs.For(button.Icon)),
        };
    }

    /// <summary>
    /// A key that shows what is playing, rather than doing something. The
    /// editor draws these in full, the way the monitoring keys are drawn,
    /// so the arrangement can be judged here instead of on the deck.
    /// </summary>
    private static bool IsDisplayAction(VirtualDeckButton button)
    {
        return button.Actions
            .Append(new VirtualDeckAction
            {
                Type = button.Action,
                Value = button.Value,
            })
            .Any(action => action.Type.Equals(
                    "spotify",
                    StringComparison.OrdinalIgnoreCase)
                && (action.Value.Equals(
                        "nowPlaying",
                        StringComparison.OrdinalIgnoreCase)
                    || action.Value.Equals(
                        "play",
                        StringComparison.OrdinalIgnoreCase)));
    }

    private static bool IsPlaylistAction(VirtualDeckButton button)
    {
        return button.Actions
            .Append(new VirtualDeckAction
            {
                Type = button.Action,
                Value = button.Value,
            })
            .Any(action => action.Type.Equals(
                    "spotify",
                    StringComparison.OrdinalIgnoreCase)
                && action.Value.Equals(
                    "play",
                    StringComparison.OrdinalIgnoreCase));
    }

    private static VirtualDeckState DisplayPreview(bool playlist = false)
    {
        if (playlist)
        {
            return new VirtualDeckState
            {
                Enabled = true,
                Active = false,
                Title = LocalizationManager.Text(
                    "\u64ad\u653e\u6e05\u55ae",
                    "Playlist"),
                Progress = -1,
            };
        }
        return new VirtualDeckState
        {
            Enabled = true,
            Active = true,
            Title = LocalizationManager.Text("\u6b4c\u540d", "Track title"),
            Subtitle = LocalizationManager.Text("\u6b4c\u624b", "Artist"),
            Progress = 0.42,
        };
    }

    private static VirtualDeckAction? MonitorAction(VirtualDeckButton button)
    {
        VirtualDeckAction? action = button.Actions.FirstOrDefault(item =>
            item.Type.Equals("monitor", StringComparison.OrdinalIgnoreCase));
        if (action != null)
        {
            return action;
        }
        return button.Action.Equals("monitor", StringComparison.OrdinalIgnoreCase)
            ? new VirtualDeckAction { Type = "monitor", Value = button.Value }
            : null;
    }

    private static VirtualDeckMonitorState CreateMonitorPreview(
        VirtualDeckButton button,
        VirtualDeckAction action)
    {
        InitializeMonitorSettings(action);
        double minimum = action.GetNumber("minimum", 0);
        double maximum = action.GetNumber("maximum", 100);
        if (maximum <= minimum)
        {
            maximum = minimum + 100;
        }
        double value = PreviewMetricValue(action.Value, minimum, maximum);
        return new VirtualDeckMonitorState
        {
            Metric = action.Value,
            Visualization = action.GetSetting("visualization", "circle"),
            Value = value,
            Minimum = minimum,
            Maximum = maximum,
            Unit = Setting(action, "unit"),
            Label = VirtualDeckMonitorIdentity.ResolveLabel(action, button.Title, !LocalizationManager.IsEnglish),
            Decimals = Math.Clamp(action.GetInteger("decimals", 0), 0, 3),
            History = PreviewHistory(minimum, maximum),
            TrackColor = action.GetSetting("trackColor", "#2B393F"),
        };
    }

    private static double PreviewMetricValue(
        string metric,
        double minimum,
        double maximum)
    {
        if (string.IsNullOrWhiteSpace(metric))
        {
            return minimum + (maximum - minimum) * 0.67;
        }
        double value = metric.ToLowerInvariant() switch
        {
            "gpu.usage" => 73,
            "gpu.temperature" => 67,
            "gpu.power" => 220,
            "gpu.clock" => 1980,
            "gpu.memory.usage" => 54,
            "cpu.usage" => 42,
            "cpu.temperature" => 58,
            "cpu.power" => 95,
            "cpu.clock" => 4800,
            "memory.usage" => 61,
            "memory.used" => 18.6,
            "memory.available" => 13.4,
            "storage.temperature" => 46,
            "storage.usage" => 68,
            "network.download" => 125,
            "network.upload" => 24,
            "battery.level" => 76,
            _ => minimum + (maximum - minimum) * 0.67,
        };
        return Math.Clamp(value, minimum, maximum);
    }

    private static double[] PreviewHistory(
        double minimum,
        double maximum)
    {
        double[] fractions = [.38, .45, .41, .58, .52, .67, .61, .73];
        double range = maximum - minimum;
        return fractions.Select(fraction => minimum + range * fraction).ToArray();
    }

    private void DeckButton_MouseDown(
        object sender,
        MouseButtonEventArgs eventArgs)
    {
        if (sender is not Border view
            || view.Tag is not VirtualDeckButton button)
        {
            return;
        }
        // Touching a key takes the inspector column back from the library.
        SelectSound(null);
        _selected = button;
        _dragOrigin = eventArgs.GetPosition(DeckCanvas);
        _dragStartColumn = button.Column;
        _dragStartRow = button.Row;
        UpdateInspector();
        RenderDeck();
        _draggedView = DeckCanvas.Children
            .OfType<Border>()
            .FirstOrDefault(candidate => ReferenceEquals(
                candidate.Tag,
                button));
        _draggedView?.CaptureMouse();
        eventArgs.Handled = true;
    }

    private void DeckButton_MouseMove(
        object sender,
        MouseEventArgs eventArgs)
    {
        if (_draggedView == null
            || _selected == null
            || eventArgs.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }
        Point position = eventArgs.GetPosition(DeckCanvas);
        if ((position - _dragOrigin).Length < DragThreshold)
        {
            return;
        }
        DeckGridMetrics grid = GetDeckGridMetrics();
        int column = Math.Clamp(
            _dragStartColumn
                + (int)Math.Round((position.X - _dragOrigin.X) / grid.Step(_gap)),
            0,
            _layout.Columns - _selected.ColumnSpan);
        int row = Math.Clamp(
            _dragStartRow
                + (int)Math.Round((position.Y - _dragOrigin.Y) / grid.Step(_gap)),
            0,
            _layout.Rows - _selected.RowSpan);
        if (!Overlaps(_selected, column, row, _selected.ColumnSpan, _selected.RowSpan))
        {
            _selected.Column = column;
            _selected.Row = row;
            Canvas.SetLeft(
                _draggedView,
                grid.Left + column * grid.Step(_gap));
            Canvas.SetTop(
                _draggedView,
                grid.Top + row * grid.Step(_gap));
        }
        eventArgs.Handled = true;
    }

    private void DeckButton_MouseUp(
        object sender,
        MouseButtonEventArgs eventArgs)
    {
        if (_draggedView != null)
        {
            _draggedView.ReleaseMouseCapture();
            _draggedView = null;
            RenderDeck();
        }
        eventArgs.Handled = true;
    }

    private void Inspector_Changed(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        ApplyInspector();
    }

    private void ApplyInspector()
    {
        if (_updatingInspector || _selected == null)
        {
            return;
        }
        string title = ButtonTitleTextBox.Text.Trim();
        if (_selected.Title != title && MonitorAction(_selected) is VirtualDeckAction titleMonitor)
        {
            titleMonitor.Settings["label"] = title;
            titleMonitor.Settings["labelMode"] = "custom";
            bool updating = _updatingInspector;
            _updatingInspector = true;
            try { MonitorLabelTextBox.Text = title; }
            finally { _updatingInspector = updating; }
        }
        _selected.Title = title;
        _selected.ShowTitle = ShowTitleCheckBox.IsChecked == true;
        // A key image wins over the glyph list, so only take the combo box
        // when the button is not carrying one.
        if (VirtualDeckAsset.ReferencedId(_selected.Icon) == null)
        {
            _selected.Icon = SelectedIconTag(_selected.Icon);
        }
        _selected.Toggle = ToggleCheckBox.IsChecked == true;
        _selected.Pinned = PinnedCheckBox.IsChecked == true;
        string[] dimensions = SelectedTag(ButtonSizeComboBox, "1,1").Split(',');
        int width = int.Parse(dimensions[0], CultureInfo.InvariantCulture);
        int height = int.Parse(dimensions[1], CultureInfo.InvariantCulture);
        width = Math.Min(width, _layout.Columns);
        height = Math.Min(height, _layout.Rows);
        if (_selected.Control == VirtualDeckButton.DialControl) width = height = Math.Min(width, height);
        int column = Math.Min(_selected.Column, _layout.Columns - width);
        int row = Math.Min(_selected.Row, _layout.Rows - height);
        if (Overlaps(_selected, column, row, width, height))
        {
            MessageBox.Show(
                this,
                LocalizationManager.Text(
                    $"\u9019\u88e1\u653e\u4e0d\u4e0b {width} \u00d7 {height} "
                        + "\u7684\u6309\u9375\uff1a\u6703\u58d3\u5230"
                        + "\u65c1\u908a\u7684\u6309\u9375\u3002"
                        + "\u5148\u79fb\u958b\u5b83\u5011\u518d\u8a66\u3002",
                    $"A {width} × {height} key does not fit here: it "
                        + "would cover the keys beside it. Move them first."),
                (string)FindResource("VirtualDeck.Title"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            RefreshButtonSizeChoices();
            return;
        }
        _selected.Column = column;
        _selected.Row = row;
        _selected.ColumnSpan = width;
        _selected.RowSpan = height;
        RenderDeck();
    }

    private void UpdateInspector()
    {
        if (InspectorPanel == null)
        {
            return;
        }
        VirtualDeckAction? selectedAction = SelectedAction();
        ShowLibraryInUse();
        _updatingInspector = true;
        try
        {
            InspectorPanel.IsEnabled = _selected != null;
            ButtonTitleTextBox.Text = _selected?.Title ?? string.Empty;
            ShowTitleRoom();
            // A white/colour key always shows its title: the title is the
            // mode it is in, so the switch shows it on and cannot turn it off.
            bool modeKey = _selected != null && VirtualDeckButtonSemantics.IsLightMode(_selected);
            ShowTitleCheckBox.IsChecked = _selected?.ShowTitle == true || modeKey;
            ShowTitleCheckBox.IsEnabled = !modeKey;
            ShowTitleCheckBox.ToolTip = modeKey
                ? LocalizationManager.Text("日光／彩光鍵一定會顯示目前模式", "A white / colour key always shows its mode")
                : null;
            ToolTipService.SetShowOnDisabled(ShowTitleCheckBox, true);
            ToggleCheckBox.IsChecked = _selected?.Toggle == true;
            SelectTag(
                ActionModeComboBox,
                _selected?.ExecutionMode ?? VirtualDeckButton.SequenceMode);
            PinnedCheckBox.IsChecked = _selected?.Pinned == true;
            string icon = _selected?.Icon ?? "hotkey";
            string? assetId = VirtualDeckAsset.ReferencedId(icon);
            SelectIconTag(assetId == null ? icon : "hotkey");
            IconChoicesListBox.IsEnabled = _selected != null;
            IconSizeSlider.Value = (_selected?.IconSize ?? 1) * 100;
            IconSizeText.Text = $"{IconSizeSlider.Value:0}%";
            VirtualDeckAsset? asset = assetId == null
                ? null
                : _layout.Assets.FirstOrDefault(entry =>
                    string.Equals(
                        entry.Id,
                        assetId,
                        StringComparison.OrdinalIgnoreCase));
            KeyImageNameText.Text = asset == null
                ? (string)FindResource("VirtualDeck.NoKeyImage")
                : AssetDisplayName(asset);
            string? activeAssetId = _selected == null
                ? null
                : VirtualDeckAsset.ReferencedId(_selected.ActiveIcon);
            VirtualDeckAsset? activeAsset = activeAssetId == null
                ? null
                : _layout.Assets.FirstOrDefault(entry => entry.Id.Equals(
                    activeAssetId,
                    StringComparison.OrdinalIgnoreCase));
            ActiveKeyImageNameText.Text = activeAsset == null
                ? (string)FindResource("VirtualDeck.SameAsNormal")
                : AssetDisplayName(activeAsset);
            RefreshButtonSizeChoices();
            SelectTag(
                ButtonSizeComboBox,
                _selected == null
                    ? "1,1"
                    : $"{_selected.ColumnSpan},{_selected.RowSpan}");
            // Device refreshes can arrive while another action is being
            // edited. Keep that action selected when it still belongs to the key.
            // With nothing chosen the press on show stays put -- an empty
            // press has nothing to choose -- and its first step is taken.
            RefreshActions(selectedAction == null ? -1 : _selected?.Actions.IndexOf(selectedAction) ?? -1);
        }
        finally
        {
            _updatingInspector = false;
        }
    }

    private void RefreshButtonSizeChoices()
    {
        if (ButtonSizeComboBox == null)
        {
            return;
        }
        string selected = _selected == null
            ? "1,1"
            : $"{_selected.ColumnSpan},{_selected.RowSpan}";
        bool previousUpdating = _updatingInspector;
        _updatingInspector = true;
        try
        {
            ButtonSizeComboBox.Items.Clear();
            bool dial = _selected?.Control == VirtualDeckButton.DialControl;
            for (int height = 1; height <= _layout.Rows; height++)
            {
                for (int width = 1; width <= _layout.Columns; width++)
                {
                    // A knob is offered square sizes only.
                    if (dial && width != height) continue;
                    ButtonSizeComboBox.Items.Add(new ComboBoxItem
                    {
                        Content = $"{width} × {height}",
                        Tag = $"{width},{height}",
                    });
                }
            }
            SelectTag(ButtonSizeComboBox, selected);
            ButtonWidthTextBox.Text = (_selected?.ColumnSpan ?? 1).ToString(CultureInfo.InvariantCulture);
            ButtonHeightTextBox.Text = (_selected?.RowSpan ?? 1).ToString(CultureInfo.InvariantCulture);
            ButtonSizeErrorText.Visibility = Visibility.Collapsed;
        }
        finally
        {
            _updatingInspector = previousUpdating;
        }
    }

    private void RefreshActions(int selectedIndex)
    {
        if (_selected == null)
        {
            ActionsListBox.ItemsSource = null;
            UpdateActionEditor(null);
            return;
        }
        if (_selected.Actions.Count == 0)
        {
            _selected.Actions.Add(new VirtualDeckAction
            {
                Type = _selected.Action,
                Value = _selected.Value,
            });
        }
        // selectedIndex is an index into the key's own list. A chosen action
        // brings its press with it; otherwise the press on show stays, and
        // its first step is the one edited.
        VirtualDeckAction? wanted = selectedIndex >= 0 && selectedIndex < _selected.Actions.Count
            ? _selected.Actions[selectedIndex]
            : null;
        if (wanted != null) _actionPress = PressKey(wanted);
        // An empty press only stays on show while the sheet is open, where
        // someone chose it; otherwise the first press that does something.
        if (wanted == null && KeyActionsOverlay.Visibility != Visibility.Visible
            && !_selected.Actions.Any(action => PressKey(action) == _actionPress))
        {
            _actionPress = PressOrder.FirstOrDefault(press => _selected.Actions.Any(action => PressKey(action) == press))
                ?? VirtualDeckAction.SinglePress;
        }
        wanted ??= _selected.Actions.FirstOrDefault(action => PressKey(action) == _actionPress);
        ActionsListBox.ItemsSource = null;
        CollapseEmptyActionsBlock();
        object[] rows = TrayRows();
        ActionsListBox.ItemsSource = rows;
        string press = PressHeading(_actionPress);
        ActionsEmptyText.Text = LocalizationManager.Text($"按 ＋ 加上{press}時要做的事", $"Press + to add what a {press.ToLowerInvariant()} does");
        ActionsEmptyText.Visibility = rows.OfType<ActionListEntry>().Any() ? Visibility.Collapsed : Visibility.Visible;
        // Every key is laid out the same, one step or many: the run mode
        // always sits beside the steps.
        ActionModeRow.Visibility = Visibility.Visible;
        ActionsListBox.MinHeight = 0;
        ActiveIconRow.Visibility = _selected.Toggle && _selected.Control == VirtualDeckButton.KeyControl ? Visibility.Visible : Visibility.Collapsed;
        ActionsListBox.SelectedItem = rows.OfType<ActionListEntry>()
            .FirstOrDefault(entry => ReferenceEquals(entry.Action, wanted));
        RefreshPressMarks();
        UpdateActionEditor(SelectedAction());
        ShowActionSheetTitle();
    }

    /// <summary>
    /// The actions block keeps a 22px margin plus its own spacing even when
    /// every control inside it is collapsed, which left a visible hole in a
    /// narrow inspector. Collapse the wrapper when it has nothing to show.
    /// </summary>
    private void CollapseEmptyActionsBlock()
    {
        bool anything = ActionsListBox.Visibility == Visibility.Visible
            || PluginActionPanel.Visibility == Visibility.Visible;
        ActionsInspectorExpander.Visibility = anything
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void ActionsListBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs eventArgs)
    {
        _ = sender;
        if (ActionsListBox.SelectedItem is not null and not ActionListEntry)
        {
            // A heading is never a selection, including while the inspector
            // is refreshing. Restoring the action must not rebuild its editor.
            bool updating = _updatingInspector;
            _updatingInspector = true;
            try
            {
                ActionsListBox.SelectedItem = eventArgs.RemovedItems.OfType<ActionListEntry>()
                    .FirstOrDefault(entry => ActionsListBox.Items.Contains(entry));
            }
            finally { _updatingInspector = updating; }
            return;
        }
        if (_updatingInspector)
        {
            return;
        }
        _updatingInspector = true;
        try
        {
            UpdateActionEditor(SelectedAction());
        }
        finally
        {
            _updatingInspector = false;
        }
        ShowActionSheetTitle();
    }

    /// <summary>
    /// Changes which press runs the selected action. The list groups actions
    /// by press, so the row moves to the group it now belongs to.
    /// </summary>
    private void ActionPressComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_updatingInspector
            || _selected == null
            || SelectedAction() is not VirtualDeckAction action)
        {
            return;
        }
        string press = SelectedTag(ActionPressComboBox, VirtualDeckAction.SinglePress);
        if (PressKey(action) == press) return;
        action.Press = press;
        // Keep it beside the actions it now runs with, instead of leaving it
        // stranded in the middle of the key's stored order.
        _selected.Actions.Remove(action);
        int landing = LastIndexOfPress(press) + 1;
        _selected.Actions.Insert(Math.Clamp(landing, 0, _selected.Actions.Count), action);
        RefreshActions(_selected.Actions.IndexOf(action));
        SyncLegacyAction();
        RenderDeck();
    }

    private void ActionModeComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_updatingInspector || _selected == null)
        {
            return;
        }
        string mode = SelectedTag(
            ActionModeComboBox,
            VirtualDeckButton.SequenceMode);
        _selected.ExecutionMode = mode is VirtualDeckButton.RandomMode
            or VirtualDeckButton.SwitchMode
            or VirtualDeckButton.ParallelMode
                ? mode
                : VirtualDeckButton.SequenceMode;
        if (_selected.ExecutionMode == VirtualDeckButton.SwitchMode)
        {
            _selected.Toggle = true;
            ToggleCheckBox.IsChecked = true;
            EnsureSwitchGroups(_selected.Actions);
        }
        ActionsListBox.Items.Refresh();
        RenderDeck();
    }

    private static void EnsureSwitchGroups(IReadOnlyList<VirtualDeckAction> actions)
    {
        for (int index = 0; index < actions.Count; index++)
        {
            VirtualDeckAction action = actions[index];
            if (action.Condition == null
                || action.Condition.Type.Equals(
                    "always",
                    StringComparison.OrdinalIgnoreCase))
            {
                action.Condition = new VirtualDeckCondition
                {
                    Type = index % 2 == 0 ? "active" : "inactive",
                };
            }
        }
    }

    private void UpdateActionEditor(VirtualDeckAction? action)
    {
        SelectTag(ActionComboBox, action?.Type ?? "hotkey");
        SelectTag(ActionPressComboBox, action == null
            ? VirtualDeckAction.SinglePress
            : PressKey(action));
        // Which press runs an action is the press mark it sits under, not a
        // field of its own.
        ActionPressRow.Visibility = Visibility.Collapsed;
        ActionTypeDisplayText.Text = action == null
            ? string.Empty
            : ActionDisplayName(action);
        ActionValueTextBox.Text = action?.Value ?? string.Empty;
        UpdateActionHint(action?.Type ?? "hotkey");
        UpdateActionValueEditor(
            action?.Type ?? "hotkey",
            action?.Value ?? string.Empty);
        bool plugin = action?.Type.Equals(
            "plugin",
            StringComparison.OrdinalIgnoreCase) == true;
        PluginActionPanel.Visibility = plugin
            ? Visibility.Visible
            : Visibility.Collapsed;
        ConfigurePluginButton.Visibility = Visibility.Collapsed;
        if (plugin)
        {
            RefreshPluginChoices(action?.Value ?? string.Empty);
        }
        ActionDelayTextBox.Text = (action?.DelayMs ?? 0).ToString(
            CultureInfo.InvariantCulture);
        SelectTag(ConditionComboBox, action?.Condition?.Type ?? "always");
        ConditionValueTextBox.Text = action?.Condition?.Value ?? string.Empty;
        InvertConditionCheckBox.IsChecked = action?.Condition?.Invert == true;
        UpdateConditionFields();
        ShowAdvancedSummary(action);
        UpdateMonitorEditor(action);
        UpdateObsEditor(action);
        UpdateSoundboardEditor(action);
        UpdateStructuredActionEditor(action);
    }

    /// <summary>
    /// Some actions need a second piece of information beside their value:
    /// which window to aim at, which display to move to, which device to
    /// alternate with. They share one field, labelled for the action.
    /// </summary>
    /// <summary>
    /// The extra field an action needs beside its value. Some need it only
    /// for one of their operations, so the value is part of the question.
    /// </summary>
    private static (string Key, string Zh, string En)? SecondField(
        string type,
        string value)
    {
        return type.ToLowerInvariant() switch
        {
            "windowhotkey" => ("window", "目標視窗（程式名稱或標題）",
                "Target window (program name or title)"),
            "windowplace" => ("window",
                "\u76ee\u6a19\u8996\u7a97\uff08\u7a0b\u5f0f\u540d\u7a31\u6216\u6a19\u984c\uff09",
                "Target window (program name or title)"),
            "windowmove" => ("display", "螢幕編號（留空＝目前的螢幕）",
                "Display number (blank = the window's current display)"),
            "appvolume" => ("app",
                "應用程式名稱（例如 chrome、Discord）",
                "Application name (for example chrome, Discord)"),
            "brightness" => ("level",
                "亮度 0-100（留空＝每次 ±10）",
                "Level 0-100 (blank = step by 10)"),
            "audiodevice" => ("alternate", "另一個裝置（留空＝不互切）",
                "Other device (blank = always switch to the first)"),
            "spotify" when value.Equals("play", StringComparison.OrdinalIgnoreCase)
                => ("uri", "播放清單、專輯或歌曲", "Playlist, album or track"),
            "spotify" when value.Equals("volume", StringComparison.OrdinalIgnoreCase)
                => ("level", "音量 0–100（留空＝每次增加 10）", "Volume 0–100 (blank = increase by 10)"),
            "spotify" when value.Equals("seekForward", StringComparison.OrdinalIgnoreCase)
                || value.Equals("seekBack", StringComparison.OrdinalIgnoreCase)
                => ("seconds", "秒數（預設 15）", "Seconds (default 15)"),
            _ => null,
        };
    }

    /// <summary>
    /// Spotify needs one browser consent before any of its keys work, and the
    /// editor is where someone is when they add one.
    /// </summary>
    private void UpdateSpotifyConnect(string type)
    {
        bool spotify = type.Equals(
            "spotify",
            StringComparison.OrdinalIgnoreCase);
        SpotifyConnectionPanel.Visibility = spotify
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (!spotify)
        {
            return;
        }
        RefreshSpotifyConnectLabels();
    }

    /// <summary>
    /// Authorising Spotify happens once for the account, so the button also
    /// sits in the Spotify library group, where someone adding a Spotify key
    /// will see it, instead of only inside one action's editor.
    /// </summary>
    private void RefreshSpotifyConnectLabels()
    {
        SetSpotifyConnectionState(SpotifyClient.IsConnected, SpotifyClient.NeedsReconnect);
    }

    private void SetSpotifyConnectionState(bool connected, bool needsReconnect, bool connecting = false)
    {
        string status = connecting
            ? LocalizationManager.Text("等待授權", "Authorizing…")
            : needsReconnect ? LocalizationManager.Text("需要重新授權", "Reconnect needed")
            : connected ? LocalizationManager.Text("已連接", "Connected")
            : LocalizationManager.Text("尚未連接", "Not connected");
        string label = connecting ? LocalizationManager.Text("連接中…", "Connecting…")
            : connected || needsReconnect ? LocalizationManager.Text("重新連接", "Reconnect")
            : LocalizationManager.Text("連接", "Connect");
        string hint = connecting ? LocalizationManager.Text("請在瀏覽器完成授權。", "Finish authorization in the browser.")
            : needsReconnect ? LocalizationManager.Text("重新連接 Spotify 以授予新增權限。", "Reconnect Spotify to grant the updated permissions.")
            : LocalizationManager.Text("連接 Spotify 帳號", "Connect your Spotify account");
        foreach (TextBlock text in new[] { SpotifyStatusText, SpotifyLibraryStatusText })
        {
            text.Text = status;
            text.Foreground = connecting || needsReconnect ? (Brush)FindResource("WarningBrush")
                : connected ? new SolidColorBrush(Color.FromRgb(0x6F, 0xE5, 0x9B))
                : (Brush)FindResource("MutedTextBrush");
            text.ToolTip = hint;
        }
        foreach (Button button in SpotifyConnectButtons())
        {
            button.Content = label;
            button.ToolTip = hint;
            button.IsEnabled = !connecting;
        }
    }

    private IEnumerable<Button> SpotifyConnectButtons()
    {
        yield return SpotifyConnectButton;
        yield return SpotifyLibraryConnectButton;
    }

    private async void SpotifyConnect_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (SpotifyAppDialog.Choose(this) is not { } clientId)
        {
            return;
        }
        SetSpotifyConnectionState(SpotifyClient.IsConnected, SpotifyClient.NeedsReconnect, connecting: true);
        try
        {
            _ = await SpotifyClient.ConnectAsync(
                clientId,
                CancellationToken.None);
        }
        catch (Exception error) when (
            error is InvalidOperationException or IOException
                or TimeoutException or OperationCanceledException
                or System.Net.Http.HttpRequestException)
        {
            MessageBox.Show(
                this,
                error.Message,
                "Spotify",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            RefreshSpotifyConnectLabels();
        }
    }

    /// <summary>
    /// Show the chosen name, not the URI used to start playback.
    /// </summary>
    private void RefreshSpotifyLibrary(string type, string value)
    {
        SpotifyTargetPanel.Visibility =
            type.Equals("spotify", StringComparison.OrdinalIgnoreCase)
                && value.Equals("play", StringComparison.OrdinalIgnoreCase)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
        if (SpotifyTargetPanel.Visibility == Visibility.Visible
            && SelectedAction() is { } action)
            RefreshSpotifyTarget(action);
    }

    private async void SpotifyPick_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (SelectedAction() is not { } action || !IsSpotifyTarget(action)) return;
        if (!SpotifyClient.IsConnected || SpotifyClient.NeedsReconnect)
        {
            MessageBox.Show(
                this,
                LocalizationManager.Text(
                    "\u8acb\u5148\u9023\u63a5 Spotify\u3002",
                    "Connect Spotify first."),
                "Spotify",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }
        SpotifyPickButton.IsEnabled = false;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            _spotifyLibrary ??= await SpotifyClient.LibraryAsync(
                _spotifyTargetLifetime.Token);
        }
        catch (Exception error) when (
            error is InvalidOperationException or IOException
                or System.Net.Http.HttpRequestException
                or OperationCanceledException)
        {
            if (_spotifyTargetLifetime.IsCancellationRequested) return;
            MessageBox.Show(
                this,
                error.Message,
                "Spotify",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }
        finally
        {
            Mouse.OverrideCursor = null;
            SpotifyPickButton.IsEnabled = true;
        }
        if (_spotifyTargetLifetime.IsCancellationRequested
            || !ReferenceEquals(SelectedAction(), action)
            || !IsSpotifyTarget(action)) return;
        ShowInlineSpotifyPicker(action);
    }


    private void ActionValue2_Changed(
        object sender,
        TextChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_updatingInspector
            || SelectedAction() is not VirtualDeckAction action
            || SecondField(action.Type, action.Value) is not { } field)
        {
            return;
        }
        action.Settings[field.Key] = ActionValue2TextBox.Text.Trim();
        if (IsSpotifyTarget(action))
        {
            action.Settings.Remove("targetName");
            action.Settings.Remove("targetNameUri");
            RefreshSpotifyTarget(action);
        }
        SyncLegacyAction();
        RenderDeck();
    }

    private void ActionEditor_Changed(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_updatingInspector
            || _selected == null
            || SelectedAction() is not VirtualDeckAction action)
        {
            return;
        }
        string previousType = action.Type;
        action.Type = SelectedTag(ActionComboBox, action.Type);
        if (!action.Type.Equals(previousType, StringComparison.OrdinalIgnoreCase))
        {
            action.Value = DefaultActionValue(action.Type);
            if (action.Type.Equals("monitor", StringComparison.OrdinalIgnoreCase))
            {
                InitializeMonitorSettings(action);
            }
            else if (action.Type.Equals("obs", StringComparison.OrdinalIgnoreCase))
            {
                InitializeObsSettings(action);
            }
            else if (action.Type.Equals("soundboard", StringComparison.OrdinalIgnoreCase))
            {
                InitializeSoundboardSettings(action);
            }
            _updatingInspector = true;
            ActionValueTextBox.Text = action.Value;
            _updatingInspector = false;
        }
        UpdateActionHint(action.Type);
        UpdateActionValueEditor(action.Type, action.Value);
        if (action.Type.Equals("monitor", StringComparison.OrdinalIgnoreCase))
        {
            action.Value = MonitorSensorComboBox.SelectedValue as string
                ?? action.Value;
        }
        else if (action.Type.Equals("obs", StringComparison.OrdinalIgnoreCase)
            || action.Type.Equals("soundboard", StringComparison.OrdinalIgnoreCase))
        {
        }
        else
        {
            action.Value = ActionChoiceComboBox.Visibility == Visibility.Visible
                && ActionChoiceComboBox.SelectedValue is string choice
                    ? choice
                    : ActionValueTextBox.Text;
        }
        action.DelayMs = int.TryParse(
            ActionDelayTextBox.Text,
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out int delay)
                ? Math.Clamp(delay, 0, 60_000)
                : 0;
        string conditionType = SelectedTag(ConditionComboBox, "always");
        ShowAdvancedSummary(SelectedAction());
        UpdateConditionFields();
        action.Condition = conditionType == "always"
            ? null
            : new VirtualDeckCondition
            {
                Type = conditionType,
                Value = ConditionValueTextBox.Text.Trim(),
                Invert = InvertConditionCheckBox.IsChecked == true,
            };
        SyncLegacyAction();
        ActionTypeDisplayText.Text = ActionDisplayName(action);
        ActionsListBox.Items.Refresh();
        bool plugin = action.Type.Equals(
            "plugin",
            StringComparison.OrdinalIgnoreCase);
        PluginActionPanel.Visibility = plugin
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (!plugin)
        {
            ConfigurePluginButton.Visibility = Visibility.Collapsed;
        }
        if (plugin && PluginActionComboBox.ItemsSource == null)
        {
            RefreshPluginChoices(action.Value);
        }
        UpdateObsEditor(action);
        UpdateSoundboardEditor(action);
    }

    private void UpdateActionValueEditor(string type, string value)
    {
        bool previousUpdating = _updatingInspector;
        _updatingInspector = true;
        try
        {
            ActionValueLabel.Visibility = Visibility.Visible;
            UpdateSpotifyConnect(type);
            RefreshSpotifyLibrary(type, value);
            if (SecondField(type, value) is { } second)
            {
                ActionValue2Label.Visibility = Visibility.Visible;
                ActionValue2TextBox.Visibility = SpotifyTargetPanel.Visibility == Visibility.Visible
                    ? Visibility.Collapsed : Visibility.Visible;
                ActionValue2Label.Text =
                    LocalizationManager.Text(second.Zh, second.En);
                ActionValue2TextBox.Text =
                    SelectedAction() is VirtualDeckAction current
                        ? Setting(current, second.Key)
                        : string.Empty;
            }
            else
            {
                ActionValue2Label.Visibility = Visibility.Collapsed;
                ActionValue2TextBox.Visibility = Visibility.Collapsed;
            }
            ActionValueTextBox.Visibility = Visibility.Visible;
            ActionChoiceComboBox.Visibility = Visibility.Collapsed;
            ActionBrowseButton.Visibility = Visibility.Collapsed;
            OpenDeckFolderButton.Visibility = Visibility.Collapsed;
            CaptureHotkeyButton.Visibility = Visibility.Collapsed;
            MonitorSettingsPanel.Visibility = Visibility.Collapsed;
            ObsSettingsPanel.Visibility = Visibility.Collapsed;
            SoundboardSettingsPanel.Visibility = Visibility.Collapsed;
            SmartHomeSettingsPanel.Visibility = Visibility.Collapsed;
            ActionChoiceComboBox.ItemsSource = null;
            ActionValueTextBox.AcceptsReturn = type.Equals(
                "text",
                StringComparison.OrdinalIgnoreCase);
            // One line keeps the sheet's field height; text grows.
            if (ActionValueTextBox.AcceptsReturn) ActionValueTextBox.Height = double.NaN;
            else ActionValueTextBox.ClearValue(HeightProperty);
            ActionValueTextBox.ClearValue(FontFamilyProperty);
            ActionValueTextBox.MinHeight = ActionValueTextBox.AcceptsReturn
                ? 72
                : 0;

            switch (type.ToLowerInvariant())
            {
                case "none":
                    ActionValueLabel.Visibility = Visibility.Collapsed;
                    ActionValueTextBox.Visibility = Visibility.Collapsed;
                    break;
                case "hotkey":
                case "keydown":
                case "keyup":
                    ActionValueLabel.Text = LocalizationManager.Text(
                        "快捷鍵",
                        "Shortcut");
                    CaptureHotkeyButton.Visibility = Visibility.Visible;
                    ActionValueTextBox.FontFamily = (FontFamily)FindResource("MonoFontFamily");
                    break;
                case "launch":
                    ActionValueLabel.Text = LocalizationManager.Text(
                        "檔案、程式或資料夾",
                        "File, application, or folder");
                    ActionBrowseButton.Visibility = Visibility.Visible;
                    break;
                case "url":
                    ActionValueLabel.Text = LocalizationManager.Text(
                        "網址",
                        "Address");
                    break;
                case "close":
                    ActionValueLabel.Text = LocalizationManager.Text(
                        "程式名稱或視窗標題",
                        "Program name or window title");
                    break;
                case "script":
                    ActionValueLabel.Text = LocalizationManager.Text(
                        "要執行的命令",
                        "Command to run");
                    break;
                case "windowhotkey":
                    ActionValueLabel.Text = LocalizationManager.Text(
                        "快捷鍵",
                        "Shortcut");
                    CaptureHotkeyButton.Visibility = Visibility.Visible;
                    ActionValueTextBox.FontFamily = (FontFamily)FindResource("MonoFontFamily");
                    break;
                case "windowmove":
                    ShowActionChoices(value, LocalizationManager.Text("視窗位置", "Window placement"),
                        Choice("left", "靠左", "Left"), Choice("right", "靠右", "Right"),
                        Choice("top", "靠上", "Top"), Choice("bottom", "靠下", "Bottom"),
                        Choice("topleft", "左上", "Top left"), Choice("topright", "右上", "Top right"),
                        Choice("bottomleft", "左下", "Bottom left"), Choice("bottomright", "右下", "Bottom right"),
                        Choice("maximize", "最大化", "Maximize"), Choice("center", "置中", "Center"));
                    break;
                case "windowplace":
                    ActionValueLabel.Text = LocalizationManager.Text("位置：X、Y、寬度、高度", "Position: X, Y, width, height");
                    break;
                case "midi":
                    ShowActionChoices(value, LocalizationManager.Text("MIDI 訊息", "MIDI message"),
                        Choice("note", "音符", "Note"), Choice("cc", "控制器", "Control change"), Choice("program", "音色", "Program change"));
                    break;
                case "appvolume":
                    ShowActionChoices(value, LocalizationManager.Text("音量操作", "Volume action"),
                        Choice("up", "提高音量", "Volume up"), Choice("down", "降低音量", "Volume down"),
                        Choice("set", "指定音量", "Set volume"), Choice("toggleMute", "切換靜音", "Toggle mute"),
                        Choice("mute", "靜音", "Mute"), Choice("unmute", "取消靜音", "Unmute"));
                    break;
                case "brightness":
                    ShowActionChoices(value, LocalizationManager.Text("亮度操作", "Brightness action"),
                        Choice("up", "提高亮度", "Increase"), Choice("down", "降低亮度", "Decrease"), Choice("set", "指定亮度", "Set brightness"));
                    break;
                case "audiodevice":
                    ActionValueLabel.Text = LocalizationManager.Text(
                        "音訊裝置名稱",
                        "Audio device name");
                    break;
                case "spotify":
                    if (_selected?.Control == VirtualDeckButton.TrackListControl)
                    {
                        ActionValueLabel.Visibility = ActionValueTextBox.Visibility = Visibility.Collapsed;
                        break;
                    }
                    ActionChoice[] spotifyChoices = SpotifyActionChoices();
                    string spotifyValue = spotifyChoices.FirstOrDefault(choice =>
                        choice.Value.Equals(value, StringComparison.OrdinalIgnoreCase))?.Value ?? "playPause";
                    ShowActionChoices(spotifyValue,
                        LocalizationManager.Text("Spotify 操作", "Spotify action"), spotifyChoices);
                    break;
                case "text":
                    ActionValueLabel.Text = LocalizationManager.Text(
                        "要輸入的文字",
                        "Text to type");
                    break;
                case "media":
                    ShowActionChoices(
                        value,
                        LocalizationManager.Text("媒體控制", "Media control"),
                        new ActionChoice(
                            LocalizationManager.Text("播放／暫停", "Play / pause"),
                            "playPause"),
                        new ActionChoice(LocalizationManager.Text("下一首", "Next"), "next"),
                        new ActionChoice(LocalizationManager.Text("上一首", "Previous"), "previous"),
                        new ActionChoice(LocalizationManager.Text("停止", "Stop"), "stop"));
                    break;
                case "volume":
                    ShowActionChoices(
                        value,
                        LocalizationManager.Text("音量控制", "Volume control"),
                        new ActionChoice(LocalizationManager.Text("靜音", "Mute"), "mute"),
                        new ActionChoice(LocalizationManager.Text("提高音量", "Volume up"), "up"),
                        new ActionChoice(LocalizationManager.Text("降低音量", "Volume down"), "down"));
                    break;
                case "microphone":
                    ShowActionChoices(
                        value,
                        LocalizationManager.Text("麥克風控制", "Microphone control"),
                        new ActionChoice(LocalizationManager.Text("切換靜音", "Toggle mute"), "toggle"),
                        new ActionChoice(LocalizationManager.Text("靜音", "Mute"), "mute"),
                        new ActionChoice(LocalizationManager.Text("取消靜音", "Unmute"), "unmute"));
                    break;
                case "system":
                    ShowActionChoices(
                        value,
                        LocalizationManager.Text("系統動作", "System action"),
                        new ActionChoice(LocalizationManager.Text("顯示桌面", "Show desktop"), "showDesktop"),
                        new ActionChoice(LocalizationManager.Text("工作管理員", "Task Manager"), "taskManager"),
                        new ActionChoice(LocalizationManager.Text("鎖定 Windows", "Lock Windows"), "lock"),
                        Choice("sleep", "睡眠", "Sleep"), Choice("displayOff", "關閉螢幕", "Turn displays off"),
                        Choice("restart", "重新啟動", "Restart"), Choice("shutdown", "關機", "Shut down"),
                        Choice("signOut", "登出", "Sign out"), Choice("extend", "延伸螢幕", "Extend displays"),
                        Choice("duplicate", "同步顯示", "Duplicate displays"), Choice("internal", "僅電腦螢幕", "PC screen only"),
                        Choice("external", "僅第二螢幕", "Second screen only"));
                    break;
                case "page":
                    VirtualDeckPage[] pageTargets = (_profile?.Pages ?? [])
                        .Where(page => !ReferenceEquals(page, _page))
                        .ToArray();
                    ShowActionChoices(
                        value,
                        LocalizationManager.Text("目標頁面", "Target page"),
                        pageTargets
                            .Select(page => new ActionChoice(page.Name, page.Id))
                            .ToArray());
                    OpenDeckFolderButton.Visibility = Visibility.Visible;
                    OpenDeckFolderButton.IsEnabled =
                        ActionChoiceComboBox.Items.Count > 0;
                    break;
                case "back":
                case "home":
                    ActionValueLabel.Visibility = Visibility.Collapsed;
                    ActionValueTextBox.Visibility = Visibility.Collapsed;
                    break;
                case "plugin":
                    ActionValueLabel.Visibility = Visibility.Collapsed;
                    ActionValueTextBox.Visibility = Visibility.Collapsed;
                    break;
                case "monitor":
                    ActionValueLabel.Visibility = Visibility.Collapsed;
                    ActionValueTextBox.Visibility = Visibility.Collapsed;
                    MonitorSettingsPanel.Visibility = Visibility.Visible;
                    break;
                case "delay":
                    ActionValueLabel.Text = LocalizationManager.Text(
                        "毫秒",
                        "Milliseconds");
                    break;
                case "http":
                    // Every other arm here localises; this one spoke English
                    // whatever the app was set to. The field takes an address,
                    // so it says so rather than naming the protocol twice.
                    ActionValueLabel.Text = LocalizationManager.Text(
                        "要呼叫的網址",
                        "Address to call");
                    break;
                case "obs":
                    ActionValueLabel.Visibility = Visibility.Collapsed;
                    ActionValueTextBox.Visibility = Visibility.Collapsed;
                    ObsSettingsPanel.Visibility = Visibility.Visible;
                    break;
                case "soundboard":
                    ActionValueLabel.Visibility = Visibility.Collapsed;
                    ActionValueTextBox.Visibility = Visibility.Collapsed;
                    SoundboardSettingsPanel.Visibility = Visibility.Visible;
                    break;
                case "smarthome":
                    // The value here is "toggle" or "set" — the shape of the
                    // control, not anything anyone would type. It showed in a
                    // text box before, which is how a device ended up with no
                    // way to choose what the key does.
                    ActionValueLabel.Visibility = Visibility.Collapsed;
                    ActionValueTextBox.Visibility = Visibility.Collapsed;
                    SmartHomeSettingsPanel.Visibility = Visibility.Visible;
                    ShowSmartHomeSettings();
                    break;
                default:
                    ActionValueLabel.Text = (string)FindResource(
                        "VirtualDeck.Value");
                    break;
            }
        }
        finally
        {
            _updatingInspector = previousUpdating;
        }
        UpdateStructuredActionEditor(SelectedAction());
        UpdateTrackListEditor();
    }

    private static ActionChoice[] SpotifyActionChoices() =>
    [
        new(LocalizationManager.Text("播放／暫停", "Play / pause"), "playPause"),
        new(LocalizationManager.Text("下一首", "Next track"), "next"),
        new(LocalizationManager.Text("上一首", "Previous track"), "previous"),
        new(LocalizationManager.Text("收藏／取消收藏", "Save / remove track"), "like"),
        new(LocalizationManager.Text("隨機播放", "Shuffle"), "shuffle"),
        new(LocalizationManager.Text("循環模式", "Repeat mode"), "repeat"),
        new(LocalizationManager.Text("播放清單、專輯或歌曲", "Play playlist, album or track"), "play"),
        new(LocalizationManager.Text("目前播放", "Now playing"), "nowPlaying"),
        new(LocalizationManager.Text("設定音量", "Set volume"), "volume"),
        new(LocalizationManager.Text("提高音量", "Volume up"), "volumeUp"),
        new(LocalizationManager.Text("降低音量", "Volume down"), "volumeDown"),
        new(LocalizationManager.Text("快轉", "Seek forward"), "seekForward"),
        new(LocalizationManager.Text("倒轉", "Seek back"), "seekBack"),
    ];

    private void ShowActionChoices(
        string selected,
        string label,
        params ActionChoice[] choices)
    {
        ActionValueLabel.Text = label;
        ActionValueTextBox.Visibility = Visibility.Collapsed;
        ActionChoiceComboBox.Visibility = Visibility.Visible;
        ActionChoiceComboBox.ItemTemplate =
            (DataTemplate)FindResource("VirtualDeckNameChoiceTemplate");
        ActionChoiceComboBox.SelectedValuePath = nameof(ActionChoice.Value);
        ActionChoiceComboBox.ItemsSource = choices;
        ActionChoiceComboBox.SelectedValue = selected;
        if (ActionChoiceComboBox.SelectedIndex < 0 && choices.Length > 0)
        {
            ActionChoiceComboBox.SelectedIndex = 0;
        }
    }

    private static string DefaultActionValue(string type)
    {
        return type.ToLowerInvariant() switch
        {
            "url" => "https://",
            "media" => "playPause",
            "volume" => "mute",
            "microphone" => "toggle",
            "system" => "showDesktop",
            "delay" => "250",
            "monitor" => "gpu.usage",
            "obs" => "toggleStream",
            _ => string.Empty,
        };
    }

    private async Task RefreshKnownSmartHomeAsync()
    {
        try
        {
            using var window = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await ScreenBridge.Host.SmartHome.SmartHome.RefreshKnownAsync(window.Token)
                .ConfigureAwait(true);
            // Nothing was discovered or lost, so the library stands; what
            // changed is what each device says about itself.
            RefreshSmartHomeLabels();
            RepaintKeyFaces();
            UpdateInspector();
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            DiagnosticLog.Warning("SmartHomeRefreshUnavailable", error.Message);
        }
    }

    private async Task LoadMonitorSensorsAsync()
    {
        if (_monitorSensors.Count == 0)
        {
            _monitorSensors.AddRange(DefaultMonitorSensors());
            RefreshMonitorSensorChoices();
        }
        try
        {
            IReadOnlyList<HardwareSensorDescriptor> discovered = await Task.Run(
                HardwareMetricsCollector.Discover);
            MergeMonitorSensors(discovered);
        }
        catch (Exception error)
        {
            DiagnosticLog.Warning("SensorDiscoveryUnavailable", error.Message);
        }
    }

    private void MergeMonitorSensors(
        IEnumerable<HardwareSensorDescriptor> discovered)
    {
        foreach (HardwareSensorDescriptor sensor in discovered)
        {
            if (_monitorSensors.Any(item => item.Key.Equals(
                    sensor.Key,
                    StringComparison.Ordinal)))
            {
                continue;
            }
            _monitorSensors.Add(new MonitorSensorChoice(
                sensor.Key,
                $"{sensor.Group} · {sensor.Hardware} · {sensor.Name}"
                    + (sensor.Unit.Length > 0 ? $" ({sensor.Unit})" : string.Empty),
                sensor.Unit,
                sensor.Minimum,
                sensor.Maximum,
                $"{sensor.Hardware} · {sensor.Name}",
                Discovered: true));
        }
        RefreshMonitorSensorChoices();
    }

    private async void ScanAllSensorsButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        ScanAllSensorsButton.IsEnabled = false;
        try
        {
            IReadOnlyList<HardwareSensorDescriptor> sensors =
                await HardwareMetricsSession.DiscoverAsync(
                    CancellationToken.None);
            MergeMonitorSensors(sensors);
        }
        catch (Exception error) when (error is IOException
            or InvalidDataException
            or InvalidOperationException
            or UnauthorizedAccessException)
        {
            DiagnosticLog.Warning("SensorDiscoveryUnavailable", error.Message);
            MessageBox.Show(
                this,
                error.Message,
                (string)FindResource("VirtualDeck.MonitorSettings"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            ScanAllSensorsButton.IsEnabled = true;
        }
    }

    private void RefreshMonitorSensorChoices()
    {
        bool previous = _updatingInspector;
        _updatingInspector = true;
        try
        {
        string primary = SelectedAction()?.Value ?? string.Empty;
        var grouped = new System.Windows.Data.CollectionViewSource { Source = _monitorSensors.ToArray() };
        grouped.GroupDescriptions.Add(
            new System.Windows.Data.PropertyGroupDescription(nameof(MonitorSensorChoice.GroupName)));
        MonitorSensorComboBox.ItemsSource = null;
        MonitorSensorComboBox.ItemsSource = grouped.View;
        MonitorSensorComboBox.SelectedValue = primary;
        }
        finally { _updatingInspector = previous; }
    }

    private static IEnumerable<MonitorSensorChoice> DefaultMonitorSensors()
    {
        yield return DefaultMonitorSensor("cpu.usage", "CPU · Usage (%)");
        yield return DefaultMonitorSensor("cpu.temperature", "CPU · Temperature (°C)");
        yield return DefaultMonitorSensor("cpu.power", "CPU · Power (W)");
        yield return DefaultMonitorSensor("cpu.clock", "CPU · Clock (MHz)");
        yield return DefaultMonitorSensor("gpu.usage", "GPU · Usage (%)");
        yield return DefaultMonitorSensor("gpu.temperature", "GPU · Temperature (°C)");
        yield return DefaultMonitorSensor("gpu.power", "GPU · Power (W)");
        yield return DefaultMonitorSensor("gpu.clock", "GPU · Clock (MHz)");
        yield return DefaultMonitorSensor("gpu.memory.usage", "GPU · VRAM usage (%)");
        yield return DefaultMonitorSensor("memory.usage", "Memory · Usage (%)");
        yield return DefaultMonitorSensor("memory.used", "Memory · Used (GB)");
        yield return DefaultMonitorSensor("memory.available", "Memory · Available (GB)");
        yield return DefaultMonitorSensor("storage.temperature", "Storage · Temperature (°C)");
        yield return DefaultMonitorSensor("storage.usage", "Storage · Usage (%)");
        yield return DefaultMonitorSensor("network.download", "Network · Download (Mbps)");
        yield return DefaultMonitorSensor("network.upload", "Network · Upload (Mbps)");
        yield return DefaultMonitorSensor("battery.level", "Battery · Level (%)");
    }

    private static MonitorSensorChoice DefaultMonitorSensor(
        string metric,
        string caption) => new(
            metric,
            caption,
            VirtualDeckMonitorIdentity.Unit(metric),
            0,
            MonitorMaximum(metric));

    /// <summary>
    /// The top of a sensor's scale. Memory is the one reading whose ceiling
    /// is a property of this machine rather than of the kind of sensor.
    /// </summary>
    private static double MonitorMaximum(string metric) => metric switch
    {
        "memory.used" or "memory.available" => MachineMemory.Gigabytes,
        _ => VirtualDeckMonitorIdentity.Maximum(metric),
    };

    /// <summary>
    /// The settings a monitoring key needs whatever it ends up watching.
    /// </summary>
    /// <remarks>
    /// This used to put "gpu.usage" into an empty key, which is how a key
    /// dropped from the library arrived already watching something nobody
    /// had chosen. An empty sensor is a question for the inspector, not a
    /// gap to fill in.
    /// </remarks>
    private static void InitializeMonitorSettings(VirtualDeckAction action)
    {
        SetDefault(action, "visualization", "circle");
        SetDefault(action, "statistic", "current");
        SetDefault(action, "minimum", "0");
        SetDefault(action, "maximum", MonitorMaximum(action.Value)
            .ToString(CultureInfo.InvariantCulture));
        SetDefault(action, "unit", VirtualDeckMonitorIdentity.Unit(action.Value));
        SetDefault(action, "decimals", "0");
        SetDefault(action, "label", VirtualDeckMonitorIdentity.Label(action.Value,
            LocalizationManager.CurrentLanguage != LocalizationManager.English));
        SetDefault(action, "baseColor", "#34D6C4");
        SetDefault(action, "trackColor", "#2B393F");
        SetDefault(action, "threshold1", "70");
        SetDefault(action, "thresholdColor1", "#FFCC66");
        SetDefault(action, "threshold2", "85");
        SetDefault(action, "thresholdColor2", "#FF8A55");
        SetDefault(action, "threshold3", "95");
        SetDefault(action, "thresholdColor3", "#FF5577");
    }

    /// <summary>"gpu.temperature" -> "GPU Temperature".</summary>
    private static string MetricLabel(string metric)
    {
        return string.Join(' ', metric
            .Split('.', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Length <= 3
                ? part.ToUpperInvariant()
                : char.ToUpperInvariant(part[0]) + part[1..]));
    }

    private static void SetDefault(
        VirtualDeckAction action,
        string key,
        string value)
    {
        if (!action.Settings.ContainsKey(key))
        {
            action.Settings[key] = value;
        }
    }

    private static string Setting(
        VirtualDeckAction action,
        string key,
        string fallback = "") => action.GetSetting(key, fallback);

    private static ActionChoice[] ObsActionChoices() =>
    [
        new(LocalizationManager.Text("開始／停止串流", "Start / stop streaming"), "toggleStream"),
        new(LocalizationManager.Text("開始／停止錄影", "Start / stop recording"), "toggleRecord"),
        new(LocalizationManager.Text("暫停／繼續錄影", "Pause / resume recording"), "toggleRecordPause"),
        new(LocalizationManager.Text("切換重播緩衝", "Toggle replay buffer"), "toggleReplayBuffer"),
        new(LocalizationManager.Text("儲存重播", "Save replay"), "saveReplay"),
        new(LocalizationManager.Text("切換場景", "Switch scene"), "scene"),
        new(LocalizationManager.Text("設定預覽場景", "Set preview scene"), "previewScene"),
        new(LocalizationManager.Text("切換場景集合", "Switch scene collection"), "sceneCollection"),
        new(LocalizationManager.Text("顯示／隱藏來源", "Show / hide source"), "sourceVisibility"),
        new(LocalizationManager.Text("音訊靜音／取消靜音", "Mute / unmute audio"), "inputMute"),
        new(LocalizationManager.Text("設定音訊音量", "Set audio input volume"), "inputVolume"),
        new(LocalizationManager.Text("提高音訊音量", "Increase audio input volume"), "inputVolumeUp"),
        new(LocalizationManager.Text("降低音訊音量", "Decrease audio input volume"), "inputVolumeDown"),
        new(LocalizationManager.Text("控制媒體來源", "Control media source"), "media"),
        new(LocalizationManager.Text("切換工作室模式", "Toggle studio mode"), "studioMode"),
        new(LocalizationManager.Text("執行轉場", "Run transition"), "transition"),
        new(LocalizationManager.Text("啟用／停用濾鏡", "Enable / disable filter"), "filter"),
        new(LocalizationManager.Text("儲存截圖", "Save screenshot"), "screenshot"),
        new(LocalizationManager.Text("加入章節標記", "Add chapter marker"), "chapterMarker"),
        new(LocalizationManager.Text("切換虛擬攝影機", "Toggle virtual camera"), "virtualCamera"),
    ];

    private static ActionChoice[] ObsMediaChoices() =>
    [
        new(LocalizationManager.Text("播放／暫停", "Play / pause"),
            "toggle"),
        new(LocalizationManager.Text("重新播放", "Restart"),
            "OBS_WEBSOCKET_MEDIA_INPUT_ACTION_RESTART"),
        new(LocalizationManager.Text("停止", "Stop"),
            "OBS_WEBSOCKET_MEDIA_INPUT_ACTION_STOP"),
        new(LocalizationManager.Text("下一個", "Next"),
            "OBS_WEBSOCKET_MEDIA_INPUT_ACTION_NEXT"),
        new(LocalizationManager.Text("上一個", "Previous"),
            "OBS_WEBSOCKET_MEDIA_INPUT_ACTION_PREVIOUS"),
    ];

    private void UpdateObsEditor(VirtualDeckAction? action)
    {
        // A shut section that says nothing is a section you have to open to
        // find out whether you need it.
        ObsConnectionSection.Tag = string.IsNullOrWhiteSpace(ObsUrlTextBox.Text)
            ? LocalizationManager.Text("ws://127.0.0.1:4455", "ws://127.0.0.1:4455")
            : ObsUrlTextBox.Text.Trim();
        bool obs = action?.Type.Equals(
            "obs",
            StringComparison.OrdinalIgnoreCase) == true;
        ObsSettingsPanel.Visibility = obs
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (!obs || action == null)
        {
            return;
        }
        InitializeObsSettings(action);
        bool previous = _updatingInspector;
        _updatingInspector = true;
        try
        {
            string operation = Setting(action, "operation").ToLowerInvariant();
            ObsOperationComboBox.SelectedValue = operation;
            if (ObsOperationComboBox.SelectedIndex < 0)
            {
                ObsOperationComboBox.SelectedIndex = 0;
            }
            ObsUrlTextBox.Text = Setting(action, "url");
            ObsPasswordBox.Password = Setting(action, "password");
            ObsDirectoryTextBox.Text = Setting(action, "directory");
            ObsMediaActionComboBox.SelectedValue = Setting(action, "mediaAction");
            ObsNumberTextBox.Text = operation == "transition"
                ? Setting(action, "transitionDuration", "300")
                : Setting(action, "volume", "100");
            UpdateObsControls(action);
        }
        finally
        {
            _updatingInspector = previous;
        }
    }

    private void UpdateObsControls(VirtualDeckAction action)
    {
        string operation = Setting(action, "operation", action.Value)
            .ToLowerInvariant();
        bool scene = operation is "scene" or "previewscene" or "sourcevisibility";
        bool source = operation is "sourcevisibility" or "inputmute"
            or "inputvolume" or "inputvolumeup" or "inputvolumedown" or "media"
            or "filter" or "screenshot";
        bool target = operation is "scenecollection" or "transition" or "filter"
            or "chaptermarker";
        ObsScenePanel.Visibility = scene ? Visibility.Visible : Visibility.Collapsed;
        ObsSourcePanel.Visibility = source ? Visibility.Visible : Visibility.Collapsed;
        ObsTargetPanel.Visibility = target ? Visibility.Visible : Visibility.Collapsed;
        ObsMediaActionPanel.Visibility = operation == "media"
            ? Visibility.Visible : Visibility.Collapsed;
        ObsDirectoryPanel.Visibility = operation == "screenshot"
            ? Visibility.Visible : Visibility.Collapsed;
        bool number = operation is "transition" or "inputvolume";
        ObsNumberPanel.Visibility = number
            ? Visibility.Visible : Visibility.Collapsed;
        ObsNumberLabel.Text = operation == "transition"
            ? FindResource("VirtualDeck.ObsTransitionDuration") as string
                ?? "Duration (ms)"
            : FindResource("VirtualDeck.ObsVolume") as string
                ?? "Volume (%)";

        string selectedScene = Setting(action, "scene");
        string selectedSource = operation is "inputmute" or "inputvolume"
            or "inputvolumeup" or "inputvolumedown" or "media"
            ? Setting(action, "input")
            : Setting(action, "source");
        string selectedTarget = operation switch
        {
            "scenecollection" or "transition" or "chaptermarker" =>
                Setting(action, "target"),
            "filter" => Setting(action, "filter"),
            _ => string.Empty,
        };
        SetEditableChoices(ObsSceneComboBox, _obsCatalog?.Scenes ?? [], selectedScene);
        ObsSceneComboBox.Tag = _obsCatalog == null
            ? LocalizationManager.Text("OBS Studio · 尚未掃描", "OBS Studio · not scanned")
            : LocalizationManager.Text(
                $"OBS Studio · {_obsCatalog.Scenes.Length} 個場景",
                $"OBS Studio · {_obsCatalog.Scenes.Length} scenes");

        IEnumerable<string> sourceChoices = [];
        if (_obsCatalog != null)
        {
            sourceChoices = operation == "sourcevisibility"
                && _obsCatalog.SceneSources.TryGetValue(
                    selectedScene,
                    out string[]? sources)
                    ? sources
                    : operation is "inputmute" or "inputvolume"
                        or "inputvolumeup" or "inputvolumedown" or "media"
                        ? _obsCatalog.Inputs
                        : _obsCatalog.Inputs
                            .Concat(_obsCatalog.Scenes)
                            .Concat(_obsCatalog.SceneSources.Values
                                .SelectMany(value => value));
        }
        SetEditableChoices(
            ObsSourceComboBox,
            sourceChoices.Distinct(StringComparer.OrdinalIgnoreCase),
            selectedSource);

        IEnumerable<string> targetChoices = [];
        ObsTargetLabel.Text = operation switch
        {
            "scenecollection" => LocalizationManager.Text("場景集合", "Scene collection"),
            "transition" => LocalizationManager.Text("轉場", "Transition"),
            "filter" => LocalizationManager.Text("濾鏡", "Filter"),
            "chaptermarker" => LocalizationManager.Text("章節名稱", "Chapter name"),
            _ => string.Empty,
        };
        if (_obsCatalog != null)
        {
            targetChoices = operation switch
            {
                "scenecollection" => _obsCatalog.SceneCollections,
                "transition" => _obsCatalog.Transitions,
                "filter" when _obsCatalog.Filters.TryGetValue(
                    selectedSource,
                    out string[]? filters) => filters,
                _ => [],
            };
        }
        SetEditableChoices(ObsTargetComboBox, targetChoices, selectedTarget);
        ObsSourceLabel.Text = operation switch
        {
            "inputmute" or "inputvolume" or "inputvolumeup"
                or "inputvolumedown" =>
                    LocalizationManager.Text("音訊輸入", "Audio input"),
            "media" => LocalizationManager.Text("媒體來源", "Media source"),
            _ => LocalizationManager.Text("來源", "Source"),
        };
    }

    private static void SetEditableChoices(
        ComboBox comboBox,
        IEnumerable<string> choices,
        string selected)
    {
        comboBox.ItemsSource = choices
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        comboBox.Text = selected;
    }

    private void ObsEditor_Changed(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_updatingInspector
            || SelectedAction() is not VirtualDeckAction action
            || !action.Type.Equals("obs", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        string operation = ObsOperationComboBox.SelectedValue as string
            ?? Setting(action, "operation", "toggleStream");
        action.Value = operation;
        action.Settings["operation"] = operation;
        action.Settings["url"] = ObsUrlTextBox.Text.Trim();
        action.Settings["password"] = ObsPasswordBox.Password;
        action.Settings["scene"] = ObsSceneComboBox.Text.Trim();
        string source = ObsSourceComboBox.Text.Trim();
        action.Settings["source"] = source;
        action.Settings["input"] = source;
        string target = ObsTargetComboBox.Text.Trim();
        action.Settings["target"] = target;
        action.Settings["filter"] = operation.Equals(
            "filter",
            StringComparison.OrdinalIgnoreCase) ? target : string.Empty;
        action.Settings["mediaAction"] =
            ObsMediaActionComboBox.SelectedValue as string
                ?? "toggle";
        action.Settings["directory"] = ObsDirectoryTextBox.Text.Trim();
        if (operation.Equals("transition", StringComparison.OrdinalIgnoreCase))
        {
            action.Settings["transitionDuration"] = ObsNumberTextBox.Text.Trim();
        }
        else if (operation.Equals("inputVolume", StringComparison.OrdinalIgnoreCase))
        {
            action.Settings["volume"] = ObsNumberTextBox.Text.Trim();
        }
        bool previous = _updatingInspector;
        _updatingInspector = true;
        try
        {
            UpdateObsControls(action);
        }
        finally
        {
            _updatingInspector = previous;
        }
        SyncLegacyAction();
        ActionTypeDisplayText.Text = ActionDisplayName(action);
        ActionsListBox.Items.Refresh();
        RenderDeck();
    }

    private async void RefreshObsButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (SelectedAction() is not VirtualDeckAction action
            || !action.Type.Equals("obs", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        ObsStatusText.Text = LocalizationManager.Text(
            "正在連線並讀取 OBS…",
            "Connecting to OBS…");
        VirtualDeckNetworkActions.ObsConnectionSettings connection =
            VirtualDeckNetworkActions.ResolveObsConnectionSettings(
                ObsUrlTextBox.Text.Trim(),
                ObsPasswordBox.Password);
        string obsUrl = connection.Url;
        string obsPassword = connection.Password;
        ApplyObsConnectionSettings(action, obsUrl, obsPassword);
        if (connection.IsLocal)
        {
            if (connection.LocalServerEnabled == false)
            {
                ObsStatusText.Text = LocalizationManager.Text(
                    "OBS WebSocket 尚未啟用。請在 OBS 的「工具 → WebSocket 伺服器設定」中啟用伺服器。",
                    "OBS WebSocket is disabled. Enable the server under Tools → WebSocket Server Settings in OBS.");
                return;
            }
            if (!IsObsRunning())
            {
                ObsStatusText.Text = LocalizationManager.Text(
                    "OBS Studio 尚未執行。請開啟 OBS 後再掃描。",
                    "OBS Studio is not running. Open OBS and scan again.");
                return;
            }
        }
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            _obsCatalog = await VirtualDeckNetworkActions.GetObsCatalogAsync(
                obsUrl,
                obsPassword,
                timeout.Token);
            ObsStatusText.Text = LocalizationManager.Text(
                $"已讀取 {_obsCatalog.Scenes.Length} 個場景、{_obsCatalog.Inputs.Length} 個輸入。",
                $"Found {_obsCatalog.Scenes.Length} scenes and {_obsCatalog.Inputs.Length} inputs.");
            UpdateObsEditor(action);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            ObsStatusText.Text = LocalizationManager.Text(
                "無法連線 OBS：",
                "Unable to connect to OBS: ") + error.Message;
        }
        catch (OperationCanceledException)
        {
            ObsStatusText.Text = LocalizationManager.Text(
                "OBS 連線逾時。",
                "OBS connection timed out.");
        }
    }

    private void ApplyObsConnectionSettings(
        VirtualDeckAction action,
        string url,
        string password)
    {
        bool previous = _updatingInspector;
        _updatingInspector = true;
        try
        {
            ObsUrlTextBox.Text = url;
            ObsPasswordBox.Password = password;
            foreach (VirtualDeckAction obsAction in _layout.Profiles
                .SelectMany(profile => profile.Pages)
                .SelectMany(page => page.Buttons)
                .SelectMany(button => button.Actions)
                .Where(item => item.Type.Equals(
                    "obs",
                    StringComparison.OrdinalIgnoreCase)))
            {
                obsAction.Settings["url"] = url;
                obsAction.Settings["password"] = password;
            }
            action.Settings["url"] = url;
            action.Settings["password"] = password;
        }
        finally
        {
            _updatingInspector = previous;
        }
    }

    private static bool IsObsRunning()
    {
        foreach (string name in new[] { "obs64", "obs32" })
        {
            System.Diagnostics.Process[] processes =
                System.Diagnostics.Process.GetProcessesByName(name);
            try
            {
                if (processes.Length > 0)
                {
                    return true;
                }
            }
            finally
            {
                foreach (System.Diagnostics.Process process in processes)
                {
                    process.Dispose();
                }
            }
        }
        return false;
    }

    private void BrowseObsDirectory_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        var dialog = new OpenFolderDialog
        {
            Title = LocalizationManager.Text("選擇截圖資料夾", "Choose screenshot folder"),
            Multiselect = false,
        };
        string current = ObsDirectoryTextBox.Text.Trim();
        if (Directory.Exists(current))
        {
            dialog.InitialDirectory = current;
        }
        if (dialog.ShowDialog(this) == true)
        {
            ObsDirectoryTextBox.Text = dialog.FolderName;
        }
    }

    private void ShowSoundOwnedLook(bool owned)
    {
        Visibility rows = owned ? Visibility.Collapsed : Visibility.Visible;
        if (_selected?.Control == VirtualDeckButton.TrackListControl) rows = Visibility.Collapsed;
        ButtonTitleTextBox.Visibility = rows;
        ShowTitleRow.Visibility = rows;
        bool drawnControl = _selected != null && _selected.Control != VirtualDeckButton.KeyControl;
        KeyIconButton.Visibility = drawnControl ? Visibility.Collapsed : rows;
        KeyImageRow.Visibility = drawnControl ? Visibility.Collapsed : rows;
        ActiveIconRow.Visibility = drawnControl || _selected?.Toggle != true ? Visibility.Collapsed : rows;
        IconColourRow.Visibility = _selected != null && VirtualDeckColor.Mode(_selected).Length > 0
            ? Visibility.Collapsed : rows;
        SoundLookNote.Visibility = owned
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void UpdateSoundboardEditor(VirtualDeckAction? action)
    {
        bool soundboard = action?.Type.Equals(
            "soundboard",
            StringComparison.OrdinalIgnoreCase) == true;
        SoundboardSettingsPanel.Visibility = soundboard
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (!soundboard || action == null)
        {
            ShowSoundOwnedLook(false);
            return;
        }

        InitializeSoundboardSettings(action);
        bool previous = _updatingInspector;
        _updatingInspector = true;
        try
        {
            string operation = SoundOperation(action);
            bool stop = operation == "stop";
            SelectTag(SoundboardOperationComboBox, operation);
            SoundboardPlaybackPanel.Visibility = stop
                ? Visibility.Collapsed
                : Visibility.Visible;
            SoundboardStopHint.Visibility = stop
                ? Visibility.Visible
                : Visibility.Collapsed;
            ShowSoundFile(action);
            SoundboardVolumeSlider.Value = double.TryParse(
                Setting(action, "volume", "100"),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out double volume) && double.IsFinite(volume)
                    ? Math.Clamp(volume, SoundboardVolumeSlider.Minimum, SoundboardVolumeSlider.Maximum)
                    : 100;
            RefreshSoundboardVolumeText();
            PopulateKeySoundPicker(action);
            ShowSoundOwnedLook(StepOwnsKeyLook(action)
                && VirtualDeckAsset.ReferencedId(Setting(action, "sound")) != null);
        }
        finally
        {
            _updatingInspector = previous;
        }
    }

    /// <summary>What this action does when the key is pressed.</summary>
    private static string SoundOperation(VirtualDeckAction action)
    {
        string operation = Setting(action, "operation", action.Value)
            .Trim()
            .ToLowerInvariant();
        return operation is "stop" or "stopfile" or "toggle" ? operation : "play";
    }

    /// <summary>
    /// The sound's own name in the box, with the stored path behind it.
    /// </summary>
    /// <remarks>
    /// Sounds are stored under a hash of their contents, so the path reads as
    /// nonsense; the box is read-only, so its text is free to be the name as
    /// long as the path travels in the tag.
    /// </remarks>
    private void ShowSoundFile(VirtualDeckAction action)
    {
        string file = Setting(action, "file");
        SoundboardFileTextBox.Tag = file;
        SoundboardFileTextBox.Text = SoundDisplayName(Setting(action, "sound"), file);
        SoundboardFileTextBox.ToolTip = file.Length > 0 ? file : null;
    }

    private string SoundFilePath() =>
        SoundboardFileTextBox.Tag as string ?? string.Empty;

    private void SoundboardOperation_SelectionChanged(
        object sender,
        SelectionChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_updatingInspector
            || SelectedAction() is not VirtualDeckAction action
            || !action.Type.Equals("soundboard", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        string operation = SelectedTag(SoundboardOperationComboBox, "play");
        action.Value = operation;
        action.Settings["operation"] = operation;
        UpdateSoundboardEditor(action);
        SyncLegacyAction();
        ActionsListBox.Items.Refresh();
        RenderDeck();
    }

    private void SoundboardEditor_Changed(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_updatingInspector
            || SelectedAction() is not VirtualDeckAction action
            || !action.Type.Equals("soundboard", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string operation = SoundOperation(action);
        action.Value = operation;
        action.Settings["operation"] = operation;
        action.Settings["file"] = SoundFilePath();
        action.Settings["volume"] = SoundboardVolumeSlider.Value.ToString(
            "0",
            CultureInfo.InvariantCulture);
        SyncLegacyAction();
        RenderDeck();
    }

    /// <summary>How a library tile names its sound as a drag payload.</summary>
    private const string SoundPayloadPrefix = "sound:";

    private bool _populatingSoundPickers;

    private void ReleaseSoundPickerGuard()
    {
        _ = Dispatcher.BeginInvoke(new Action(() => _populatingSoundPickers = false),
            System.Windows.Threading.DispatcherPriority.Background);
    }


    private void RefreshSoundLibrary()
    {
        if (SoundLibraryItems == null)
        {
            return;
        }
        string search = ActionSearchTextBox?.Text.Trim() ?? string.Empty;
        SoundTile[] tiles = _layout.Assets
            .Where(IsAudio)
            .Where(sound => search.Length == 0
                || AssetDisplayName(sound).Contains(
                    search,
                    StringComparison.OrdinalIgnoreCase))
            .Select(BuildSoundTile)
            .ToArray();
        SoundLibraryItems.ItemsSource = tiles;
        // Stop-everything is a component, not a sound file, so it keeps the
        // look of a component and drags onto a key the same way. It answers
        // the search on its own name like any other.
        LibraryActionDefinition[] stop = [.. _libraryActions
            .Where(action => action.Id.Equals("soundboard.stop", StringComparison.OrdinalIgnoreCase))
            .Where(action => search.Length == 0
                || action.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                || action.Id.Contains(search, StringComparison.OrdinalIgnoreCase))];
        SoundStopItems.ItemsSource = stop;
        ShowLibraryGroupState(SoundLibraryGroup, "sounds", SoundLibraryItems,
            tiles.Length + stop.Length, search.Length > 0);
    }

    private SoundTile BuildSoundTile(VirtualDeckAsset sound)
    {
        ImageSource? image = LoadAssetImage(sound.Icon);
        return new SoundTile(
            SoundPayloadPrefix + sound.Id,
            AssetDisplayName(sound),
            SoundMeta(sound),
            image,
            VirtualDeckGlyphs.For("soundboard-play"),
            new SolidColorBrush(Color.FromRgb(0x17, 0x1E, 0x24)),
            new SolidColorBrush(Color.FromRgb(0x66, 0xE3, 0xFF)),
            image == null ? Visibility.Collapsed : Visibility.Visible,
            image == null ? Visibility.Visible : Visibility.Collapsed);
    }

    /// <summary>
    /// The bitmap an "asset:" reference names, or null when it names a
    /// built-in glyph, an SVG, or a file that has gone away.
    /// </summary>
    private ImageSource? LoadAssetImage(string icon)
    {
        string? id = VirtualDeckAsset.ReferencedId(icon);
        VirtualDeckAsset? asset = id == null
            ? null
            : _layout.Assets.FirstOrDefault(entry => string.Equals(
                entry.Id,
                id,
                StringComparison.OrdinalIgnoreCase));
        if (asset == null
            || asset.Mime.Equals(
                "image/svg+xml",
                StringComparison.OrdinalIgnoreCase)
            || !File.Exists(asset.Path))
        {
            return null;
        }
        try
        {
            return new System.Windows.Media.Imaging.BitmapImage(
                new Uri(asset.Path));
        }
        catch (Exception error) when (
            error is IOException or UriFormatException
                or NotSupportedException)
        {
            return null;
        }
    }

    private static string SoundMeta(VirtualDeckAsset sound)
    {
        string extension = Path.GetExtension(sound.Path)
            .TrimStart('.')
            .ToUpperInvariant();
        double kilobytes = sound.Length / 1024d;
        string size = kilobytes >= 1024
            ? (kilobytes / 1024).ToString("0.0", CultureInfo.InvariantCulture)
                + " MB"
            : kilobytes.ToString("0", CultureInfo.InvariantCulture) + " KB";
        return extension.Length == 0 ? size : $"{extension} · {size}";
    }

    private VirtualDeckAsset? SoundById(string id)
    {
        return _layout.Assets.FirstOrDefault(asset =>
            IsAudio(asset)
            && string.Equals(asset.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// A key made from a library entry: it takes the sound's title and image,
    /// which is the whole point of settling those once in the library.
    /// </summary>
    private VirtualDeckButton NewSoundButton(VirtualDeckAsset sound)
    {
        VirtualDeckButton button = NewButton(
            AssetDisplayName(sound),
            sound.Icon.Length > 0 ? sound.Icon : "soundboard-play",
            "soundboard",
            "play");
        button.ShowTitle = true;
        var action = new VirtualDeckAction
        {
            Type = "soundboard",
            Value = "play",
        };
        InitializeSoundboardSettings(action);
        action.Settings["sound"] = VirtualDeckAsset.ReferenceFor(sound.Id);
        action.Settings["file"] = sound.Path;
        button.Actions.Add(action);
        return button;
    }

    /// <summary>The library entry selected in the Sounds tab, if any.</summary>
    private VirtualDeckAsset? _selectedSound;

    /// <summary>
    /// The key's sound picker. The asset reference is what the layout stores;
    /// the "file" setting is a resolved path kept beside it so playback needs
    /// no lookup, so it is refreshed from the library rather than trusted.
    /// </summary>
    private void PopulateKeySoundPicker(VirtualDeckAction action)
    {
        VirtualDeckAsset[] sounds = [.. _layout.Assets.Where(IsAudio)];
        string selectedId = VirtualDeckAsset.ReferencedId(
            Setting(action, "sound")) ?? string.Empty;
        VirtualDeckAsset? selected = sounds.FirstOrDefault(asset =>
            string.Equals(asset.Id, selectedId, StringComparison.OrdinalIgnoreCase));
        if (selected != null)
        {
            action.Settings["file"] = selected.Path;
        }
        var choices = new List<SoundChoice>
        {
            new(string.Empty, LocalizationManager.Text("（未選擇）", "(none)")),
        };
        choices.AddRange(sounds.Select(asset =>
            new SoundChoice(asset.Id, AssetDisplayName(asset))));
        _populatingSoundPickers = true;
        SoundboardLibraryComboBox.ItemsSource = choices;
        SoundboardLibraryComboBox.SelectedValue = selected?.Id ?? string.Empty;
        ReleaseSoundPickerGuard();
        SoundboardFileTextBox.Text = Setting(action, "file");
    }

    /// <summary>
    /// Picking a library entry carries its title and image onto the key, which
    /// is the point of settling those once in the library. Both stay editable
    /// per key afterwards: this copies, it does not bind.
    /// </summary>
    private void SoundboardLibrary_SelectionChanged(
        object sender,
        SelectionChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_updatingInspector
            || _populatingSoundPickers
            || _selected == null
            || SelectedAction() is not VirtualDeckAction action
            || !action.Type.Equals("soundboard", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        string id =
            SoundboardLibraryComboBox.SelectedValue as string ?? string.Empty;
        VirtualDeckAsset? sound = id.Length == 0 ? null : SoundById(id);
        action.Settings["sound"] = sound == null
            ? string.Empty
            : VirtualDeckAsset.ReferenceFor(sound.Id);
        action.Settings["file"] = sound?.Path ?? string.Empty;
        if (sound != null && StepOwnsKeyLook(action))
        {
            _selected.Title = AssetDisplayName(sound);
            _selected.ShowTitle = true;
            if (sound.Icon.Length > 0)
            {
                _selected.Icon = sound.Icon;
            }
        }
        SoundboardFileTextBox.Text = sound?.Path ?? string.Empty;
        ShowSoundOwnedLook(sound != null && StepOwnsKeyLook(action));
        SyncLegacyAction();
        RenderDeck();
        UpdateInspector();
    }

    /// <summary>Jumps from a key to the entry it plays.</summary>
    private void EditSoundInLibrary_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (SelectedAction() is VirtualDeckAction action
            && VirtualDeckAsset.ReferencedId(Setting(action, "sound"))
                is string id
            && SoundById(id) is VirtualDeckAsset sound)
        {
            SelectSound(sound);
        }
    }

    private void SoundTile_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = eventArgs;
        if (sender is Button button
            && button.Tag is string payload
            && payload.StartsWith(
                SoundPayloadPrefix,
                StringComparison.OrdinalIgnoreCase)
            && SoundById(payload[SoundPayloadPrefix.Length..])
                is VirtualDeckAsset sound)
        {
            SelectSound(sound);
        }
    }

    private void SelectSound(VirtualDeckAsset? sound)
    {
        _selectedSound = sound;
        if (InspectorPanel != null)
        {
            InspectorPanel.IsEnabled = sound != null || _selected != null;
        }
        SoundInspectorPanel.Visibility = sound == null
            ? Visibility.Collapsed
            : Visibility.Visible;
        KeyInspectorScroll.Visibility = sound == null
            ? Visibility.Visible
            : Visibility.Collapsed;
        SoundEntryOverlay.Visibility = sound == null ? Visibility.Collapsed : Visibility.Visible;
        if (sound == null) return;
        _sheetReturnFocus = Keyboard.FocusedElement;
        KeyActionsOverlay.Visibility = Visibility.Collapsed;
        bool previous = _updatingInspector;
        _updatingInspector = true;
        try
        {
            SoundboardTitleTextBox.Text = AssetDisplayName(sound);
            ShowSoundImage(sound);
            int uses = SoundUsageCount(sound);
            SoundEntryUsageText.Text = uses == 0
                ? LocalizationManager.Text(
                    "還沒有按鍵使用它",
                    "Not used by any key yet")
                : string.Format(
                    CultureInfo.CurrentCulture,
                    LocalizationManager.Text(
                        "使用中 · {0} 顆按鍵",
                        uses == 1 ? "Used by 1 key" : "Used by {0} keys"),
                    uses);
        }
        finally
        {
            _updatingInspector = previous;
        }
    }

    private int SoundUsageCount(VirtualDeckAsset sound)
    {
        string reference = VirtualDeckAsset.ReferenceFor(sound.Id);
        return _layout.Profiles
            .SelectMany(profile => profile.Pages)
            .SelectMany(page => page.Buttons)
            .SelectMany(button => button.Actions)
            .Count(action => string.Equals(
                Setting(action, "sound"),
                reference,
                StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The entry's picture, as the key in the sheet's header and by
    /// file name beside its buttons.</summary>
    private void ShowSoundImage(VirtualDeckAsset sound)
    {
        SoundboardImageNameText.Text = SoundImageDescription(sound);
        ImageSource? image = LoadAssetImage(sound.Icon);
        SoundEntryKeyImage.Source = image;
        SoundEntryKeyGlyph.Visibility = image == null ? Visibility.Visible : Visibility.Collapsed;
        SoundEntryKeyGlyph.Data = GlyphGeometryConverter.For(VirtualDeckGlyphs.For("soundboard-play"));
    }

    private string SoundImageDescription(VirtualDeckAsset sound)
    {
        string? imageId = VirtualDeckAsset.ReferencedId(sound.Icon);
        VirtualDeckAsset? image = imageId == null
            ? null
            : _layout.Assets.FirstOrDefault(entry => string.Equals(
                entry.Id,
                imageId,
                StringComparison.OrdinalIgnoreCase));
        return image == null
            ? LocalizationManager.Text("（無圖片）", "(no image)")
            : AssetDisplayName(image);
    }

    private void ImportSound_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        var dialog = new OpenFileDialog
        {
            Title = LocalizationManager.Text("選擇音效檔案", "Choose sound file"),
            Filter = "Audio|*.wav;*.mp3;*.ogg;*.opus;*.flac;*.m4a;*.aac;*.wma",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        try
        {
            SelectSound(SoundById(RegisterAsset(dialog.FileName)));
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException
                or InvalidDataException)
        {
            MessageBox.Show(
                this,
                error.Message,
                (string)FindResource("VirtualDeck.ImportSound"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }
        RefreshSoundLibrary();
    }

    private SoundboardPlaybackRequest? SoundPreviewRequest(bool keyPreview)
    {
        if (!keyPreview)
            return _selectedSound is { } sound ? new() { FilePath = sound.Path, Volume = 1 } : null;
        if (SelectedAction() is not VirtualDeckAction action
            || !action.Type.Equals("soundboard", StringComparison.OrdinalIgnoreCase)) return null;
        string path = Setting(action, "file");
        if (path.Length == 0 && VirtualDeckAsset.ReferencedId(Setting(action, "sound")) is string id)
            path = SoundById(id)?.Path ?? "";
        return path.Length == 0 ? null : new()
        {
            FilePath = path,
            Volume = (float)(SoundboardVolumeSlider.Value / 100),
        };
    }

    private async void PreviewSound_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = eventArgs;
        SoundboardPlaybackRequest? request = SoundPreviewRequest(ReferenceEquals(sender, SoundboardPreviewButton));
        if (request is null) return;
        try
        {
            await SoundboardAudio.PlayAsync(request);
        }
        catch (Exception error) when (
            error is IOException or InvalidOperationException
                or UnauthorizedAccessException or OperationCanceledException
                or System.Runtime.InteropServices.COMException)
        {
            MessageBox.Show(
                this,
                error.Message,
                (string)FindResource("VirtualDeck.PreviewSound"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    /// <summary>
    /// Pushes a library entry's title and image onto every key that plays it.
    /// The key inspector hides those fields for a sound key and says the
    /// sound owns them, so they have to actually follow it.
    /// </summary>
    private void ApplySoundToKeys(VirtualDeckAsset sound)
    {
        string reference = VirtualDeckAsset.ReferenceFor(sound.Id);
        foreach (VirtualDeckButton button in _layout.Profiles
            .SelectMany(profile => profile.Pages)
            .SelectMany(page => page.Buttons))
        {
            if (!button.Actions.Any(action => string.Equals(
                Setting(action, "sound"),
                reference,
                StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }
            button.Title = AssetDisplayName(sound);
            button.ShowTitle = true;
            button.Icon = sound.Icon.Length > 0
                ? sound.Icon
                : "soundboard-play";
        }
    }

    private void SoundboardTitle_Changed(
        object sender,
        TextChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_updatingInspector || _selectedSound == null)
        {
            return;
        }
        _selectedSound.DisplayName = SoundboardTitleTextBox.Text.Trim();
        ApplySoundToKeys(_selectedSound);
        RefreshSoundLibrary();
        RenderDeck();
    }

    private void PickSoundImage_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_selectedSound == null)
        {
            return;
        }
        var dialog = new OpenFileDialog
        {
            Filter = "Images|*.png;*.jpg;*.jpeg;*.gif;*.webp;*.svg",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        try
        {
            _selectedSound.Icon = VirtualDeckAsset.ReferenceFor(
                RegisterAsset(dialog.FileName));
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException
                or InvalidDataException)
        {
            MessageBox.Show(
                this,
                error.Message,
                (string)FindResource("VirtualDeck.ChooseImage"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }
        ApplySoundToKeys(_selectedSound);
        ShowSoundImage(_selectedSound);
        RefreshSoundLibrary();
        RenderDeck();
    }

    private void ClearSoundImage_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_selectedSound == null)
        {
            return;
        }
        // Keys follow the entry, so clearing its image puts them back on the
        // built-in sound glyph rather than leaving a stale picture behind.
        _selectedSound.Icon = string.Empty;
        ApplySoundToKeys(_selectedSound);
        ShowSoundImage(_selectedSound);
        RefreshSoundLibrary();
        RenderDeck();
    }

    private void RemoveSound_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_selectedSound == null)
        {
            return;
        }
        int uses = SoundUsageCount(_selectedSound);
        if (uses > 0
            && MessageBox.Show(
                this,
                string.Format(
                    CultureInfo.CurrentCulture,
                    LocalizationManager.Text(
                        "有 {0} 顆按鍵正在使用這個音效，移除後它們會沒有音效。要繼續嗎？",
                        "{0} key(s) use this sound and will be left without "
                            + "one. Remove it?"),
                    uses),
                (string)FindResource("VirtualDeck.RemoveSound"),
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning) != MessageBoxResult.OK)
        {
            return;
        }
        string reference = VirtualDeckAsset.ReferenceFor(_selectedSound.Id);
        foreach (VirtualDeckAction action in _layout.Profiles
            .SelectMany(profile => profile.Pages)
            .SelectMany(page => page.Buttons)
            .SelectMany(button => button.Actions)
            .Where(candidate => string.Equals(
                Setting(candidate, "sound"),
                reference,
                StringComparison.OrdinalIgnoreCase)))
        {
            action.Settings["sound"] = string.Empty;
            action.Settings["file"] = string.Empty;
        }
        _layout.Assets.Remove(_selectedSound);
        SelectSound(null);
        PruneAssets();
        RefreshSoundLibrary();
        RenderDeck();
        UpdateInspector();
    }

    private void SoundboardVolumeSlider_ValueChanged(
        object sender,
        RoutedPropertyChangedEventArgs<double> eventArgs)
    {
        _ = eventArgs;
        RefreshSoundboardVolumeText();
        SoundboardEditor_Changed(sender, eventArgs);
    }

    private void RefreshSoundboardVolumeText()
    {
        if (SoundboardVolumeText is not null)
            SoundboardVolumeText.Text = SoundboardVolumeSlider.Value.ToString("0", CultureInfo.InvariantCulture);
    }

    private void CommitSoundboardVolume()
    {
        if (double.TryParse(SoundboardVolumeText.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            && double.IsFinite(value))
            SoundboardVolumeSlider.Value = Math.Clamp(Math.Round(value), SoundboardVolumeSlider.Minimum, SoundboardVolumeSlider.Maximum);
        RefreshSoundboardVolumeText();
    }

    private void SoundboardVolumeText_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        CommitSoundboardVolume();
    }

    private void SoundboardVolumeText_PreviewKeyDown(object sender, KeyEventArgs eventArgs)
    {
        _ = sender;
        if (eventArgs.Key == Key.Enter) CommitSoundboardVolume();
        else if (eventArgs.Key == Key.Escape)
            RefreshSoundboardVolumeText();
        else return;
        eventArgs.Handled = true;
    }

    private void UpdateMonitorEditor(VirtualDeckAction? action)
    {
        bool monitor = action?.Type.Equals(
            "monitor",
            StringComparison.OrdinalIgnoreCase) == true;
        MonitorSettingsPanel.Visibility = monitor
            ? Visibility.Visible : Visibility.Collapsed;
        if (!monitor || action == null)
        {
            return;
        }
        InitializeMonitorSettings(action);
        if (_monitorSensors.Count == 0)
        {
            _monitorSensors.AddRange(DefaultMonitorSensors());
        }
        bool previous = _updatingInspector;
        _updatingInspector = true;
        try
        {
            if (MonitorUsesAutomaticLabel(action))
            {
                action.Settings["label"] = _monitorSensors.FirstOrDefault(sensor => sensor.Key == action.Value)?.Caption
                    ?? VirtualDeckMonitorIdentity.ResolveLabel(action, _selected?.Title ?? "", !LocalizationManager.IsEnglish);
                action.Settings["labelMode"] = "auto";
                if (_selected != null && StepOwnsKeyLook(action))
                {
                    _selected.Title = action.Settings["label"];
                    ButtonTitleTextBox.Text = _selected.Title;
                }
            }
            RefreshMonitorSensorChoices();
            string visualization = Setting(action, "visualization").ToLowerInvariant() switch
            {
                "ring" => "circle",
                "bar" => "linear-bar",
                "chart" => "sparkline",
                "value" => "text",
                "circle" or "text" or "linear-bar" or "sparkline" => Setting(action, "visualization").ToLowerInvariant(),
                _ => "text",
            };
            action.Settings["visualization"] = visualization;
            SelectTag(MonitorVisualizationComboBox, visualization);
            SelectTag(MonitorStatisticComboBox, Setting(action, "statistic"));
            SelectTag(MonitorDecimalsComboBox, Setting(action, "decimals"));
            MonitorMinimumTextBox.Text = Setting(action, "minimum");
            MonitorMaximumTextBox.Text = Setting(action, "maximum");
            MonitorLabelTextBox.Text = Setting(action, "label");
            MonitorUnitTextBox.Text = Setting(action, "unit");
            LoadThresholds(action);
        }
        finally
        {
            _updatingInspector = previous;
        }
    }

    /// <summary>
    /// Writes the delay and the condition onto the Advanced header, so a
    /// shut section still reports what it is doing to the key.
    /// </summary>
    private void ShowAdvancedSummary(VirtualDeckAction? action)
    {
        int delay = action?.DelayMs ?? 0;
        string condition = action?.Condition?.Type ?? "always";
        string says = condition.Equals("always", StringComparison.OrdinalIgnoreCase)
            ? LocalizationManager.Text("總是執行", "always runs")
            : ConditionComboBox.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(item => Equals(item.Tag, condition))?.Content?.ToString()
              ?? condition;
        AdvancedActionExpander.Tag = PlaceDelayRow()
            ? says
            : LocalizationManager.Text($"延遲 {delay} 毫秒 · {says}", $"{delay} ms delay · {says}");
    }

    /// <summary>
    /// Puts the step's wait where design D has it: among several steps it
    /// sits in plain sight beside them as "wait", since the pause between
    /// steps is the point of having several; a key's only step keeps it in
    /// Advanced as "delay". Returns whether it is out in the open.
    /// </summary>
    private bool PlaceDelayRow()
    {
        bool open = _selected != null && _selected.Actions.Count(action => PressKey(action) == _actionPress) > 1;
        var main = (Panel)AdvancedActionExpander.Parent;
        Panel home = open ? main : AdvancedDelayHome;
        if (ActionDelayRow.Parent != home)
        {
            ((Panel)ActionDelayRow.Parent).Children.Remove(ActionDelayRow);
            home.Children.Insert(open ? main.Children.IndexOf(AdvancedActionExpander) : 0, ActionDelayRow);
        }
        ActionDelayRow.Margin = open ? new Thickness(0, 8, 0, 0) : new Thickness(0);
        ActionDelayLabel.Text = open ? LocalizationManager.Text("等待", "Wait") : LocalizationManager.Text("延遲", "Delay");
        ActionDelayUnit.Text = LocalizationManager.Text("毫秒", "ms");
        return open;
    }

    private void MonitorEditor_Changed(object sender, RoutedEventArgs eventArgs)
    {
        _ = eventArgs;
        if (_updatingInspector
            || SelectedAction() is not VirtualDeckAction action
            || !action.Type.Equals("monitor", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        string previousMetric = action.Value;
        string metric = MonitorSensorComboBox.SelectedValue as string
            ?? previousMetric;
        bool autoLabel = MonitorUsesAutomaticLabel(action);
        // Changing several text boxes raises nested TextChanged events. Apply one
        // complete sensor change before allowing the inspector to write it back.
        _updatingInspector = true;
        try
        {
        action.Value = metric;
        action.Settings["visualization"] =
            SelectedTag(MonitorVisualizationComboBox, "text");
        action.Settings["statistic"] =
            SelectedTag(MonitorStatisticComboBox, "current");
        action.Settings["decimals"] =
            SelectedTag(MonitorDecimalsComboBox, "0");
        if (!metric.Equals(previousMetric, StringComparison.Ordinal)
            && _monitorSensors.FirstOrDefault(item => item.Key == metric)
                is MonitorSensorChoice sensor)
        {
            MonitorMinimumTextBox.Text = sensor.Minimum.ToString(CultureInfo.InvariantCulture);
            MonitorMaximumTextBox.Text = sensor.Maximum.ToString(CultureInfo.InvariantCulture);
            MonitorUnitTextBox.Text = sensor.Unit;
            if (autoLabel)
            {
                MonitorLabelTextBox.Text = sensor.Caption;
                action.Settings["labelMode"] = "auto";
            }
        }
        if (ReferenceEquals(sender, MonitorLabelTextBox))
        {
            action.Settings["labelMode"] = string.IsNullOrWhiteSpace(MonitorLabelTextBox.Text)
                ? "auto" : "custom";
            if (string.IsNullOrWhiteSpace(MonitorLabelTextBox.Text))
                MonitorLabelTextBox.Text = _monitorSensors.FirstOrDefault(item => item.Key == metric)?.Caption
                    ?? VirtualDeckMonitorIdentity.Label(metric);
        }
        action.Settings["minimum"] = MonitorMinimumTextBox.Text.Trim();
        action.Settings["maximum"] = MonitorMaximumTextBox.Text.Trim();
        action.Settings["label"] = MonitorLabelTextBox.Text.Trim();
        action.Settings["unit"] = MonitorUnitTextBox.Text;
        SaveThresholds(action);
        if (_selected != null && StepOwnsKeyLook(action))
        {
            _selected.Title = action.Settings["label"];
            ButtonTitleTextBox.Text = _selected.Title;
            // Custom images remain custom; standard monitor icons follow the sensor.
            if (VirtualDeckAsset.ReferencedId(_selected.Icon) == null)
            {
                _selected.Icon = MonitorButtonIcon(metric);
                SelectIconTag(_selected.Icon);
            }
        }
        SyncLegacyAction();
        }
        finally { _updatingInspector = false; }
        RenderDeck();
    }

    private bool MonitorUsesAutomaticLabel(VirtualDeckAction action)
    {
        string mode = Setting(action, "labelMode");
        if (mode == "auto") return true;
        if (mode == "custom") return false;
        string label = Setting(action, "label");
        return VirtualDeckMonitorIdentity.IsDefaultLabel(label)
            || label.Equals(VirtualDeckMonitorIdentity.Label(action.Value), StringComparison.OrdinalIgnoreCase)
            || label.Equals(VirtualDeckMonitorIdentity.Label(action.Value, true), StringComparison.OrdinalIgnoreCase)
            || label.Equals(MetricLabel(action.Value), StringComparison.OrdinalIgnoreCase)
            || label == _monitorSensors.FirstOrDefault(item => item.Key == action.Value)?.Caption;
    }

    /// <summary>
    /// The drawing a monitoring key wears, from what it watches.
    /// </summary>
    /// <remarks>
    /// Everything that was not a processor or memory used to fall through to
    /// the display icon, so a GPU key, a disk key and a network key all wore
    /// a screen. The shared icon set has a drawing for each of them now, and
    /// the key follows the sensor it is pointed at.
    /// </remarks>
    /// <summary>The ways a reading can be drawn.</summary>
    private static readonly string[] MonitorVisualizations =
        ["text", "circle", "linear-bar", "sparkline"];

    /// <summary>
    /// A monitoring key that knows how it should look and not yet what it
    /// watches.
    /// </summary>
    private static VirtualDeckButton NewMonitorStyleButton(string visualization)
    {
        VirtualDeckButton button = NewButton(
            LocalizationManager.Text("選擇感測器", "Choose a sensor"),
            "gauge",
            "monitor",
            string.Empty);
        var action = new VirtualDeckAction { Type = "monitor", Value = string.Empty };
        button.Actions.Add(action);
        InitializeMonitorSettings(action);
        action.Settings["visualization"] = visualization;
        return button;
    }

    private static string MonitorButtonIcon(string metric) =>
        VirtualDeckMonitorIdentity.DeckIcon(metric);


    /// <summary>
    /// One thing a monitoring key can watch.
    /// </summary>
    /// <remarks>
    /// There are two kinds and they used to be poured into one flat list:
    /// the readings ScreenBridge works out itself, which exist on every
    /// machine, and the sensors this particular machine turns out to have.
    /// The same reading appeared twice under two names, and which one was
    /// picked decided whether the key kept working -- so the list says which
    /// is which now.
    /// </remarks>
    private sealed record MonitorSensorChoice(
        string Key,
        string DisplayName,
        string Unit,
        double Minimum,
        double Maximum,
        string Label = "",
        bool Discovered = false)
    {
        public string Caption => Label.Length > 0 ? Label
            : HardwareMetricKeys.IsDynamic(Key) ? DisplayName.Split('(')[0].Trim()
            : VirtualDeckMonitorIdentity.Label(Key,
                LocalizationManager.CurrentLanguage != LocalizationManager.English);

        /// <summary>The heading this choice sits under.</summary>
        public string GroupName => Discovered
            ? LocalizationManager.Text("這台機器的感測器", "Sensors on this machine")
            : LocalizationManager.Text("通用讀數", "Standard readings");
    }

    private sealed record ActionChoice(string Name, string Value);

    internal sealed class ActionListEntry(VirtualDeckEditor owner, VirtualDeckAction action)
    {
        internal VirtualDeckAction Action { get; } = action;

        /// <summary>What kind of action this is.</summary>
        public string Name => ActionDisplayName(Action);

        public string Icon => ActionIcon(Action);

        /// <summary>The library category its kind is listed under, for the colour of its key.</summary>
        public string Group => owner.ActionGroup(Action);

        /// <summary>Where it runs among its press's steps, from 1.</summary>
        public int Number => owner.StepNumber(Action);
    }

    private string ActionGroup(VirtualDeckAction action)
    {
        string type = action.Type.Trim().ToLowerInvariant();
        if (type == "smarthome") return "smarthome";
        return _libraryActions.FirstOrDefault(definition =>
                definition.Id.Equals(type, StringComparison.OrdinalIgnoreCase)
                || definition.Id.StartsWith(type + ".", StringComparison.OrdinalIgnoreCase))?.Group
            ?? "general";
    }

    /// <summary>
    /// Whether a step may give the key its look: title, picture, colour,
    /// kind of control. Only the key's first step does. One added after it
    /// is something more the key does, and must not repaint a key that was
    /// already made (a sound added to a YouTube key renamed it after the
    /// sound and swapped its icon for the sound's).
    /// </summary>
    private bool StepOwnsKeyLook(VirtualDeckAction action) =>
        _selected != null && ReferenceEquals(_selected.Actions.FirstOrDefault(), action);

    private int StepNumber(VirtualDeckAction action) => _selected == null ? 0
        : _selected.Actions.Where(entry => PressKey(entry) == PressKey(action)).ToList().IndexOf(action) + 1;

    private VirtualDeckAction? SelectedAction()
    {
        return (ActionsListBox.SelectedItem as ActionListEntry)?.Action;
    }

    private static string ActionDisplayName(VirtualDeckAction action)
    {
        string value = action.Value.ToLowerInvariant();
        return action.Type.ToLowerInvariant() switch
        {
            "none" => LocalizationManager.Text("尚未設定", "Not configured"),
            "hotkey" => LocalizationManager.Text("快捷鍵", "Hotkey"),
            "keydown" => LocalizationManager.Text("按住按鍵", "Hold key down"),
            "keyup" => LocalizationManager.Text("放開按鍵", "Release key"),
            "appvolume" => LocalizationManager.Text("應用程式音量", "Application volume"),
            "brightness" => LocalizationManager.Text("螢幕亮度", "Display brightness"),
            "windowhotkey" => LocalizationManager.Text("視窗快捷鍵", "Window shortcut"),
            "windowmove" or "windowplace" => LocalizationManager.Text("視窗位置", "Window placement"),
            "audiodevice" => LocalizationManager.Text("音訊裝置", "Audio device"),
            "close" => LocalizationManager.Text("關閉視窗", "Close window"),
            "script" => LocalizationManager.Text("執行命令", "Run command"),
            "midi" => "MIDI",
            "smarthome" => LocalizationManager.Text("智慧家庭", "Smart home"),
            "launch" => Setting(action, "targetKind") == "folder"
                ? LocalizationManager.Text("開啟資料夾", "Open folder")
                : LocalizationManager.Text("開啟程式或檔案", "Open app or file"),
            "url" => LocalizationManager.Text("開啟網站", "Open website"),
            "text" => LocalizationManager.Text("輸入文字", "Type text"),
            "media" => value switch
            {
                "next" => LocalizationManager.Text("下一首", "Next track"),
                "previous" => LocalizationManager.Text("上一首", "Previous track"),
                "stop" => LocalizationManager.Text("停止播放", "Stop playback"),
                _ => LocalizationManager.Text("播放／暫停", "Play / pause"),
            },
            "volume" => value switch
            {
                "up" => LocalizationManager.Text("增加音量", "Volume up"),
                "down" => LocalizationManager.Text("降低音量", "Volume down"),
                _ => LocalizationManager.Text("靜音", "Mute"),
            },
            "microphone" => value switch
            {
                "mute" => LocalizationManager.Text("麥克風靜音", "Mute microphone"),
                "unmute" => LocalizationManager.Text("開啟麥克風", "Unmute microphone"),
                _ => LocalizationManager.Text("切換麥克風", "Toggle microphone"),
            },
            "system" => value switch
            {
                "taskmanager" => LocalizationManager.Text("工作管理員", "Task Manager"),
                "lock" => LocalizationManager.Text("鎖定 Windows", "Lock Windows"),
                "sleep" => LocalizationManager.Text("睡眠", "Sleep"),
                "displayoff" => LocalizationManager.Text("關閉螢幕", "Turn displays off"),
                "restart" => LocalizationManager.Text("重新啟動", "Restart Windows"),
                "shutdown" => LocalizationManager.Text("關機", "Shut down Windows"),
                "signout" => LocalizationManager.Text("登出", "Sign out"),
                "extend" => LocalizationManager.Text("延伸螢幕", "Extend displays"),
                "duplicate" => LocalizationManager.Text("同步顯示", "Duplicate displays"),
                "internal" => LocalizationManager.Text("僅電腦螢幕", "PC screen only"),
                "external" => LocalizationManager.Text("僅第二螢幕", "Second screen only"),
                _ => LocalizationManager.Text("顯示桌面", "Show desktop"),
            },
            "soundboard" => SoundOperation(action) switch
            {
                "stop" => LocalizationManager.Text("停止所有音效", "Stop all sounds"),
                "stopfile" => LocalizationManager.Text("停止音效", "Stop sound"),
                "toggle" => LocalizationManager.Text("播放／停止", "Play / stop"),
                _ => LocalizationManager.Text("播放音效", "Play sound"),
            },
            "http" => "HTTP / Webhook",
            "spotify" when action.Value == "trackList" => LocalizationManager.Text("歌曲清單", "Track list"),
            "spotify" => "Spotify · " + (SpotifyActionChoices().FirstOrDefault(choice =>
                    choice.Value.Equals(Setting(action, "operation", action.Value),
                        StringComparison.OrdinalIgnoreCase))?.Name
                ?? LocalizationManager.Text("播放／暫停", "Play / pause")),
            "obs" => ObsActionChoices().FirstOrDefault(choice =>
                    choice.Value.Equals(
                        Setting(action, "operation", action.Value),
                        StringComparison.OrdinalIgnoreCase))?.Name
                ?? "OBS Studio",
            "delay" => LocalizationManager.Text("延遲", "Delay"),
            "page" => LocalizationManager.Text("跳到頁面", "Jump to page"),
            "back" => LocalizationManager.Text("返回", "Back"),
            "home" => LocalizationManager.Text("首頁", "Home"),
            "plugin" => LocalizationManager.Text("外掛動作", "Plugin action"),
            "monitor" => Setting(action, "label") is { Length: > 0 } label
                ? label
                : MetricLabel(action.Value),
            _ => action.Type,
        };
    }

    private static string ActionIcon(VirtualDeckAction action)
    {
        return action.Type.ToLowerInvariant() switch
        {
            "appvolume" => VirtualDeckGlyphs.For("appvolume"),
            "brightness" => VirtualDeckGlyphs.For("brightness"),
            "windowmove" or "windowplace" => VirtualDeckGlyphs.For("windowmove"),
            "windowhotkey" => VirtualDeckGlyphs.For("windowhotkey"),
            "audiodevice" => VirtualDeckGlyphs.For("audiodevice"),
            "close" => VirtualDeckGlyphs.For("close"),
            "script" => VirtualDeckGlyphs.For("script"),
            "midi" => VirtualDeckGlyphs.For("midi"),
            "smarthome" => SmartHomeActionGlyph(action),
            "launch" => "\uE8A7",
            "url" => "",
            "http" => "",
            "text" => "\uE8D2",
            "spotify" => Setting(action, "operation", action.Value).ToLowerInvariant() switch
            {
                "next" or "seekforward" => "\uE893",
                "previous" or "seekback" => "\uE892",
                "like" => "\uEB51",
                "shuffle" => "\uE8B1",
                "repeat" => "\uE8EE",
                "play" => "\uE8FD",
                "nowplaying" => "\uE8D6",
                "volume" or "volumeup" => "\uE995",
                "volumedown" => "\uE993",
                _ => "\uE768",
            },
            "media" => action.Value.ToLowerInvariant() switch
            {
                "next" => "\uE893",
                "previous" => "\uE892",
                "stop" => "\uE71A",
                _ => "\uE768",
            },
            "soundboard" => VirtualDeckGlyphs.For(SoundOperation(action) is "stop" or "stopfile"
                ? "soundboard-stop"
                : "soundboard-play"),
            "volume" => action.Value.Equals("down", StringComparison.OrdinalIgnoreCase)
                ? "\uE993" : "\uE995",
            "microphone" => "\uE720",
            "system" => action.Value.ToLowerInvariant() switch
            {
                "taskmanager" => "",
                "lock" => "",
                "sleep" => VirtualDeckGlyphs.For("sleep"),
                "shutdown" => VirtualDeckGlyphs.For("shutdown"),
                "restart" => VirtualDeckGlyphs.For("restart"),
                "signout" => VirtualDeckGlyphs.For("signout"),
                "displayoff" => VirtualDeckGlyphs.For("displayoff"),
                "extend" => VirtualDeckGlyphs.For("displayextend"),
                "duplicate" => VirtualDeckGlyphs.For("displayduplicate"),
                "internal" => VirtualDeckGlyphs.For("displayinternal"),
                "external" => VirtualDeckGlyphs.For("monitor"),
                _ => "",
            },
            "obs" => "\uE7FC",
            "delay" => "\uE916",
            "page" => "",
            "back" => "",
            "home" => "",
            "plugin" => "\uECAA",
            "monitor" => "\uE9D9",
            _ => "\uE765",
        };
    }

    private void ActionChoiceComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_updatingInspector
            || _selected == null
            || SelectedAction() is not VirtualDeckAction action
            || ActionChoiceComboBox.SelectedValue is not string value)
        {
            return;
        }

        bool previousUpdating = _updatingInspector;
        _updatingInspector = true;
        try
        {
            action.Value = value;
            if (action.Type.Equals("spotify", StringComparison.OrdinalIgnoreCase))
            {
                action.Settings.Remove("operation");
                UpdateActionValueEditor(action.Type, value);
            }
            else UpdateActionValueEditor(action.Type, value);
            ActionValueTextBox.Text = value;
            SyncLegacyAction();
            ActionTypeDisplayText.Text = ActionDisplayName(action);
            ActionsListBox.Items.Refresh();
        }
        finally
        {
            _updatingInspector = previousUpdating;
        }
    }

    private void BrowseActionFile_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (SelectedAction() == null)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = LocalizationManager.Text(
                "選擇程式或檔案",
                "Choose an application or file"),
            Filter = "Applications and shortcuts|*.exe;*.lnk;*.bat;*.cmd;*.com;*.msi|All files|*.*",
            CheckFileExists = true,
        };
        string current = ActionValueTextBox.Text.Trim().Trim('"');
        if (File.Exists(current))
        {
            dialog.InitialDirectory = Path.GetDirectoryName(current);
            dialog.FileName = Path.GetFileName(current);
        }
        if (dialog.ShowDialog(this) == true)
        {
            ActionValueTextBox.Text = dialog.FileName;
            if (_selected != null && SelectedAction() is { } step && StepOwnsKeyLook(step))
            {
                VirtualDeckAsset? icon =
                    VirtualDeckIconRenderer.EnsureIcon(_layout, _selected, _storage.Icons);
                if (icon != null)
                {
                    _selected.Icon = VirtualDeckAsset.ReferenceFor(icon.Id);
                    PruneAssets();
                    UpdateInspector();
                    RenderDeck();
                }
            }
        }
    }

    private void BrowseActionFolder_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        var dialog = new OpenFolderDialog
        {
            Title = LocalizationManager.Text(
                "選擇要開啟的資料夾",
                "Choose a folder to open"),
            Multiselect = false,
        };
        string current = ActionValueTextBox.Text.Trim().Trim('"');
        if (Directory.Exists(current))
        {
            dialog.InitialDirectory = current;
        }
        if (dialog.ShowDialog(this) == true)
        {
            ActionValueTextBox.Text = dialog.FolderName;
        }
    }

    private void OpenDeckFolderButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_profile == null
            || ActionChoiceComboBox.SelectedValue is not string targetId)
        {
            return;
        }

        VirtualDeckPage? target = _profile.Pages.FirstOrDefault(page =>
            page.Id.Equals(targetId, StringComparison.OrdinalIgnoreCase));
        if (target != null)
        {
            PageComboBox.SelectedItem = target;
        }
    }

    private void CaptureHotkeyButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        _capturingHotkey = true;
        CaptureHotkeyButton.Content = LocalizationManager.Text(
            "請按下快捷鍵…",
            "Press shortcut…");
        Focus();
        Keyboard.Focus(DeckCanvas);
    }

    /// <summary>
    /// Opens the browse menu under the button. One button, because the row
    /// is about the field; two entries, because Windows cannot offer a file
    /// and a folder in the same dialog.
    /// </summary>
    private void BrowseAction_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = eventArgs;
        if (sender is not Button button || button.ContextMenu is not ContextMenu menu) return;
        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void UpdateActionHint(string type)
    {
        ActionHintText.Text = type.ToLowerInvariant() switch
        {
            "none" => LocalizationManager.Text(
                "按 + 選擇這個動作。", "Use + to choose this action."),
            // The Record button beside the field says it.
            "hotkey" => string.Empty,
            // The two buttons beside the field already say this.
            "launch" => string.Empty,
            "url" => LocalizationManager.Text(
                "輸入完整網址，例如 https://example.com。",
                "Enter a full address, such as https://example.com."),
            "text" => string.Empty,
            "media" => string.Empty,
            "volume" => string.Empty,
            "microphone" => string.Empty,
            "system" => string.Empty,
            "http" => "https://…  or  {\"url\":\"…\",\"method\":\"POST\",\"body\":\"…\"}",
            "obs" => LocalizationManager.Text(
                "先開啟 OBS，再按「掃描 OBS」選擇場景與來源。",
                "Open OBS, then select Scan OBS to load scenes and sources."),
            "delay" => string.Empty,
            "page" => string.Empty,
            "plugin" => string.Empty,
            _ => string.Empty,
        };
    }

    private void RefreshPluginChoices(string selected)
    {
        DeckPluginChoice[] choices = VirtualDeckPluginStore.LoadAll(_storage.Plugins)
            .SelectMany(plugin => plugin.Actions.Select(action =>
                new DeckPluginChoice(
                    $"{plugin.Name} · {action.Name}",
                    $"{plugin.Id}/{action.Id}",
                    ResolvePluginIcon(plugin.Directory, action.Icon),
                    !string.IsNullOrWhiteSpace(action.PropertyInspector))))
            .ToArray();
        bool previous = _updatingInspector;
        _updatingInspector = true;
        try
        {
            PluginActionComboBox.ItemsSource = choices;
            PluginActionComboBox.SelectedValue = selected;
            UpdatePluginConfigurationButton();
        }
        finally { _updatingInspector = previous; }
    }

    private void PluginActionComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_updatingInspector
            || PluginActionComboBox.SelectedValue is not string value)
        {
            return;
        }
        ActionValueTextBox.Text = value;
        UpdatePluginConfigurationButton();
        if (_selected != null
            && SelectedAction() is { } step && StepOwnsKeyLook(step)
            && PluginActionComboBox.SelectedItem is DeckPluginChoice choice
            && File.Exists(choice.IconPath))
        {
            try
            {
                _selected.Icon = VirtualDeckAsset.ReferenceFor(
                    RegisterAsset(choice.IconPath));
                PruneAssets();
                UpdateInspector();
                RenderDeck();
            }
            catch (Exception error) when (error is IOException
                or UnauthorizedAccessException or InvalidDataException)
            {
                DiagnosticLog.Warning("PluginIconUnavailable", error.Message);
            }
        }
    }

    private static string ResolvePluginIcon(string directory, string icon)
    {
        if (string.IsNullOrWhiteSpace(icon))
        {
            return string.Empty;
        }
        string root = Path.GetFullPath(directory) + Path.DirectorySeparatorChar;
        string basePath = Path.GetFullPath(Path.Combine(directory, icon));
        if (!basePath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }
        return new[]
        {
            basePath,
            basePath + ".svg",
            basePath + ".png",
            basePath + "@2x.png",
        }.FirstOrDefault(File.Exists) ?? string.Empty;
    }

    private sealed record DeckPluginChoice(
        string DisplayName,
        string Value,
        string IconPath,
        bool HasPropertyInspector);

    private void UpdatePluginConfigurationButton()
    {
        ConfigurePluginButton.Visibility =
            PluginActionComboBox.SelectedItem is DeckPluginChoice
            {
                HasPropertyInspector: true,
            }
                ? Visibility.Visible
                : Visibility.Collapsed;
    }

    private async void ConfigurePluginButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_selected == null
            || SelectedAction() is not VirtualDeckAction action
            || !action.Type.Equals("plugin", StringComparison.OrdinalIgnoreCase)
            || PluginActionComboBox.SelectedItem is not DeckPluginChoice
            {
                HasPropertyInspector: true,
            })
        {
            return;
        }
        try
        {
            StreamDeckPropertyInspectorInfo info =
                await StreamDeckPluginRuntime.PropertyInspectorAsync(
                    _selected.Id,
                    action,
                    StreamDeckPluginContext.Create(
                        "screenbridge-editor",
                        _deviceName,
                        _layout,
                        _selected),
                    CancellationToken.None);
            string[] names = (PluginActionComboBox.SelectedItem as DeckPluginChoice)
                ?.DisplayName.Split(" · ", 2) ?? [];
            var window = new StreamDeckPropertyInspectorWindow(
                info,
                actionName: names.Length == 2 ? names[1] : string.Empty,
                pluginName: names.Length == 2 ? names[0] : string.Empty)
            {
                Owner = this,
            };
            _ = ModalBlur.ShowDialog(window, (UIElement)Content);
        }
        catch (Exception error) when (error is IOException
            or InvalidDataException
            or InvalidOperationException
            or UnauthorizedAccessException)
        {
            MessageBox.Show(
                this,
                error.Message,
                (string)FindResource("VirtualDeck.PluginSettings"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void AddActionButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = eventArgs;
        if (_selected == null
            || _selected.Actions.Count >= 32 && SelectedAction()?.Type != "none"
            || sender is not Button source)
        {
            return;
        }
        var menu = new ContextMenu
        {
            Background = (Brush)FindResource("EditorPanelBrush"),
            BorderBrush = (Brush)FindResource("EditorRuleBrush"),
            BorderThickness = new Thickness(1),
            Foreground = (Brush)FindResource("EditorInkBrush"),
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            PlacementTarget = source,
        };
        foreach (var group in _libraryActions.GroupBy(action => action.Group))
        {
            var category = new MenuItem { Header = LibraryGroupName(group.Key) };
            foreach (LibraryActionDefinition preset in group)
            {
                var item = new MenuItem
                {
                    Header = preset.Name,
                    Tag = new ActionPresetChoice(preset, PressOfRow(source.Tag)),
                };
                item.Click += AddActionPreset_Click;
                category.Items.Add(item);
            }
            menu.Items.Add(category);
        }
        source.ContextMenu = menu;
        menu.IsOpen = true;
    }

    private string LibraryGroupName(string group) => group switch
    {
        "general" => FindResource("VirtualDeck.Library.General") as string ?? group,
        "media" => FindResource("VirtualDeck.Library.Media") as string ?? group,
        "system" => FindResource("VirtualDeck.Library.System") as string ?? group,
        "navigation" => FindResource("VirtualDeck.Library.Navigation") as string ?? group,
        "monitoring" => FindResource("VirtualDeck.Library.Monitoring") as string ?? group,
        "obs" => FindResource("VirtualDeck.Library.Obs") as string ?? group,
        "spotify" => FindResource("VirtualDeck.Library.Spotify") as string ?? group,
        "smarthome" => FindResource("VirtualDeck.Library.SmartHome") as string ?? group,
        "automation" => FindResource("VirtualDeck.Library.Automation") as string ?? group,
        _ => group,
    };

    private void AddActionPreset_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = eventArgs;
        if (_selected == null
            || _selected.Actions.Count >= 32
            || sender is not MenuItem
            {
                Tag: ActionPresetChoice choice,
            })
        {
            return;
        }
        VirtualDeckButton source = CreateButton(choice.Preset.Id);
        VirtualDeckAction action = source.Actions.FirstOrDefault()
            ?? new VirtualDeckAction
            {
                Type = source.Action,
                Value = source.Value,
            };
        if (SelectedAction() is { Type: "none" } placeholder)
        {
            int index = _selected.Actions.IndexOf(placeholder);
            action.Condition = placeholder.Condition;
            action.Press = choice.Press;
            action.DelayMs = placeholder.DelayMs;
            _selected.Actions[index] = action;
            RefreshActions(index);
            SyncLegacyAction();
            return;
        }
        action.Press = choice.Press;
        if (_selected.ExecutionMode.Equals(
                VirtualDeckButton.SwitchMode,
                StringComparison.OrdinalIgnoreCase))
        {
            int active = _selected.Actions.Count(entry =>
                entry.Condition?.Type.Equals(
                    "active",
                    StringComparison.OrdinalIgnoreCase) == true);
            int inactive = _selected.Actions.Count(entry =>
                entry.Condition?.Type.Equals(
                    "inactive",
                    StringComparison.OrdinalIgnoreCase) == true);
            action.Condition = new VirtualDeckCondition
            {
                Type = active <= inactive ? "active" : "inactive",
            };
        }
        _selected.Actions.Add(action);
        RefreshActions(_selected.Actions.Count - 1);
        SyncLegacyAction();
    }

    private void RemoveActionButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_selected == null
            || SelectedAction() is not VirtualDeckAction action
            || _selected.Actions.Count <= 1)
        {
            return;
        }
        int index = _selected.Actions.IndexOf(action);
        _selected.Actions.Remove(action);
        RefreshActions(Math.Min(index, _selected.Actions.Count - 1));
        SyncLegacyAction();
    }

    private void MoveActionUpButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        MoveAction(-1);
    }

    private void MoveActionDownButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        MoveAction(1);
    }

    private void MoveAction(int delta)
    {
        if (_selected == null
            || SelectedAction() is not VirtualDeckAction action)
        {
            return;
        }
        int from = _selected.Actions.IndexOf(action);
        int to = Math.Clamp(from + delta, 0, _selected.Actions.Count - 1);
        if (from == to)
        {
            return;
        }
        _selected.Actions.RemoveAt(from);
        _selected.Actions.Insert(to, action);
        RefreshActions(to);
        SyncLegacyAction();
    }

    private void SyncLegacyAction()
    {
        if (_selected?.Actions.FirstOrDefault() is not { } action)
        {
            return;
        }
        _selected.Action = action.Type;
        _selected.Value = action.Value;
    }

    private void ChooseButtonColor_Click(object sender, RoutedEventArgs args) => SetColorTarget(active: false);
    private void ChooseActiveButtonColor_Click(object sender, RoutedEventArgs args) => SetColorTarget(active: true);


    private static string? ChooseColor(string value)
    {
        Color current = ParseColor(value);
        using var dialog = new System.Windows.Forms.ColorDialog
        {
            FullOpen = true,
            Color = System.Drawing.Color.FromArgb(
                current.R,
                current.G,
                current.B),
        };
        return dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK
            ? $"#{dialog.Color.R:X2}{dialog.Color.G:X2}{dialog.Color.B:X2}"
            : null;
    }

    private void DeleteButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_page == null || _selected == null)
        {
            return;
        }
        _page.Buttons.Remove(_selected);
        _selected = null;
        UpdateInspector();
        RenderDeck();
    }

    private bool TryFindOpenPosition(
        VirtualDeckButton button,
        out int column,
        out int row)
    {
        for (row = 0; row <= _layout.Rows - button.RowSpan; row++)
        {
            for (column = 0;
                column <= _layout.Columns - button.ColumnSpan;
                column++)
            {
                if (!Overlaps(
                        button,
                        column,
                        row,
                        button.ColumnSpan,
                        button.RowSpan))
                {
                    return true;
                }
            }
        }
        column = 0;
        row = 0;
        return false;
    }

    private bool Overlaps(
        VirtualDeckButton? selected,
        int column,
        int row,
        int columnSpan,
        int rowSpan)
    {
        return _page?.Buttons.Any(button =>
            !ReferenceEquals(button, selected)
            && column < button.Column + button.ColumnSpan
            && column + columnSpan > button.Column
            && row < button.Row + button.RowSpan
            && row + rowSpan > button.Row) == true;
    }

    private static void SelectTag(ComboBox comboBox, string value)
    {
        comboBox.SelectedItem = comboBox.Items
            .OfType<ComboBoxItem>()
            .FirstOrDefault(item => string.Equals(
                item.Tag as string,
                value,
                StringComparison.OrdinalIgnoreCase));
        if (comboBox.SelectedIndex < 0 && !string.IsNullOrWhiteSpace(value))
        {
            // Keep what the key actually has. Falling back to the first entry
            // meant the next edit wrote that entry onto the key.
            var carried = new ComboBoxItem { Tag = value, Content = value };
            comboBox.Items.Add(carried);
            comboBox.SelectedItem = carried;
            return;
        }
        comboBox.SelectedIndex = comboBox.SelectedIndex < 0
            ? 0
            : comboBox.SelectedIndex;
    }

    /// <summary>
    /// Icons from a Stream Deck icon pack. The packs are plain zips of
    /// pictures, so the ones already downloaded work here; this imports one
    /// and lets a key be given any icon from the ones imported.
    /// </summary>
    private void IconPack_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_selected == null)
        {
            return;
        }
        IReadOnlyList<StreamDeckIconPackImporter.Icon> icons =
            StreamDeckIconPackImporter.Installed();
        if (icons.Count == 0
            && MessageBox.Show(
                this,
                LocalizationManager.Text(
                    "\u9084\u6c92\u6709\u532f\u5165\u4efb\u4f55\u5716\u793a\u5305\u3002\u73fe\u5728\u532f\u5165\u4e00\u500b\uff1f",
                    "No icon packs have been imported. Import one now?"),
                (string)FindResource("VirtualDeck.IconPacks"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }
        if (icons.Count == 0)
        {
            icons = ImportIconPack();
            if (icons.Count == 0)
            {
                return;
            }
        }
        var rows = icons
            .Select(icon => (icon.Name, string.Empty, VirtualDeckGlyphs.For("launch"), icon.Path))
            .ToArray();
        var chooser = new VirtualDeckPlaylistWindow(
            (string)FindResource("VirtualDeck.IconPacks"),
            rows,
            valuesArePictures: true)
        {
            Owner = this,
        };
        if (chooser.ShowDialog() != true || chooser.ChosenValue == null)
        {
            return;
        }
        try
        {
            _selected.Icon = VirtualDeckAsset.ReferenceFor(
                RegisterAsset(chooser.ChosenValue));
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(
                this,
                error.Message,
                (string)FindResource("VirtualDeck.IconPacks"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }
        RenderDeck();
        UpdateInspector();
    }

    private IReadOnlyList<StreamDeckIconPackImporter.Icon> ImportIconPack()
    {
        var dialog = new OpenFileDialog
        {
            Filter = "Stream Deck icon pack|*.streamDeckIconPack;*.zip",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != true)
        {
            return [];
        }
        try
        {
            _ = StreamDeckIconPackImporter.Import(dialog.FileName);
            return StreamDeckIconPackImporter.Installed();
        }
        catch (Exception error) when (
            error is IOException or InvalidDataException
                or UnauthorizedAccessException)
        {
            MessageBox.Show(
                this,
                error.Message,
                (string)FindResource("VirtualDeck.IconPacks"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return [];
        }
    }

    private void ChooseKeyImage_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_selected == null)
        {
            return;
        }
        var dialog = new OpenFileDialog
        {
            Filter = "Images|*.png;*.jpg;*.jpeg;*.gif;*.webp;*.svg",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        try
        {
            _selected.Icon = VirtualDeckAsset.ReferenceFor(
                RegisterAsset(dialog.FileName));
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(
                this,
                error.Message,
                (string)FindResource("VirtualDeck.ChooseImage"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }
        RenderDeck();
        UpdateInspector();
    }

    private void ChooseActiveKeyImage_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_selected == null)
        {
            return;
        }
        var dialog = new OpenFileDialog
        {
            Filter = "Images|*.png;*.jpg;*.jpeg;*.gif;*.webp;*.svg",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        try
        {
            _selected.ActiveIcon = VirtualDeckAsset.ReferenceFor(
                RegisterAsset(dialog.FileName));
            UpdateInspector();
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(
                this,
                error.Message,
                (string)FindResource("VirtualDeck.ChooseImage"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void ClearActiveKeyImage_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_selected == null)
        {
            return;
        }
        _selected.ActiveIcon = string.Empty;
        PruneAssets();
        UpdateInspector();
    }

    private void ClearKeyImage_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_selected == null
            || VirtualDeckAsset.ReferencedId(_selected.Icon) == null)
        {
            return;
        }
        _selected.Icon = "hotkey";
        PruneAssets();
        RenderDeck();
        UpdateInspector();
    }

    /// <summary>
    /// Copies the picture into the deck's own folder and records its hash.
    /// Identical pictures collapse onto one asset, so the same image used on
    /// several keys is stored - and later transferred - once.
    /// </summary>
    private string RegisterAsset(string sourcePath)
    {
        const int maximumAssetSize = 16 * 1024 * 1024;
        if (new FileInfo(sourcePath).Length > maximumAssetSize)
        {
            throw new InvalidDataException(
                "Virtual Deck key images and sounds must be 16 MB or smaller.");
        }
        byte[] content = File.ReadAllBytes(sourcePath);
        string sha256 = Convert.ToHexString(SHA256.HashData(content))
            .ToLowerInvariant();
        VirtualDeckAsset? existing = _layout.Assets.FirstOrDefault(entry =>
            string.Equals(entry.Sha256, sha256, StringComparison.OrdinalIgnoreCase));
        if (existing != null && File.Exists(existing.Path))
        {
            if (string.IsNullOrWhiteSpace(existing.DisplayName))
            {
                existing.DisplayName = Path.GetFileName(sourcePath);
            }
            return existing.Id;
        }

        string extension = Path.GetExtension(sourcePath);
        string mime = MimeFor(extension);
        string root = Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData),
            "ScreenBridge",
            mime.StartsWith("audio/", StringComparison.OrdinalIgnoreCase)
                ? "deck-sounds"
                : "deck-images");
        Directory.CreateDirectory(root);
        string destination = Path.Combine(root, sha256 + extension);
        if (!File.Exists(destination))
        {
            File.WriteAllBytes(destination, content);
        }

        var asset = new VirtualDeckAsset
        {
            Mime = mime,
            Path = destination,
            DisplayName = Path.GetFileName(sourcePath),
            Sha256 = sha256,
            Length = content.LongLength,
        };
        _layout.Assets.Add(asset);
        return asset.Id;
    }

    /// <summary>Drops assets nothing references any more.</summary>
    private void PruneAssets()
    {
        var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (VirtualDeckButton button in _layout.Profiles
            .SelectMany(profile => profile.Pages)
            .SelectMany(page => page.Buttons))
        {
            Reference(button.Icon);
            Reference(button.ActiveIcon);
        }
        // Sound library entries outlive the keys that use them: a library you
        // must assign to a key before it survives a save is not a library.
        // Removing one is an explicit action in the editor, and each entry
        // keeps the key image it owns alive with it.
        foreach (VirtualDeckAsset asset in _layout.Assets.Where(IsAudio))
        {
            referenced.Add(asset.Id);
            Reference(asset.Icon);
        }
        _layout.Assets.RemoveAll(asset => !referenced.Contains(asset.Id));

        void Reference(string? icon)
        {
            string? id = VirtualDeckAsset.ReferencedId(icon);
            if (!string.IsNullOrEmpty(id))
            {
                referenced.Add(id);
            }
        }
    }

    private static string MimeFor(string extension)
    {
        return extension.ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".svg" => "image/svg+xml",
            ".wav" => "audio/wav",
            ".mp3" => "audio/mpeg",
            ".ogg" or ".opus" => "audio/ogg",
            ".flac" => "audio/flac",
            ".m4a" or ".aac" => "audio/mp4",
            ".wma" => "audio/x-ms-wma",
            _ => "image/png",
        };
    }

    private static bool IsAudio(VirtualDeckAsset asset)
    {
        return asset.IsAudio;
    }

    /// <summary>The name the sound library shows, from the asset the action
    /// already points at. Falling back to the stored path only names it after
    /// its content hash, which is what the list used to show.</summary>
    private string SoundDisplayName(string reference, string file)
    {
        string? id = VirtualDeckAsset.ReferencedId(reference);
        VirtualDeckAsset? asset = id == null
            ? null
            : _layout.Assets?.FirstOrDefault(entry =>
                entry.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        asset ??= file.Length == 0
            ? null
            : _layout.Assets?.FirstOrDefault(entry =>
                entry.Path.Equals(file, StringComparison.OrdinalIgnoreCase));
        if (asset != null) return AssetDisplayName(asset);
        return file.Length > 0 ? Path.GetFileNameWithoutExtension(file) : string.Empty;
    }

    private string AssetDisplayName(VirtualDeckAsset asset)
    {
        if (!string.IsNullOrWhiteSpace(asset.DisplayName))
        {
            return asset.DisplayName;
        }
        string generatedRoot = Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData),
            "ScreenBridge",
            "deck-icons");
        string fullPath = Path.GetFullPath(asset.Path);
        string fullRoot = Path.GetFullPath(generatedRoot)
            .TrimEnd(Path.DirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(
                fullRoot,
                StringComparison.OrdinalIgnoreCase)
            ? (string)FindResource("VirtualDeck.AutomaticAppIcon")
            : Path.GetFileName(asset.Path);
    }

    private static string SelectedTag(ComboBox comboBox, string fallback)
    {
        return (comboBox.SelectedItem as ComboBoxItem)?.Tag as string
            ?? fallback;
    }

    private static Color ParseColor(string value)
    {
        try
        {
            return (Color)ColorConverter.ConvertFromString(value);
        }
        catch (FormatException)
        {
            return Color.FromRgb(0x66, 0xE3, 0xFF);
        }
    }

    /// <summary>
    /// What the picker offers: every drawing once, grouped the way the action
    /// library is. Names that only alias a drawing listed here (Spotify's
    /// shuffle is the media shuffle) stay out, so no picture shows twice;
    /// check-deck-icons.ps1 holds the list to that.
    /// </summary>
    private static readonly (string Zh, string En, (string Icon, string Zh, string En)[] Icons)[] IconGroups =
    [
        ("媒體與音訊", "Media & audio",
        [
            ("play", "播放", "Play"), ("pause", "暫停", "Pause"), ("stop", "停止", "Stop"),
            ("previous", "上一首", "Previous"), ("next", "下一首", "Next"), ("seekback", "倒轉", "Seek back"),
            ("seekforward", "快轉", "Seek forward"), ("shuffle", "隨機播放", "Shuffle"), ("repeat", "重複播放", "Repeat"),
            ("repeatone", "單曲循環", "Repeat one"), ("volume", "音量", "Volume"), ("volumeup", "提高音量", "Volume up"),
            ("volumedown", "降低音量", "Volume down"), ("mute", "靜音", "Mute"), ("appvolume", "應用程式音量", "App volume"),
            ("audiodevice", "音訊裝置", "Audio device"), ("mic", "麥克風", "Microphone"), ("micoff", "麥克風靜音", "Microphone muted"),
            ("soundboard-play", "音效", "Sound effect"), ("heart", "收藏", "Favourite"),
        ]),
        ("Windows 系統", "Windows",
        [
            ("desktop", "顯示桌面", "Show desktop"), ("displayinternal", "僅電腦螢幕", "PC screen only"),
            ("monitor", "螢幕", "Screen"), ("displayextend", "延伸螢幕", "Extend displays"),
            ("displayduplicate", "同步顯示", "Duplicate displays"), ("displayoff", "關閉螢幕", "Displays off"),
            ("lock", "鎖定", "Lock"), ("sleep", "睡眠", "Sleep"), ("restart", "重新啟動", "Restart"),
            ("power", "電源", "Power"), ("signout", "登出", "Sign out"), ("screenshot", "截圖", "Screenshot"),
            ("tasklist", "工作管理員", "Task Manager"), ("settings", "設定", "Settings"), ("launch", "程式", "Application"),
            ("folder", "資料夾", "Folder"), ("open", "開啟檔案", "Open file"), ("url", "連結", "Link"),
            ("website", "網站", "Website"), ("hotkey", "鍵盤", "Keyboard"), ("windowhotkey", "視窗快捷鍵", "Window shortcut"),
            ("windowmove", "視窗位置", "Window placement"), ("close", "關閉", "Close"), ("script", "命令", "Command"),
            ("text", "文字", "Text"), ("delay", "延遲", "Delay"), ("plugin", "外掛", "Plugin"),
            ("save", "儲存", "Save"), ("cloud", "雲端", "Cloud"), ("layers", "圖層", "Layers"),
        ]),
        ("系統監控", "Monitoring",
        [
            ("chip", "CPU", "CPU"), ("gpu", "GPU", "GPU"), ("memory", "記憶體", "Memory"), ("storage", "儲存空間", "Storage"),
            ("network", "網路", "Network"), ("temperature", "溫度", "Temperature"), ("battery", "電池", "Battery"),
            ("gauge", "儀表", "Gauge"), ("chart-bar", "長條圖", "Bar chart"), ("chart-line", "曲線圖", "Line chart"),
        ]),
        ("智慧家庭", "Smart home",
        [
            ("smarthome", "智慧家庭", "Smart home"), ("smartplug", "插座", "Power socket"), ("switch", "開關", "Switch"),
            ("brightness", "亮度", "Brightness"), ("palette", "顏色", "Colour"), ("lightmode", "日光／彩光", "White / colour"),
            ("lightbulb", "燈泡", "Light bulb"), ("lamp", "檯燈／落地燈", "Lamp"), ("lamppendant", "吊燈", "Pendant light"),
            ("tv", "電視", "TV"), ("aircon", "冷氣", "Air conditioner"), ("fan", "風扇", "Fan"), ("door", "門", "Door"),
            ("securitycamera", "攝影機", "Security camera"), ("speaker", "音響", "Speaker"), ("vacuum", "掃地機器人", "Robot vacuum"),
            ("humidifier", "除濕／加濕", "Humidifier"), ("purifier", "空氣清淨", "Air purifier"),
        ]),
        ("OBS／直播", "OBS & streaming",
        [
            ("record", "錄製", "Record"), ("broadcast", "直播", "Broadcast"), ("scene", "場景", "Scene"),
            ("transition", "轉場", "Transition"), ("preview", "預覽場景", "Preview scene"), ("studiomode", "工作室模式", "Studio mode"),
            ("visibility", "顯示／隱藏", "Show / hide"), ("filter", "濾鏡", "Filter"), ("camera", "虛擬攝影機", "Virtual camera"),
            ("screenshare", "分享畫面", "Share screen"), ("marker", "標記", "Marker"), ("replay", "重播", "Replay"),
            ("disconnect", "中斷連線", "Disconnect"), ("midi", "MIDI", "MIDI"),
        ]),
        ("Spotify", "Spotify",
        [
            ("spotify", "Spotify", "Spotify"), ("spotifylist", "播放清單", "Playlist"), ("spotifynow", "目前播放", "Now playing"),
        ]),
        ("應用程式", "Apps",
        [
            ("discord", "Discord", "Discord"), ("youtube", "YouTube", "YouTube"), ("twitch", "Twitch", "Twitch"),
            ("steam", "Steam", "Steam"), ("googledrive", "Google Drive", "Google Drive"), ("chrome", "Chrome", "Chrome"),
            ("teams", "Teams", "Teams"), ("whatsapp", "WhatsApp", "WhatsApp"), ("telegram", "Telegram", "Telegram"),
            ("github", "GitHub", "GitHub"),
        ]),
        ("常用", "Everyday",
        [
            ("gamepad", "遊戲", "Games"), ("calculator", "計算機", "Calculator"), ("calendar", "行事曆", "Calendar"),
            ("mail", "郵件", "Mail"), ("chat", "聊天", "Chat"), ("clipboard", "剪貼簿", "Clipboard"),
            ("search", "搜尋", "Search"), ("wifi", "Wi-Fi", "Wi-Fi"), ("bluetooth", "藍牙", "Bluetooth"),
            ("videocall", "視訊", "Video call"),
        ]),
        ("導覽", "Navigation",
        [
            ("home", "首頁", "Home"), ("back", "返回", "Back"), ("jump", "跳頁", "Jump to page"),
            ("caret-left", "上一頁", "Previous page"), ("caret-right", "下一頁", "Next page"),
        ]),
    ];

    private void PopulateIconChoices()
    {
        if (IconChoicesListBox.Items.Count > 0) return;
        foreach (var group in IconGroups)
        {
            // A heading row, not a choice: no tag, so nothing selects it.
            IconChoicesListBox.Items.Add(new ListBoxItem
            {
                Width = 330, Height = double.NaN, Padding = new Thickness(2, 0, 0, 0), Margin = new Thickness(0, 10, 0, 2),
                Focusable = false, IsHitTestVisible = false,
                Content = new TextBlock
                {
                    Text = LocalizationManager.Text(group.Zh, group.En),
                    FontSize = TextScale.Caption, Foreground = (Brush)FindResource("MutedTextBrush"),
                },
            });
            foreach (var (name, zh, en) in group.Icons)
            {
                string label = LocalizationManager.Text(zh, en);
                var item = new ListBoxItem
                {
                    Tag = name, Width = 44, Height = 44, Padding = new Thickness(9), Margin = new Thickness(2),
                    ToolTip = label,
                    Content = new System.Windows.Shapes.Path
                    {
                        Data = GlyphGeometryConverter.For(VirtualDeckGlyphs.For(name)),
                        Fill = (Brush)FindResource("EditorInkBrush"), Stretch = Stretch.Uniform,
                    },
                };
                System.Windows.Automation.AutomationProperties.SetName(item, label);
                IconChoicesListBox.Items.Add(item);
            }
        }
    }

    private static VirtualDeckLayout Clone(VirtualDeckLayout source)
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(source);
        return JsonSerializer.Deserialize<VirtualDeckLayout>(json)
            ?? VirtualDeckSettingsStore.CreateDefaultLayout();
    }

    private void SaveButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        VirtualDeckProfile defaultProfile = _layout.Profiles.FirstOrDefault(
            profile => profile.Id.Equals(
                _layout.DefaultProfileId,
                StringComparison.OrdinalIgnoreCase))
            ?? _layout.Profiles[0];
        _layout.DefaultProfileId = defaultProfile.Id;
        _layout.Pages = defaultProfile.Pages;
        RenderKeyIcons();
        DialogResult = true;
    }

    /// <summary>
    /// Turns each key's icon into a picture the receiver can draw, so both
    /// ends show the same thing instead of each interpreting a glyph name.
    /// A launch key picks up the target program's own icon here.
    /// </summary>
    private void RenderKeyIcons()
    {
        foreach (VirtualDeckButton button in _layout.Profiles
            .SelectMany(profile => profile.Pages)
            .SelectMany(page => page.Buttons))
        {
            try
            {
                VirtualDeckAsset? asset =
                    VirtualDeckIconRenderer.EnsureIcon(_layout, button, _storage.Icons);
                if (asset != null)
                {
                    button.Icon = VirtualDeckAsset.ReferenceFor(asset.Id);
                }
            }
            catch (Exception error) when (
                error is IOException or UnauthorizedAccessException)
            {
                // A key that cannot be rendered keeps its glyph name; the
                // receiver falls back to its own drawing rather than losing
                // the key altogether.
                DiagnosticLog.Warning(
                    "VirtualDeckIconFailed",
                    $"Could not render the icon for '{button.Title}': "
                        + error.Message);
            }
        }
        PruneAssets();
    }

    /// <summary>
    /// Applies a named keypad layout. Elgato's rule is that shrinking never
    /// deletes keys: they are consumed in order from the upper-left corner,
    /// so a smaller layout keeps as many as fit and the rest reappear when a
    /// larger one is chosen.
    /// </summary>
    private void ApplyGrid(int columns, int rows)
    {
        var placements = new Dictionary<
            VirtualDeckButton,
            (int Column, int Row)>();
        foreach (VirtualDeckPage page in _layout.Profiles
            .SelectMany(profile => profile.Pages))
        {
            var occupied = new bool[columns, rows];
            foreach (VirtualDeckButton button in page.Buttons)
            {
                if (button.ColumnSpan > columns || button.RowSpan > rows)
                {
                    RejectGridChange();
                    return;
                }
                int column = button.Column;
                int row = button.Row;
                if (!CanPlace(
                        occupied,
                        column,
                        row,
                        button.ColumnSpan,
                        button.RowSpan))
                {
                    bool found = false;
                    for (row = 0;
                        row <= rows - button.RowSpan && !found;
                        row++)
                    {
                        for (column = 0;
                            column <= columns - button.ColumnSpan;
                            column++)
                        {
                            if (CanPlace(
                                    occupied,
                                    column,
                                    row,
                                    button.ColumnSpan,
                                    button.RowSpan))
                            {
                                found = true;
                                break;
                            }
                        }
                    }
                    if (!found)
                    {
                        RejectGridChange();
                        return;
                    }
                    row--;
                }
                placements[button] = (column, row);
                MarkOccupied(
                    occupied,
                    column,
                    row,
                    button.ColumnSpan,
                    button.RowSpan);
            }
        }
        _layout.Columns = columns;
        _layout.Rows = rows;
        foreach ((VirtualDeckButton button, (int column, int row))
            in placements)
        {
            button.Column = column;
            button.Row = row;
        }
        SyncGridSizeSelectors();
        RefreshButtonSizeChoices();
        UpdateDevicePreview();
        ResetView();
        RenderDeck();
        UpdateInspector();
    }

    private void RejectGridChange()
    {
        SyncGridSizeSelectors();
        System.Media.SystemSounds.Beep.Play();
    }

    private static bool CanPlace(
        bool[,] occupied,
        int column,
        int row,
        int width,
        int height)
    {
        int columns = occupied.GetLength(0);
        int rows = occupied.GetLength(1);
        if (column < 0 || row < 0
            || column + width > columns
            || row + height > rows)
        {
            return false;
        }
        for (int y = row; y < row + height; y++)
        {
            for (int x = column; x < column + width; x++)
            {
                if (occupied[x, y])
                {
                    return false;
                }
            }
        }
        return true;
    }

    private static void MarkOccupied(
        bool[,] occupied,
        int column,
        int row,
        int width,
        int height)
    {
        for (int y = row; y < row + height; y++)
        {
            for (int x = column; x < column + width; x++)
            {
                occupied[x, y] = true;
            }
        }
    }

    private void DeviceOrientationComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_updatingInspector
            || DeviceOrientationComboBox.SelectedItem is not ComboBoxItem
                { Tag: string target })
        {
            return;
        }
        target = target.Equals("portrait", StringComparison.OrdinalIgnoreCase)
            ? "portrait"
            : "landscape";
        if (target.Equals(
                _layout.Orientation,
                StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        int columns = _layout.Columns;
        int rows = _layout.Rows;
        foreach (VirtualDeckButton button in _layout.Profiles
            .SelectMany(profile => profile.Pages)
            .SelectMany(page => page.Buttons))
        {
            int previousColumn = button.Column;
            int previousRow = button.Row;
            if (target == "portrait")
            {
                button.Column = rows - previousRow - button.RowSpan;
                button.Row = previousColumn;
            }
            else
            {
                button.Column = previousRow;
                button.Row = columns - previousColumn - button.ColumnSpan;
            }
            (button.ColumnSpan, button.RowSpan) =
                (button.RowSpan, button.ColumnSpan);
        }
        (_layout.Columns, _layout.Rows) = (rows, columns);
        _layout.Orientation = target;
        SyncGridSizeSelectors();
        RefreshButtonSizeChoices();
        UpdateDevicePreview();
        RenderDeck();
        UpdateInspector();
    }

    private void SyncDeckAppearanceControls()
    {
        bool previous = _updatingInspector;
        _updatingInspector = true;
        try
        {
            DeckKeyScaleSlider.Value = Math.Round(_layout.KeyScale * 100);
            DeckOpacitySlider.Value = Math.Round(_layout.PanelOpacity * 100);
            DeckFrameColorTextBox.Text = _layout.FrameColor;
            HideEmptyKeysCheckBox.IsChecked = _layout.HideEmptyKeys;
            SelectTag(LcdStyleComboBox, _layout.LcdStyle);
            DeckKeyScaleValueText.Text = $"{DeckKeyScaleSlider.Value:F0}%";
            DeckOpacityValueText.Text = $"{DeckOpacitySlider.Value:F0}%";
        }
        finally
        {
            _updatingInspector = previous;
        }
    }

    private void DeckAppearance_Changed(
        object sender,
        RoutedPropertyChangedEventArgs<double> eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_updatingInspector
            || DeckKeyScaleValueText == null
            || DeckOpacityValueText == null)
        {
            return;
        }
        _layout.KeyScale = Math.Clamp(
            DeckKeyScaleSlider.Value / 100,
            VirtualDeckStyle.MinimumKeyScale,
            1);
        double opacity = Math.Clamp(
            DeckOpacitySlider.Value / 100,
            0.3,
            1);
        bool opacityChanged = _layout.PanelOpacity != opacity;
        _layout.PanelOpacity = opacity;
        DeckKeyScaleValueText.Text = $"{DeckKeyScaleSlider.Value:F0}%";
        DeckOpacityValueText.Text = $"{DeckOpacitySlider.Value:F0}%";
        // Key Size only changes the summoned desktop deck. Editing it must
        // not move the editing canvas, phone preview, or appearance preview.
        if (opacityChanged) RenderDeck();
    }

    private void DeckFrameColorTextBox_TextChanged(
        object sender,
        TextChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_updatingInspector || DeckFrameColorTextBox == null)
        {
            return;
        }
        string value = DeckFrameColorTextBox.Text.Trim();
        if (value.Length != 7
            || value[0] != '#'
            || !int.TryParse(
                value[1..],
                System.Globalization.NumberStyles.HexNumber,
                null,
                out _))
        {
            return;
        }
        _layout.FrameColor = value.ToUpperInvariant();
        UpdateDevicePreview();
        // The panel behind the keys is drawn by RenderDeck, which is the only
        // thing that reads FrameColor. Refreshing the device around it left
        // the colour stored and never shown.
        RenderDeck();
    }

    private void HideEmptyKeysCheckBox_Changed(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_updatingInspector || HideEmptyKeysCheckBox == null)
        {
            return;
        }
        _layout.HideEmptyKeys = HideEmptyKeysCheckBox.IsChecked == true;
        RenderDeck();
    }

    private void LcdStyleComboBox_SelectionChanged(object sender, SelectionChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_updatingInspector || LcdStyleComboBox == null) return;
        _layout.LcdStyle = SelectedTag(LcdStyleComboBox, "glass");
        RenderDeck();
    }

    private void ChooseDeckFrameColor_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        Color current = ParseColor(_layout.FrameColor);
        using var dialog = new System.Windows.Forms.ColorDialog
        {
            FullOpen = true,
            Color = System.Drawing.Color.FromArgb(
                current.R,
                current.G,
                current.B),
        };
        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK)
        {
            return;
        }
        DeckFrameColorTextBox.Text =
            $"#{dialog.Color.R:X2}{dialog.Color.G:X2}{dialog.Color.B:X2}";
    }

    /// <summary>
    /// Points the grid selectors at the current layout without letting their
    /// change handlers re-enter and resize it again.
    /// </summary>
    private void SyncGridSizeSelectors()
    {
        bool previous = _updatingInspector, previousGrid = _updatingGridSize;
        _updatingInspector = true;
        try
        {
            _updatingGridSize = true;
            ShowGridDimensions();
            _updatingGridSize = false;
            SelectTag(
                DeviceOrientationComboBox,
                _layout.Orientation);
        }
        finally
        {
            _updatingInspector = previous;
            _updatingGridSize = previousGrid;
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        DialogResult = false;
    }
}

internal sealed record LibraryActionDefinition(
    string Id,
    string Name,
    string Icon,
    string Group,
    string Color = "#FFD7E2EA",
    int Columns = 1,
    int Rows = 1,
    ImageSource? PreviewImage = null,
    bool? Online = null)
{
    // System.Windows.Media.Color: inside this record, Color is the string above.
    private static readonly Brush Live = Frozen(System.Windows.Media.Color.FromRgb(0x4C, 0xC3, 0x8A));
    private static readonly Brush Quiet = Frozen(System.Windows.Media.Color.FromRgb(0x85, 0x85, 0x8B));

    /// <summary>A device's dot: shown only for devices, green while it answers.</summary>
    public Visibility PresenceVisibility => Online == null ? Visibility.Collapsed : Visibility.Visible;
    public Brush PresenceBrush => Online == true ? Live : Quiet;

    private static Brush Frozen(System.Windows.Media.Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    /// <summary>
    /// Library tiles and deck keys share the same glyph mapping.
    /// </summary>
    public string TileGlyph => VirtualDeckGlyphs.For(Icon);
    public Visibility ImageVisibility => PreviewImage == null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility GlyphVisibility => PreviewImage == null ? Visibility.Visible : Visibility.Collapsed;
    public string TileName => Group == "spotify" && Name.StartsWith("Spotify ", StringComparison.OrdinalIgnoreCase)
        ? Name[8..] : Name;
}

/// <summary>One tile in the sound library.</summary>
public sealed record SoundTile(
    string Payload,
    string Name,
    string Meta,
    ImageSource? Image,
    string Glyph,
    Brush Fill,
    Brush Accent,
    Visibility ImageVisibility,
    Visibility GlyphVisibility);

/// <summary>One entry in a sound or device picker.</summary>
public sealed record SoundChoice(string Id, string Name);
