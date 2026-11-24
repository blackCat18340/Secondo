namespace ScreenBridge.App;

/// <summary>
/// Starting and stopping a display stream, including getting the Android device ready over USB or Wi-Fi.
/// </summary>
public partial class MainWindow
{
    private Task RunTouchpadActionAsync(Func<Task> action) => RunModeActionAsync(
        action, SettingsPanelMode.Touchpad, UpdateTouchpadCard, PopulateTouchpadSettingsPanel);

    private Task RunMediaPanelActionAsync(Func<Task> action) => RunModeActionAsync(
        action, SettingsPanelMode.MediaPanel, UpdateMediaPanelCards, PopulateMediaPanelSettingsPanel);

    private Task RunVirtualDeckActionAsync(Func<Task> action) => RunModeActionAsync(
        action, SettingsPanelMode.VirtualDeck, UpdateVirtualDeckCard, PopulateVirtualDeckSettingsPanel);

    /// <summary>
    /// Runs a touchpad, media panel or Virtual Deck action with the window
    /// busy, puts a failure in the status line, and redraws that mode's card
    /// and, while it is open, its settings panel.
    /// </summary>
    private async Task RunModeActionAsync(
        Func<Task> action,
        SettingsPanelMode mode,
        Action updateCard,
        Action populatePanel)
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
        catch (AndroidUpdatePendingException)
        {
            SetStreamStatus(
                StreamStatusKind.Busy,
                LocalizationManager.Text(
                    "等待 Android App 更新",
                    "Waiting for the Android app update"));
        }
        catch (Exception error)
        {
            SetStreamStatus(StreamStatusKind.Error, error.Message);
        }
        finally
        {
            _busy = false;
            updateCard();
            if (_settingsMode == mode)
            {
                populatePanel();
            }
            UpdateActionStates();
        }
    }

    private async void StreamButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_busy)
        {
            return;
        }
        if (_settingsMode == SettingsPanelMode.Touchpad)
        {
            await RunTouchpadActionAsync(async () =>
            {
                if (HasActiveStream(TouchpadSessionKey))
                {
                    await StopStreamingAsync(TouchpadSessionKey);
                    return;
                }
                _touchpadPreference = ReadTouchpadSettingsPanel();
                _touchpadSettingsStore.Save(_touchpadPreference);
                await StartTouchpadAsync(_touchpadPreference);
            });
            return;
        }
        if (_settingsMode == SettingsPanelMode.MediaPanel)
        {
            await RunMediaPanelActionAsync(async () =>
            {
                MediaPanelPreference preference =
                    ReadMediaPanelSettingsPanel();
                string sessionKey = MediaPanelSessionKey(preference.Id);
                if (HasActiveStream(sessionKey))
                {
                    _mediaPanelsStoppedByUser.Add(preference.Id);
                    await StopStreamingAsync(sessionKey);
                    return;
                }
                _mediaPanelsStoppedByUser.Remove(preference.Id);
                _mediaPanelAutoStartFailures.Remove(preference.Id);
                _nextMediaPanelAutoStartUtc.Remove(preference.Id);
                ReplaceMediaPanel(preference);
                _mediaPanelSettingsStore.SaveAll(_mediaPanelPreferences);
                await StartMediaPanelAsync(preference);
            });
            return;
        }
        if (_settingsMode == SettingsPanelMode.VirtualDeck)
        {
            await RunVirtualDeckActionAsync(async () =>
            {
                if (HasActiveStream(VirtualDeckSessionKey))
                {
                    await StopStreamingAsync(VirtualDeckSessionKey);
                    return;
                }
                _virtualDeckPreference = ReadVirtualDeckSettingsPanel();
                _virtualDeckSettingsStore.Save(_virtualDeckPreference);
                await StartVirtualDeckAsync(_virtualDeckPreference);
            });
            return;
        }
        if (_settingsDisplayDeviceName == null)
        {
            return;
        }
        if (HasActiveStream(_settingsDisplayDeviceName))
        {
            await StopStreamingAsync(_settingsDisplayDeviceName);
            return;
        }

        DisplayPreference? preference = ReadSettingsPanel();
        if (preference == null)
        {
            return;
        }
        await ApplyDisplaySettingsAsync(
            _settingsDisplayDeviceName,
            preference,
            startStreamWhenStopped: true);
    }

    private async Task StartStreamingAsync(
        string displayDeviceName,
        DisplayPreference preference)
    {
        int? knownMonitorIndex =
            _ownedMonitorIndices.TryGetValue(
                displayDeviceName,
                out int existingMonitorIndex)
                ? existingMonitorIndex
                : null;
        IReadOnlyList<DisplayInfo> displays =
            _layout.GetActiveDisplays();
        RebindOwnedDisplays(displays);
        if (knownMonitorIndex == null
            && _ownedMonitorIndices.TryGetValue(
                displayDeviceName,
                out int reboundMonitorIndex))
        {
            knownMonitorIndex = reboundMonitorIndex;
        }
        DisplayInfo display = knownMonitorIndex is int ownedIndex
            ? FindOwnedDisplay(displays, ownedIndex)
                ?? throw new InvalidOperationException(
                    "Windows 找不到 ScreenBridge 延伸螢幕。")
            : throw new InvalidOperationException(
                "無法識別這個 ScreenBridge 顯示器的驅動插槽。");
        if (!display.IsScreenBridge)
        {
            throw new InvalidOperationException(
                "選取的顯示器不是 ScreenBridge 虛擬螢幕。");
        }
        displayDeviceName = display.DeviceName;
        if (string.IsNullOrWhiteSpace(display.MonitorDevicePath))
        {
            throw new InvalidOperationException(
                "找不到 ScreenBridge 對應的顯示器介面。");
        }

        if (HasActiveStream(displayDeviceName))
        {
            throw new InvalidOperationException(
                "這個螢幕已有串流程序。請先停止後再重新連線。");
        }
        if (string.IsNullOrWhiteSpace(preference.DeviceSerial))
        {
            throw new InvalidOperationException(
                "找不到可用的 Android 裝置。"
                + "請接上 USB，或讓已開啟 ScreenBridge 的裝置"
                + "連到相同區域網路。");
        }
        EnsureDeviceAssignmentAvailable(
            displayDeviceName,
            preference.DeviceSerial);
        if (!_adbDevices.Any(device => device.Serial.Equals(
                preference.DeviceSerial,
                StringComparison.OrdinalIgnoreCase)))
        {
            await RefreshConnectedDevicesAsync();
            if (!_adbDevices.Any(device => device.Serial.Equals(
                    preference.DeviceSerial,
                    StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException(
                    "選取的 Android 裝置已中斷連線。");
            }
        }

        AdbDeviceInfo selectedDevice = _adbDevices.First(device =>
            device.Serial.Equals(
                preference.DeviceSerial,
                StringComparison.OrdinalIgnoreCase));
        string selectedDeviceKey =
            GetDeviceAssignmentKey(selectedDevice);
        StreamProcessState? deviceInUse = _streamProcesses.Values
            .FirstOrDefault(state =>
                state.IsRunning
                && state.DeviceAssignmentKey.Equals(
                    selectedDeviceKey,
                    StringComparison.OrdinalIgnoreCase));
        if (deviceInUse != null)
        {
            throw new InvalidOperationException(
                $"Android 裝置「{selectedDevice.Model}」目前已由 "
                + $"{deviceInUse.DisplayDeviceName} 使用。"
                + "每支手機或平板同時只能接收一個螢幕。");
        }
        PairingCredential pairing = await EnsureAndroidReadyAsync(
            selectedDevice,
            preference.Width,
            preference.Height);
        selectedDeviceKey = CreatePhysicalDeviceKey(pairing.DeviceId);
        EnsureDeviceAssignmentKeyAvailable(
            displayDeviceName,
            selectedDeviceKey);
        deviceInUse = _streamProcesses.Values.FirstOrDefault(state =>
            state.IsRunning
            && state.DeviceAssignmentKey.Equals(
                selectedDeviceKey,
                StringComparison.OrdinalIgnoreCase));
        if (deviceInUse != null)
        {
            throw new InvalidOperationException(
                $"Android 裝置「{selectedDevice.Model}」目前已由 "
                + $"{deviceInUse.DisplayDeviceName} 使用。"
                + "每支手機或平板同時只能接收一個螢幕。");
        }

        string capture = ToolLocator.FindCapture();
        int adbPort = selectedDevice.IsUsb
            ? AllocateAdbPort()
            : 0;
        ProcessStartInfo startInfo = CreateHostStartInfo(out string sessionId);
        AddArguments(
            startInfo,
            "stream",
            "--monitor-path",
            display.MonitorDevicePath,
            "--width",
            preference.Width.ToString(),
            "--height",
            preference.Height.ToString(),
            "--fps",
            preference.Fps.ToString(),
            "--bitrate",
            preference.BitrateMbps.ToString(),
            "--codec",
            NormalizeCodec(preference.Codec),
            "--host-id",
            pairing.HostId,
            "--pairing-token",
            pairing.PairingToken,
            "--capture",
            capture);
        AddTransportArguments(
            startInfo,
            selectedDevice,
            preference.DeviceSerial,
            adbPort);
        if (preference.TouchEnabled)
        {
            startInfo.ArgumentList.Add("--touch");
        }

        _ = StartHostSession(
            startInfo,
            display.DeviceName,
            selectedDevice,
            preference.DeviceSerial,
            selectedDeviceKey,
            adbPort,
            sessionId,
            "StreamStarted",
            $"Streaming started at {preference.Width}x{preference.Height} "
                + $"@ {preference.Fps} FPS using "
                + $"{NormalizeCodec(preference.Codec).ToUpperInvariant()} "
                + $"at {preference.BitrateMbps} Mbps.");
        RememberSession(
            display.DeviceName,
            () => StartStreamingAsync(display.DeviceName, preference));
        StreamButton.Content = LocalizationManager.Text(
            "停止串流",
            "Stop streaming");
        SetStreamStatus(
            StreamStatusKind.Busy,
            LocalizationManager.Text(
                "正在連線 Android 裝置…",
                "Connecting to the Android device…"));
        RenderDisplayTopology();
        UpdateActionStates();
    }

    private async Task<PairingCredential> EnsureAndroidReadyAsync(
        AdbDeviceInfo device,
        int streamWidth,
        int streamHeight,
        bool requireVirtualDeck = false)
    {
        if (!device.IsUsb)
        {
            return await EnsureNetworkReadyAsync(
                device,
                requireVirtualDeck);
        }
        string adb = ToolLocator.FindAdb();
        bool allowDaemonRestart = !_streamProcesses.Values.Any(
            state => state.IsRunning);
        var service = new AndroidPairingService(
            adb,
            device.Serial,
            allowDaemonRestart);
        if (!await service.IsInstalledAsync(CancellationToken.None))
        {
            MessageBoxResult install = MessageBox.Show(
                this,
                LocalizationManager.Text(
                    $"選擇的裝置「{device.Model}」沒有安裝 ScreenBridge。"
                        + Environment.NewLine
                        + Environment.NewLine
                        + "是否現在透過 USB 安裝？",
                    $"ScreenBridge is not installed on “{device.Model}”."
                        + Environment.NewLine
                        + Environment.NewLine
                        + "Install it over USB now?"),
                LocalizationManager.Text(
                    "裝置尚未安裝 ScreenBridge",
                    "ScreenBridge is not installed"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (install != MessageBoxResult.Yes)
            {
                throw new PairingCancelledException();
            }

            SetStreamStatus(
                StreamStatusKind.Busy,
                LocalizationManager.Text(
                    "正在安裝 Android ScreenBridge…",
                    "Installing ScreenBridge on Android…"));
            await service.InstallAsync(
                ToolLocator.FindAndroidApk(),
                CancellationToken.None);
            if (!await service.IsInstalledAsync(CancellationToken.None))
            {
                throw new IOException(
                    LocalizationManager.Text(
                        "ADB 回報安裝完成，但裝置上仍找不到 ScreenBridge。",
                        "ADB reported a successful install, but ScreenBridge is still unavailable on the device."));
            }
        }

        int? installedVersion =
            await service.GetInstalledVersionCodeAsync(
                CancellationToken.None);
        if (installedVersion is int versionCode
            && versionCode < AndroidPairingService.PackagedVersionCode)
        {
            SetStreamStatus(
                StreamStatusKind.Busy,
                LocalizationManager.Text(
                    "正在更新 Android ScreenBridge…",
                    "Updating Android ScreenBridge…"));
            await InstallCurrentUsbApplicationAsync(
                device,
                service,
                restartApplication: false,
                CancellationToken.None);
        }

        TrustedAndroidDevice? remembered =
            _pairingStore.Find(device.Serial);
        string existingToken =
            remembered?.PairingToken
            ?? string.Empty;
        bool rememberOnWindows = remembered != null;

        PairingDecision? ShowChallenge(PairingChallenge challenge)
        {
            SetStreamStatus(
                StreamStatusKind.Busy,
                LocalizationManager.Text(
                    "等待使用者確認配對碼…",
                    "Waiting for pairing code confirmation…"));
            var dialog = new PairingDialog(
                challenge.DeviceName,
                challenge.Code)
            {
                Owner = this,
            };
            if (ModalBlur.ShowDialog(dialog, RootLayout) != true)
            {
                return null;
            }
            rememberOnWindows = dialog.RememberDevice;
            SetStreamStatus(
                StreamStatusKind.Busy,
                LocalizationManager.Text(
                    "等待裝置確認配對…",
                    "Waiting for the device to confirm pairing…"));
            return new PairingDecision(rememberOnWindows);
        }

        SetStreamStatus(
            StreamStatusKind.Busy,
            string.IsNullOrWhiteSpace(existingToken)
                ? LocalizationManager.Text(
                    "正在要求首次配對…",
                    "Requesting first-time pairing…")
                : LocalizationManager.Text(
                    "正在驗證已配對裝置…",
                    "Verifying the paired device…"));
        PairingCredential credential = await service.PairAsync(
            _pairingStore.HostId,
            existingToken,
            streamWidth,
            streamHeight,
            ShowChallenge,
            CancellationToken.None);

        credential = credential with
        {
            RememberedDevice = rememberOnWindows,
        };
        if (rememberOnWindows)
        {
            _pairingStore.Remember(
                device.Serial,
                credential.DeviceId,
                credential.DeviceName,
                credential.PairingToken);
        }
        else
        {
            _pairingStore.Forget(device.Serial);
        }

        return credential;
    }

    private async Task<PairingCredential> EnsureNetworkReadyAsync(
        AdbDeviceInfo device,
        bool requireVirtualDeck)
    {
        bool requiresUpdate = device.RequiresUpdate
            || (requireVirtualDeck && !device.SupportsVirtualDeck);
        bool directUpdate = device.TakesUpdateLink
            || (device.SupportsNetworkUpdate
                && new FileInfo(ToolLocator.FindAndroidApk()).Length
                    <= ProtocolConstants.MaxPayloadSize);
        if (requiresUpdate
            && !directUpdate)
        {
            MessageBoxResult openDownload = MessageBox.Show(
                this,
                LocalizationManager.Text(
                    $"「{device.Model}」上的 ScreenBridge 需要更新。"
                        + Environment.NewLine
                        + Environment.NewLine
                        + "目前安裝的版本尚不支援直接 Wi-Fi 更新。"
                        + "是否開啟 QR 下載視窗？",
                    $"ScreenBridge on “{device.Model}” must be updated."
                        + Environment.NewLine
                        + Environment.NewLine
                        + "The installed version does not support direct "
                        + "Wi-Fi updates yet. Open the QR download window?"),
                LocalizationManager.Text(
                    "需要更新 Android ScreenBridge",
                    "Android ScreenBridge update required"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);
            if (openDownload == MessageBoxResult.Yes)
            {
                var download = new AndroidAppDownloadDialog(
                    ToolLocator.FindAndroidApk())
                {
                    Owner = this,
                };
                ModalBlur.ShowDialog(download, RootLayout);
            }
            if (requireVirtualDeck)
            {
                throw new AndroidUpdatePendingException();
            }
        }

        TrustedAndroidDevice? remembered =
            _pairingStore.Find(device.Serial)
            ?? _pairingStore.FindByDeviceId(
                device.Serial["network:".Length..]);
        string existingToken =
            remembered?.PairingToken
            ?? string.Empty;
        bool rememberOnWindows = remembered != null;

        PairingDecision? ShowChallenge(PairingChallenge challenge)
        {
            SetStreamStatus(
                StreamStatusKind.Busy,
                LocalizationManager.Text(
                    "請確認兩端顯示相同的配對碼",
                    "Confirm the pairing code on both sides"));
            var dialog = new PairingDialog(
                challenge.DeviceName,
                challenge.Code)
            {
                Owner = this,
            };
            if (ModalBlur.ShowDialog(dialog, RootLayout) != true)
            {
                return null;
            }
            rememberOnWindows = dialog.RememberDevice;
            SetStreamStatus(
                StreamStatusKind.Busy,
                LocalizationManager.Text(
                    "等待 Android 裝置確認配對…",
                    "Waiting for the Android device to confirm pairing…"));
            return new PairingDecision(rememberOnWindows);
        }

        SetStreamStatus(
            StreamStatusKind.Busy,
            string.IsNullOrWhiteSpace(existingToken)
                ? LocalizationManager.Text(
                    "正在透過區域網路配對…",
                    "Pairing over the local network…")
                : LocalizationManager.Text(
                    "正在驗證已記住的網路裝置…",
                    "Verifying the remembered network device…"));
        var service = new NetworkPairingService(
            device.NetworkAddress,
            device.NetworkPort);
        PairingCredential credential = await service.PairAsync(
            _pairingStore.HostId,
            existingToken,
            ShowChallenge,
            CancellationToken.None);
        credential = credential with
        {
            RememberedDevice = rememberOnWindows,
        };
        if (rememberOnWindows)
        {
            _pairingStore.Remember(
                device.Serial,
                credential.DeviceId,
                credential.DeviceName,
                credential.PairingToken);
        }
        else
        {
            _pairingStore.Forget(device.Serial);
        }

        if (requiresUpdate && directUpdate)
        {
            string installedVersion =
                string.IsNullOrWhiteSpace(device.AppVersionName)
                    ? LocalizationManager.Text(
                        "較舊版本",
                        "an earlier version")
                    : device.AppVersionName;
            MessageBoxResult update = MessageBox.Show(
                this,
                LocalizationManager.Text(
                    $"「{device.Model}」目前是 {installedVersion}。"
                        + Environment.NewLine
                        + $"是否透過 Wi-Fi 更新至 "
                        + $"{AndroidPairingService.PackagedVersionName}？"
                        + Environment.NewLine
                        + Environment.NewLine
                        + "APK 會透過已驗證的加密連線傳送，"
                        + "Android 仍會要求你確認安裝。",
                    $"“{device.Model}” currently has "
                        + $"{installedVersion}. Update it over Wi-Fi to "
                        + $"{AndroidPairingService.PackagedVersionName}?"
                        + Environment.NewLine
                        + Environment.NewLine
                        + "The APK will be sent through the authenticated "
                        + "encrypted connection. Android will still ask "
                        + "you to confirm installation."),
                LocalizationManager.Text(
                    "透過 Wi-Fi 更新 Android ScreenBridge",
                    "Update Android ScreenBridge over Wi-Fi"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (update != MessageBoxResult.Yes)
            {
                if (requireVirtualDeck)
                {
                    throw new AndroidUpdatePendingException();
                }
                return credential;
            }

            SetStreamStatus(
                StreamStatusKind.Busy,
                LocalizationManager.Text(
                    "正在透過 Wi-Fi 傳送 Android 更新…",
                    "Sending the Android update over Wi-Fi…"));
            var updateService = new NetworkUpdateService(
                device.NetworkAddress,
                device.NetworkPort);
            try
            {
                await updateService.SendAsync(
                    credential.HostId,
                    credential.PairingToken,
                    ToolLocator.FindAndroidApk(),
                    device.TakesUpdateLink,
                    CancellationToken.None);
            }
            catch (AndroidAlreadyCurrentException)
            {
                MarkDeviceCurrent(device);
                return credential;
            }
            catch (Exception error) when (
                error is InvalidOperationException
                    or InvalidDataException
                    or IOException
                    or TimeoutException
                    or UnauthorizedAccessException)
            {
                // A failed update must not cost the display.
                DiagnosticLog.Warning(
                    "AndroidUpdateSkipped",
                    $"The Wi-Fi update for '{device.Model}' did not apply "
                        + $"({error.Message}); continuing to stream.",
                    CreateNetworkUpdateLogContext(device));
                InvalidateNetworkDevice(device);
                if (requireVirtualDeck)
                {
                    throw new InvalidOperationException(
                        "Virtual Deck requires the current ScreenBridge "
                            + "Android app.",
                        error);
                }
                return credential;
            }
            MessageBox.Show(
                this,
                LocalizationManager.Text(
                    "APK 已安全傳送。請在 Android 裝置確認安裝，"
                        + "更新完成並重新開啟 App 後再開始串流。",
                    "The APK was transferred securely. Confirm the "
                        + "installation on Android, then reopen the app "
                        + "before starting the stream."),
                LocalizationManager.Text(
                    "等待 Android 安裝更新",
                    "Waiting for Android to install the update"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            throw new AndroidUpdatePendingException();
        }
        return credential;
    }

    private async Task StopStreamingAsync(string displayDeviceName)
    {
        ForgetSession(displayDeviceName);
        if (!_streamProcesses.Remove(
                displayDeviceName,
                out StreamProcessState? state))
        {
            return;
        }

        DiagnosticLog.Info(
            "SessionStopping",
            "The streaming session is stopping.",
            CreateLogContext(state));

        try
        {
            await StopHostProcessAsync(state.Process);
        }
        finally
        {
            state.Process.Dispose();
        }
        if (state.Transport == DeviceTransport.Usb)
        {
            await RemoveAdbForwardAsync(
                state.DeviceSerial,
                state.AdbPort);
        }
        SetDeviceStreamingState(state.DeviceAssignmentKey, false);
        if (displayDeviceName.Equals(
                TouchpadSessionKey,
                StringComparison.OrdinalIgnoreCase))
        {
            UpdateTouchpadCard();
        }
        if (IsMediaPanelSession(displayDeviceName))
        {
            UpdateMediaPanelCards();
            if (_settingsMode == SettingsPanelMode.MediaPanel
                && string.Equals(
                    SelectedMediaPanelSessionKey,
                    displayDeviceName,
                    StringComparison.OrdinalIgnoreCase))
            {
                SetStreamStatus(
                    StreamStatusKind.Idle,
                    LocalizationManager.Text(
                        "尚未連線",
                        "Not connected"));
            }
        }
        if (displayDeviceName.Equals(
                VirtualDeckSessionKey,
                StringComparison.OrdinalIgnoreCase))
        {
            UpdateVirtualDeckCard();
            if (_settingsMode == SettingsPanelMode.VirtualDeck)
            {
                SetStreamStatus(
                    StreamStatusKind.Idle,
                    LocalizationManager.Text(
                        "尚未連線",
                        "Not connected"));
            }
        }

        if (string.Equals(
                _settingsDisplayDeviceName,
                displayDeviceName,
                StringComparison.OrdinalIgnoreCase))
        {
            StreamButton.Content = LocalizationManager.Text(
                "開始串流",
                "Start streaming");
            SetStreamStatus(
                StreamStatusKind.Idle,
                LocalizationManager.Text("待機中", "Idle"));
        }
        RenderDisplayTopology();
        UpdateActionStates();
    }
}
