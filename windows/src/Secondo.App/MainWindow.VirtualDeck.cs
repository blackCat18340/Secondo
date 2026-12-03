namespace Secondo.App;

public partial class MainWindow
{
    // The desktop Deck has no keyboard shortcut. A system-wide chord is
    // pressed by accident far more often than on purpose, and the button on
    // the Deck card opens the same window.
    private VirtualDeckOverlayWindow? _virtualDeckOverlay;

    private void OpenVirtualDeckOverlayButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        _virtualDeckPreference = ReadVirtualDeckSettingsPanel();
        _virtualDeckSettingsStore.Save(_virtualDeckPreference);
        ShutdownVirtualDeckOverlay();
        ShowVirtualDeckOverlay();
    }

    private void ShowVirtualDeckOverlay()
    {
        _virtualDeckOverlay ??= new VirtualDeckOverlayWindow(
            _virtualDeckPreference.Layout);
        _virtualDeckOverlay.ToggleDesktop();
    }

    /// <summary>Closes the desktop deck; the next show builds it afresh.</summary>
    private void ShutdownVirtualDeckOverlay()
    {
        _virtualDeckOverlay?.Shutdown();
        _virtualDeckOverlay = null;
    }

    private void VirtualDeckCardButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_busy || !_virtualDeckPreference.Added)
        {
            return;
        }
        OpenVirtualDeckSettingsPanel();
    }

    private void OpenVirtualDeckSettingsPanel()
    {
        _settingsDisplayDeviceName = null;
        _settingsMediaPanelId = null;
        _settingsMode = SettingsPanelMode.VirtualDeck;
        SettingsPanelTitle.Text = (string)FindResource("VirtualDeck.Settings");
        DisplaySettingsContent.Visibility = Visibility.Collapsed;
        TouchpadSettingsContent.Visibility = Visibility.Collapsed;
        MediaPanelSettingsContent.Visibility = Visibility.Collapsed;
        VirtualDeckSettingsContent.Visibility = Visibility.Visible;
        ShowStreamStatusIn(VirtualDeckConnectionRows);
        SettingsPanel.Visibility = Visibility.Visible;
        RemoveDisplayMenuItem.Header = LocalizationManager.Text(
            "移除虛擬控制台",
            "Remove Virtual Deck");
        PopulateVirtualDeckSettingsPanelCore(restoreSavedSelection: true);
        RenderDisplayTopology();
        UpdateTouchpadCard();
        UpdateMediaPanelCards();
        UpdateVirtualDeckCard();
    }

    private void PopulateVirtualDeckSettingsPanel()
        => PopulateVirtualDeckSettingsPanelCore(restoreSavedSelection: false);

    private void PopulateVirtualDeckSettingsPanelCore(bool restoreSavedSelection)
    {
        _updatingSettings = true;
        try
        {
            string preferredSerial = restoreSavedSelection
                ? _virtualDeckPreference.DeviceSerial
                : (VirtualDeckDeviceComboBox.SelectedItem as AdbDeviceInfo)?.Serial
                    ?? _virtualDeckPreference.DeviceSerial;
            AdbDeviceInfo[] devices = BuildVirtualDeckDeviceChoices(
                preferredSerial, initializeTransport: restoreSavedSelection);
            VirtualDeckDeviceComboBox.ItemsSource = devices;
            VirtualDeckDeviceComboBox.SelectedValue =
                preferredSerial;
            if (VirtualDeckDeviceComboBox.SelectedItem == null
                && devices.Length > 0)
            {
                VirtualDeckDeviceComboBox.SelectedItem =
                    devices.FirstOrDefault(device => device.IsSelectable)
                    ?? devices[0];
            }
            StreamProcessState? active =
                GetActiveStream(VirtualDeckSessionKey);
            SetStreamStatus(
                active == null
                    ? StreamStatusKind.Idle
                    : active.IsReady
                        ? StreamStatusKind.Live
                        : StreamStatusKind.Busy,
                active == null
                    ? LocalizationManager.Text("尚未連線", "Not connected")
                    : active.IsReady
                        ? (string)FindResource("VirtualDeck.Ready")
                        : LocalizationManager.Text("連線中", "Connecting"),
                active?.DeviceDisplayName ?? string.Empty);
        }
        finally
        {
            _updatingSettings = false;
        }
        UpdateActionStates();
    }

    /// <summary>
    /// What the panel holds: which device the deck goes to.
    /// </summary>
    /// <remarks>
    /// There was a name box above it. One deck exists, its profiles and
    /// pages carry the names that are actually shown, and nothing displayed
    /// this one -- it reached an export's suggested file name and a plugin's
    /// context, neither of which is worth a field at the top of the panel.
    /// </remarks>
    private VirtualDeckPreference ReadVirtualDeckSettingsPanel()
    {
        VirtualDeckLayout layout = _virtualDeckPreference.Layout;
        if (layout.Name.Length == 0) layout.Name = "Virtual Deck";
        return _virtualDeckPreference with
        {
            Added = true,
            DeviceSerial =
                (VirtualDeckDeviceComboBox.SelectedItem
                    as AdbDeviceInfo)?.Serial
                ?? string.Empty,
            Name = layout.Name,
            Layout = layout,
        };
    }

    private void EditVirtualDeckButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_busy)
        {
            return;
        }
        _virtualDeckPreference = ReadVirtualDeckSettingsPanel();
        AdbDeviceInfo? previewDevice = _adbDevices.FirstOrDefault(device =>
            device.Serial.Equals(
                _virtualDeckPreference.DeviceSerial,
                StringComparison.OrdinalIgnoreCase));
        var editor = new VirtualDeckEditor(
            _virtualDeckPreference.Layout,
            previewDevice?.DisplayName ?? "Android",
            previewDevice?.NativeWidth ?? 1080,
            previewDevice?.NativeHeight ?? 2400)
        {
            Owner = this,
        };
        // The desktop deck is always on top, so while its own editor is open
        // it sits over the inspector and the buttons underneath it.
        bool deckWasVisible = _virtualDeckOverlay?.IsVisible == true;
        if (deckWasVisible)
        {
            _virtualDeckOverlay!.HideDesktopDeck();
        }
        bool saved = ModalBlur.ShowDialog(editor, RootLayout) == true;
        if (deckWasVisible && !saved)
        {
            _virtualDeckOverlay!.ShowDesktopDeck();
        }
        if (!saved)
        {
            return;
        }
        VirtualDeckLayout layout = editor.Layout;
        layout.Name = _virtualDeckPreference.Name;
        _virtualDeckPreference = _virtualDeckPreference with
        {
            Layout = layout,
        };
        _virtualDeckSettingsStore.Save(_virtualDeckPreference);
        ShutdownVirtualDeckOverlay();
    }

    private async Task ApplyVirtualDeckSettingsAsync(bool restartSession)
    {
        _virtualDeckPreference = ReadVirtualDeckSettingsPanel();
        _virtualDeckSettingsStore.Save(_virtualDeckPreference);
        if (!restartSession)
        {
            return;
        }
        await StopStreamingAsync(VirtualDeckSessionKey);
        await StartVirtualDeckAsync(_virtualDeckPreference);
    }

    private AdbDeviceInfo[] BuildVirtualDeckDeviceChoices(
        string? preferredSerial = null,
        bool initializeTransport = false)
    {
        AdbDeviceInfo[] listed = BuildDeviceChoices(VirtualDeckSessionKey,
            preferredSerial ?? _virtualDeckPreference.DeviceSerial,
            ref _virtualDeckTransport, initializeTransport);
        UpdateTransportButtons(VirtualDeckUsbTransportButton, VirtualDeckNetworkTransportButton,
            _virtualDeckTransport, _adbDevices);
        return listed;
    }

    /// <summary>
    /// Switches the deck between a USB phone and one on Wi-Fi, the way the
    /// display section does.
    /// </summary>
    private void VirtualDeckTransportButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = eventArgs;
        DeviceTransport transport = ReferenceEquals(sender, VirtualDeckNetworkTransportButton)
            ? DeviceTransport.Network
            : DeviceTransport.Usb;
        if (_virtualDeckTransport == transport) return;
        _virtualDeckTransport = transport;
        ShowDeviceChoices(VirtualDeckDeviceComboBox, BuildVirtualDeckDeviceChoices());
    }


    private async Task StartVirtualDeckAsync(
        VirtualDeckPreference preference)
    {
        if (HasActiveStream(VirtualDeckSessionKey))
        {
            return;
        }
        if (string.IsNullOrWhiteSpace(preference.DeviceSerial))
        {
            throw new InvalidOperationException(LocalizationManager.Text(
                "請先選擇 Android 裝置。",
                "Select an Android device first."));
        }
        AdbDeviceInfo? selectedDevice = _adbDevices.FirstOrDefault(device =>
            device.Serial.Equals(
                preference.DeviceSerial,
                StringComparison.OrdinalIgnoreCase));
        if (selectedDevice == null)
        {
            await RefreshConnectedDevicesAsync();
            selectedDevice = _adbDevices.FirstOrDefault(device =>
                device.Serial.Equals(
                    preference.DeviceSerial,
                    StringComparison.OrdinalIgnoreCase));
        }
        if (selectedDevice == null)
        {
            throw new InvalidOperationException(LocalizationManager.Text(
                "選擇的 Android 裝置已中斷連線。",
                "The selected Android device is no longer connected."));
        }

        EnsureDeviceAssignmentAvailable(
            VirtualDeckSessionKey,
            selectedDevice.Serial);
        string selectedDeviceKey = GetDeviceAssignmentKey(selectedDevice);
        PairingCredential pairing = await EnsureAndroidReadyAsync(
            selectedDevice,
            1920,
            1080,
            requireVirtualDeck: true);
        selectedDeviceKey = CreatePhysicalDeviceKey(pairing.DeviceId);
        EnsureDeviceAssignmentKeyAvailable(
            VirtualDeckSessionKey,
            selectedDeviceKey);

        int adbPort = selectedDevice.IsUsb ? AllocateAdbPort() : 0;
        ProcessStartInfo startInfo = CreateHostStartInfo(out string sessionId);
        AddArguments(
            startInfo,
            "deck",
            "--host-id",
            pairing.HostId,
            "--pairing-token",
            pairing.PairingToken,
            "--deck-layout",
            WriteVirtualDeckLayoutFile(sessionId, preference.Layout),
            "--deck-name",
            preference.Name);
        AddTransportArguments(
            startInfo,
            selectedDevice,
            selectedDevice.Serial,
            adbPort);

        _ = StartHostSession(
            startInfo,
            VirtualDeckSessionKey,
            selectedDevice,
            selectedDevice.Serial,
            selectedDeviceKey,
            adbPort,
            sessionId,
            "VirtualDeckStarted",
            $"Virtual Deck '{preference.Name}' was started.");
        RememberSession(VirtualDeckSessionKey, () => StartVirtualDeckAsync(preference));
        SetStreamStatus(
            StreamStatusKind.Busy,
            LocalizationManager.Text("連線中", "Connecting"),
            selectedDevice.DisplayName);
        UpdateVirtualDeckCard();
        UpdateActionStates();
    }

    private static string WriteVirtualDeckLayoutFile(
        string sessionId,
        VirtualDeckLayout layout)
    {
        string directory = Path.Combine(Path.GetTempPath(), "Secondo");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, $"deck-{sessionId}.json");
        layout.DisplayLanguage = LocalizationManager.CurrentLanguage;
        JsonStore.Write(path, layout);
        return path;
    }

    private void UpdateVirtualDeckCard()
    {
        if (VirtualDeckCardButton == null)
        {
            return;
        }
        VirtualDeckCardButton.Visibility = _virtualDeckPreference.Added
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (!_virtualDeckPreference.Added)
        {
            return;
        }
        bool selected = _settingsMode == SettingsPanelMode.VirtualDeck;
        VirtualDeckCardButton.Background = selected
            ? SelectedDisplayBrush
            : SecondoDisplayBrush;
        VirtualDeckCardButton.BorderBrush = selected
            ? AccentBorderBrush
            : SecondoBorderBrush;
        StreamProcessState? active = GetActiveStream(VirtualDeckSessionKey);
        if (active == null)
        {
            ShowCardStatus(VirtualDeckCardButton, null);
            VirtualDeckCardButton.ToolTip = LocalizationManager.Text(
                "虛擬控制台 · 尚未連線",
                "Virtual Deck · Not connected");
            return;
        }
        SolidColorBrush status = active.IsReady
            ? ConnectedBrush
            : WaitingBrush;
        ShowCardStatus(VirtualDeckCardButton, status);
        // Every other mode card localises this; the Virtual Deck was left
        // reading English whatever the app was set to.
        VirtualDeckCardButton.ToolTip = active.IsReady
            ? LocalizationManager.Text(
                $"{active.DeviceDisplayName} · 已就緒",
                $"{active.DeviceDisplayName} · Ready")
            : LocalizationManager.Text(
                $"{active.DeviceDisplayName} · 連線中",
                $"{active.DeviceDisplayName} · Connecting");
    }

}
