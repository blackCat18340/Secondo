namespace ScreenBridge.App;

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
        MediaPanelSettingsContent.Visibility = Visibility.Collapsed;
        VirtualDeckSettingsContent.Visibility = Visibility.Collapsed;
        SettingsPanel.Visibility = Visibility.Visible;
        RemoveDisplayMenuItem.Header = LocalizationManager.Text(
            "移除觸控板",
            "Remove touchpad");
        PopulateTouchpadSettingsPanel();
        RenderDisplayTopology();
        UpdateTouchpadCard();
        UpdateVirtualDeckCard();
    }

    private void PopulateTouchpadSettingsPanel()
    {
        _updatingSettings = true;
        try
        {
            IReadOnlyList<AndroidDeviceChoice> devices =
                BuildTouchpadDeviceChoices();
            TouchpadDeviceComboBox.ItemsSource = devices;
            TouchpadDeviceComboBox.SelectedValue =
                _touchpadPreference.DeviceSerial;
            if (TouchpadDeviceComboBox.SelectedItem == null
                && devices.Count > 0)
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
                    as AndroidDeviceChoice)?.Serial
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

    private async Task RunTouchpadActionAsync(Func<Task> action)
    {
        _busy = true;
        UpdateActionStates();
        try
        {
            await action();
        }
        catch (PairingCancelledException)
        {
            SetStreamStatus(
                StreamStatusKind.Error,
                LocalizationManager.Text("配對已取消", "Pairing cancelled"));
        }
        catch (Exception error)
        {
            SetStreamStatus(
                StreamStatusKind.Error,
                error.Message);
        }
        finally
        {
            _busy = false;
            UpdateTouchpadCard();
            if (_settingsMode == SettingsPanelMode.Touchpad)
            {
                PopulateTouchpadSettingsPanel();
            }
            UpdateActionStates();
        }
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

    private IReadOnlyList<AndroidDeviceChoice>
        BuildTouchpadDeviceChoices()
    {
        StreamProcessState? active =
            GetActiveStream(TouchpadSessionKey);
        return _adbDevices
            .Select(device =>
            {
                string deviceKey = GetDeviceAssignmentKey(device);
                bool isCurrentSession = active != null
                    && active.DeviceAssignmentKey.Equals(
                        deviceKey,
                        StringComparison.OrdinalIgnoreCase);
                bool usedByAnotherLocalSession =
                    _streamProcesses.Values.Any(state =>
                        state.IsRunning
                        && !state.DisplayDeviceName.Equals(
                            TouchpadSessionKey,
                            StringComparison.OrdinalIgnoreCase)
                        && state.DeviceAssignmentKey.Equals(
                            deviceKey,
                            StringComparison.OrdinalIgnoreCase));
                bool streamingElsewhere =
                    device.IsStreaming && !isCurrentSession;
                bool selectable =
                    isCurrentSession
                    || (device.IsSelectable
                        && !usedByAnotherLocalSession
                        && !streamingElsewhere);
                string streamingSuffix =
                    device.IsStreaming
                        ? LocalizationManager.Text(
                            "（串流中）",
                            " (Streaming)")
                        : string.Empty;
                return new AndroidDeviceChoice(
                    device.Serial,
                    device.DisplayName + streamingSuffix,
                    device.IsStreaming,
                    selectable);
            })
            .OrderByDescending(device =>
                device.Serial.Equals(
                    _touchpadPreference.DeviceSerial,
                    StringComparison.OrdinalIgnoreCase))
            .ThenBy(device => device.DisplayName)
            .ToArray();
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
            : ScreenBridgeDisplayBrush;
        TouchpadCardButton.BorderBrush = selected
            ? AccentBorderBrush
            : ScreenBridgeBorderBrush;

        StreamProcessState? active =
            GetActiveStream(TouchpadSessionKey);
        if (active == null)
        {
            TouchpadCardButton.Effect = null;
            TouchpadCardButton.ToolTip = LocalizationManager.Text(
                "觸控板 · 尚未連線",
                "Touchpad · Not connected");
            return;
        }

        SolidColorBrush statusBrush = active.IsReady
            ? ConnectedBrush
            : WaitingBrush;
        TouchpadCardButton.Effect = CreateStatusGlow(statusBrush.Color);
        if (!selected)
        {
            TouchpadCardButton.BorderBrush = statusBrush;
        }
        TouchpadCardButton.ToolTip = active.IsReady
            ? LocalizationManager.Text(
                $"{active.DeviceDisplayName} · 已就緒",
                $"{active.DeviceDisplayName} · Ready")
            : LocalizationManager.Text(
                $"{active.DeviceDisplayName} · 連線中",
                $"{active.DeviceDisplayName} · Connecting");
    }
}
