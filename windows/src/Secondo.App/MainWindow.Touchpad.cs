namespace Secondo.App;

/// <summary>
/// Touchpad accessory mode: its settings panel, card, and host session.
/// </summary>
public partial class MainWindow
{
    private void TouchpadCardButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_busy || !_touchpadPreference.Added)
        {
            return;
        }
        OpenTouchpadSettingsPanel();
    }

    private void OpenTouchpadSettingsPanel()
    {
        _settingsDisplayDeviceName = null;
        _settingsMediaPanelId = null;
        _settingsMode = SettingsPanelMode.Touchpad;
        SettingsPanelTitle.Text = LocalizationManager.Text(
            "觸控板設定",
            "Touchpad settings");
        DisplaySettingsContent.Visibility = Visibility.Collapsed;
        TouchpadSettingsContent.Visibility = Visibility.Visible;
        ShowStreamStatusIn(TouchpadConnectionRows);
        MediaPanelSettingsContent.Visibility = Visibility.Collapsed;
        VirtualDeckSettingsContent.Visibility = Visibility.Collapsed;
        SettingsPanel.Visibility = Visibility.Visible;
        RemoveDisplayMenuItem.Header = LocalizationManager.Text(
            "移除觸控板",
            "Remove touchpad");
        PopulateTouchpadSettingsPanelCore(restoreSavedSelection: true);
        RenderDisplayTopology();
        UpdateTouchpadCard();
        UpdateMediaPanelCards();
        UpdateVirtualDeckCard();
    }

    private void PopulateTouchpadSettingsPanel()
        => PopulateTouchpadSettingsPanelCore(restoreSavedSelection: false);

    private void PopulateTouchpadSettingsPanelCore(bool restoreSavedSelection)
    {
        _updatingSettings = true;
        try
        {
            AdbDeviceInfo[] devices = BuildTouchpadDeviceChoices(
                initializeTransport: restoreSavedSelection);
            TouchpadDeviceComboBox.ItemsSource = devices;
            TouchpadDeviceComboBox.SelectedValue =
                _touchpadPreference.DeviceSerial;
            if (TouchpadDeviceComboBox.SelectedItem == null
                && devices.Length > 0)
            {
                TouchpadDeviceComboBox.SelectedItem =
                    devices.FirstOrDefault(device => device.IsSelectable)
                    ?? devices[0];
            }
            PointerSpeedSlider.Value = _touchpadPreference.PointerSpeed;
            NaturalScrollCheckBox.IsChecked =
                _touchpadPreference.NaturalScrolling;
            TapToClickCheckBox.IsChecked = _touchpadPreference.TapToClick;
            TapDragCheckBox.IsChecked = _touchpadPreference.TapDrag;
            ThreeFingerDragCheckBox.IsChecked =
                _touchpadPreference.ThreeFingerDrag;
            HapticsCheckBox.IsChecked = _touchpadPreference.Haptics;
            GesturesCheckBox.IsChecked =
                _touchpadPreference.MultiFingerGestures;
            UpdatePointerSpeedText();

            StreamProcessState? active =
                GetActiveStream(TouchpadSessionKey);
            if (active == null)
            {
                SetStreamStatus(
                    StreamStatusKind.Idle,
                    LocalizationManager.Text("尚未連線", "Not connected"));
            }
            else
            {
                SetStreamStatus(
                    active.IsReady
                        ? StreamStatusKind.Live
                        : StreamStatusKind.Busy,
                    active.IsReady
                        ? LocalizationManager.Text("已就緒", "Ready")
                        : LocalizationManager.Text("連線中", "Connecting"),
                    active.DeviceDisplayName);
            }
        }
        finally
        {
            _updatingSettings = false;
        }
        UpdateActionStates();
    }

    private TouchpadPreference ReadTouchpadSettingsPanel()
    {
        return _touchpadPreference with
        {
            Added = true,
            DeviceSerial =
                (TouchpadDeviceComboBox.SelectedItem
                    as AdbDeviceInfo)?.Serial
                ?? string.Empty,
            PointerSpeed = PointerSpeedSlider.Value,
            NaturalScrolling = NaturalScrollCheckBox.IsChecked == true,
            TapToClick = TapToClickCheckBox.IsChecked == true,
            TapDrag = TapDragCheckBox.IsChecked == true,
            ThreeFingerDrag = ThreeFingerDragCheckBox.IsChecked == true,
            Haptics = HapticsCheckBox.IsChecked == true,
            MultiFingerGestures = GesturesCheckBox.IsChecked == true,
        };
    }

    private void PointerSpeedSlider_ValueChanged(
        object sender,
        RoutedPropertyChangedEventArgs<double> eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        UpdatePointerSpeedText();
    }

    private void UpdatePointerSpeedText()
    {
        if (PointerSpeedText == null)
        {
            return;
        }
        PointerSpeedText.Text = PointerSpeedSlider.Value.ToString(
            "0.00",
            CultureInfo.InvariantCulture);
    }

    private async Task ApplyTouchpadSettingsAsync(bool restartSession)
    {
        _touchpadPreference = ReadTouchpadSettingsPanel();
        _touchpadSettingsStore.Save(_touchpadPreference);
        if (!restartSession)
        {
            return;
        }
        await StopStreamingAsync(TouchpadSessionKey);
        await StartTouchpadAsync(_touchpadPreference);
    }

    // Only opening the panel follows the saved phone; a refresh or a click
    // keeps the transport, or USB/Wi-Fi snaps straight back to it.
    private AdbDeviceInfo[] BuildTouchpadDeviceChoices(bool initializeTransport = false)
    {
        AdbDeviceInfo[] listed = BuildDeviceChoices(TouchpadSessionKey,
            _touchpadPreference.DeviceSerial, ref _touchpadTransport,
            initializeTransport);
        UpdateTransportButtons(TouchpadUsbTransportButton, TouchpadNetworkTransportButton,
            _touchpadTransport, _adbDevices);
        return listed;
    }

    /// <summary>
    /// Switches the touchpad between a USB phone and one on Wi-Fi, the way
    /// the display section does.
    /// </summary>
    private void TouchpadTransportButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = eventArgs;
        DeviceTransport transport = ReferenceEquals(sender, TouchpadNetworkTransportButton)
            ? DeviceTransport.Network
            : DeviceTransport.Usb;
        if (_touchpadTransport == transport) return;
        _touchpadTransport = transport;
        ShowDeviceChoices(TouchpadDeviceComboBox, BuildTouchpadDeviceChoices());
    }


    private async Task StartTouchpadAsync(
        TouchpadPreference preference)
    {
        if (HasActiveStream(TouchpadSessionKey))
        {
            return;
        }
        if (string.IsNullOrWhiteSpace(preference.DeviceSerial))
        {
            throw new InvalidOperationException(
                LocalizationManager.Text(
                    "請先選擇 Android 裝置。",
                    "Select an Android device first."));
        }

        AdbDeviceInfo? selectedDevice = _adbDevices.FirstOrDefault(
            device => device.Serial.Equals(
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
            throw new InvalidOperationException(
                LocalizationManager.Text(
                    "選擇的 Android 裝置已中斷連線。",
                    "The selected Android device is no longer connected."));
        }

        EnsureDeviceAssignmentAvailable(
            TouchpadSessionKey,
            selectedDevice.Serial);
        string selectedDeviceKey =
            GetDeviceAssignmentKey(selectedDevice);
        PairingCredential pairing = await EnsureAndroidReadyAsync(
            selectedDevice,
            1600,
            1000);
        selectedDeviceKey = CreatePhysicalDeviceKey(
            pairing.DeviceId);
        EnsureDeviceAssignmentKeyAvailable(
            TouchpadSessionKey,
            selectedDeviceKey);

        int adbPort = selectedDevice.IsUsb
            ? AllocateAdbPort()
            : 0;
        ProcessStartInfo startInfo = CreateHostStartInfo(out string sessionId);
        AddArguments(
            startInfo,
            "touchpad",
            "--host-id",
            pairing.HostId,
            "--pairing-token",
            pairing.PairingToken,
            "--pointer-speed",
                preference.PointerSpeed.ToString(
                    "0.###",
                    CultureInfo.InvariantCulture));
        if (!preference.NaturalScrolling)
        {
            startInfo.ArgumentList.Add("--no-natural-scroll");
        }
        if (!preference.TapToClick)
        {
            startInfo.ArgumentList.Add("--no-tap-to-click");
        }
        if (!preference.TapDrag)
        {
            startInfo.ArgumentList.Add("--no-tap-drag");
        }
        if (preference.ThreeFingerDrag)
        {
            startInfo.ArgumentList.Add("--three-finger-drag");
        }
        if (!preference.Haptics)
        {
            startInfo.ArgumentList.Add("--no-haptics");
        }
        if (!preference.MultiFingerGestures)
        {
            startInfo.ArgumentList.Add(
                "--no-multifinger-gestures");
        }
        AddTransportArguments(
            startInfo,
            selectedDevice,
            selectedDevice.Serial,
            adbPort);

        _ = StartHostSession(
            startInfo,
            TouchpadSessionKey,
            selectedDevice,
            selectedDevice.Serial,
            selectedDeviceKey,
            adbPort,
            sessionId,
            "TouchpadStarted",
            "A touchpad session was started.");
        RememberSession(TouchpadSessionKey, () => StartTouchpadAsync(preference));
        UpdateTouchpadCard();
        UpdateActionStates();
    }

    private void UpdateTouchpadCard()
    {
        if (TouchpadCardButton == null)
        {
            return;
        }
        TouchpadCardButton.Visibility = _touchpadPreference.Added
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (!_touchpadPreference.Added)
        {
            return;
        }

        bool selected = _settingsMode == SettingsPanelMode.Touchpad;
        TouchpadCardButton.Background = selected
            ? SelectedDisplayBrush
            : SecondoDisplayBrush;
        TouchpadCardButton.BorderBrush = selected
            ? AccentBorderBrush
            : SecondoBorderBrush;

        StreamProcessState? active =
            GetActiveStream(TouchpadSessionKey);
        if (active == null)
        {
            ShowCardStatus(TouchpadCardButton, null);
            TouchpadCardButton.ToolTip = LocalizationManager.Text(
                "觸控板 · 尚未連線",
                "Touchpad · Not connected");
            return;
        }

        SolidColorBrush statusBrush = active.IsReady
            ? ConnectedBrush
            : WaitingBrush;
        ShowCardStatus(TouchpadCardButton, statusBrush);
        TouchpadCardButton.ToolTip = active.IsReady
            ? LocalizationManager.Text(
                $"{active.DeviceDisplayName} · 已就緒",
                $"{active.DeviceDisplayName} · Ready")
            : LocalizationManager.Text(
                $"{active.DeviceDisplayName} · 連線中",
                $"{active.DeviceDisplayName} · Connecting");
    }
}
