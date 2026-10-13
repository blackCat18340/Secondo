using ScreenBridge.Audio;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace ScreenBridge.App;

public partial class MainWindow
{
    private const int VirtualDeckHotKeyId = 0x5342;
    private const int WindowMessageHotKey = 0x0312;
    private const uint ModifierControl = 0x0002;
    private const uint ModifierShift = 0x0004;
    private const uint VirtualKeySpace = 0x20;
    private VirtualDeckOverlayWindow? _virtualDeckOverlay;
    private HwndSource? _virtualDeckHotKeySource;

    /// <summary>
    /// The microphone bridge belongs to the app rather than the host: the app
    /// is what runs whenever ScreenBridge is running, and a voice app
    /// listening to the cable needs the microphone there the whole time, not
    /// only while a deck session happens to be up.
    /// </summary>
    private static void StartMicrophoneBridge()
    {
        _ = SoundboardAudio.ApplyMicrophoneBridge(
            SoundboardDeviceStore.Load());
    }

    private void InitializeVirtualDeckHotKey()
    {
        StartMicrophoneBridge();
        nint handle = new WindowInteropHelper(this).Handle;
        _virtualDeckHotKeySource = HwndSource.FromHwnd(handle);
        _virtualDeckHotKeySource?.AddHook(VirtualDeckHotKeyHook);
        _ = RegisterHotKey(
            handle,
            VirtualDeckHotKeyId,
            ModifierControl | ModifierShift,
            VirtualKeySpace);
    }

    private nint VirtualDeckHotKeyHook(
        nint hwnd,
        int message,
        nint wParam,
        nint lParam,
        ref bool handled)
    {
        _ = hwnd;
        _ = lParam;
        if (message == WindowMessageHotKey
            && wParam == VirtualDeckHotKeyId
            && _virtualDeckPreference.Added)
        {
            ShowVirtualDeckOverlay();
            handled = true;
        }
        return 0;
    }

    private void OpenVirtualDeckOverlayButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        _virtualDeckPreference = ReadVirtualDeckSettingsPanel();
        _virtualDeckSettingsStore.Save(_virtualDeckPreference);
        RecreateVirtualDeckOverlay();
        ShowVirtualDeckOverlay();
    }

    private void ShowVirtualDeckOverlay()
    {
        _virtualDeckOverlay ??= new VirtualDeckOverlayWindow(
            _virtualDeckPreference.Layout);
        _virtualDeckOverlay.ToggleDesktop();
    }

    private void RecreateVirtualDeckOverlay()
    {
        _virtualDeckOverlay?.Shutdown();
        _virtualDeckOverlay = null;
    }

    private void ShutdownVirtualDeckOverlay()
    {
        RecreateVirtualDeckOverlay();
        if (_virtualDeckHotKeySource != null)
        {
            nint handle = new WindowInteropHelper(this).Handle;
            _ = UnregisterHotKey(handle, VirtualDeckHotKeyId);
            _virtualDeckHotKeySource.RemoveHook(VirtualDeckHotKeyHook);
            _virtualDeckHotKeySource = null;
        }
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
        SettingsPanel.Visibility = Visibility.Visible;
        RemoveDisplayMenuItem.Header = LocalizationManager.Text(
            "移除虛擬控制台",
            "Remove Virtual Deck");
        PopulateVirtualDeckSettingsPanel();
        RenderDisplayTopology();
        UpdateTouchpadCard();
        UpdateMediaPanelCards();
        UpdateVirtualDeckCard();
    }

    private void PopulateVirtualDeckSettingsPanel()
    {
        _updatingSettings = true;
        try
        {
            IReadOnlyList<AndroidDeviceChoice> devices =
                BuildVirtualDeckDeviceChoices();
            VirtualDeckDeviceComboBox.ItemsSource = devices;
            VirtualDeckDeviceComboBox.SelectedValue =
                _virtualDeckPreference.DeviceSerial;
            if (VirtualDeckDeviceComboBox.SelectedItem == null
                && devices.Count > 0)
            {
                VirtualDeckDeviceComboBox.SelectedItem =
                    devices.FirstOrDefault(device => device.IsSelectable)
                    ?? devices[0];
            }
            VirtualDeckNameTextBox.Text = _virtualDeckPreference.Name;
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

    private VirtualDeckPreference ReadVirtualDeckSettingsPanel()
    {
        string name = VirtualDeckNameTextBox.Text.Trim();
        VirtualDeckLayout layout = _virtualDeckPreference.Layout;
        layout.Name = name.Length == 0 ? "Virtual Deck" : name;
        return _virtualDeckPreference with
        {
            Added = true,
            DeviceSerial =
                (VirtualDeckDeviceComboBox.SelectedItem
                    as AndroidDeviceChoice)?.Serial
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
        RecreateVirtualDeckOverlay();
    }

    private async Task RunVirtualDeckActionAsync(Func<Task> action)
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
            UpdateVirtualDeckCard();
            if (_settingsMode == SettingsPanelMode.VirtualDeck)
            {
                PopulateVirtualDeckSettingsPanel();
            }
            UpdateActionStates();
        }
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

    private IReadOnlyList<AndroidDeviceChoice>
        BuildVirtualDeckDeviceChoices()
    {
        StreamProcessState? active = GetActiveStream(VirtualDeckSessionKey);
        return _adbDevices
            .Select(device =>
            {
                string deviceKey = GetDeviceAssignmentKey(device);
                bool current = active != null
                    && active.DeviceAssignmentKey.Equals(
                        deviceKey,
                        StringComparison.OrdinalIgnoreCase);
                bool localUse = _streamProcesses.Values.Any(state =>
                    state.IsRunning
                    && !state.DisplayDeviceName.Equals(
                        VirtualDeckSessionKey,
                        StringComparison.OrdinalIgnoreCase)
                    && state.DeviceAssignmentKey.Equals(
                        deviceKey,
                        StringComparison.OrdinalIgnoreCase));
                bool remoteUse = device.IsStreaming && !current;
                bool selectable = current
                    || (device.IsSelectable && !localUse && !remoteUse);
                string suffix = device.IsStreaming
                    ? LocalizationManager.Text("（串流中）", " (Streaming)")
                    : string.Empty;
                return new AndroidDeviceChoice(
                    device.Serial,
                    device.DisplayName + suffix,
                    device.IsStreaming,
                    selectable);
            })
            .OrderByDescending(device => device.Serial.Equals(
                _virtualDeckPreference.DeviceSerial,
                StringComparison.OrdinalIgnoreCase))
            .ThenBy(device => device.DisplayName)
            .ToArray();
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
        string directory = Path.Combine(Path.GetTempPath(), "ScreenBridge");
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
            : ScreenBridgeDisplayBrush;
        VirtualDeckCardButton.BorderBrush = selected
            ? AccentBorderBrush
            : ScreenBridgeBorderBrush;
        StreamProcessState? active = GetActiveStream(VirtualDeckSessionKey);
        if (active == null)
        {
            VirtualDeckCardButton.Effect = null;
            VirtualDeckCardButton.ToolTip = LocalizationManager.Text(
                "虛擬控制台 · 尚未連線",
                "Virtual Deck · Not connected");
            return;
        }
        SolidColorBrush status = active.IsReady
            ? ConnectedBrush
            : WaitingBrush;
        VirtualDeckCardButton.Effect = CreateStatusGlow(status.Color);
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

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(
        nint window,
        int id,
        uint modifiers,
        uint virtualKey);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(nint window, int id);
}
