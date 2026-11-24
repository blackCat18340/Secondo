namespace ScreenBridge.App;

/// <summary>
/// The virtual display settings panel: resolution, refresh rate, transport, and applying a changed mode.
/// </summary>
public partial class MainWindow
{
    private void OpenSettingsPanel(string deviceName)
    {
        IReadOnlyList<DisplayInfo> displays = CurrentDisplays();
        RebindOwnedDisplays(displays);
        DisplayInfo? display = displays.FirstOrDefault(candidate =>
            candidate.DeviceName.Equals(
                deviceName,
                StringComparison.OrdinalIgnoreCase));
        if (display == null || !IsOwnedDisplay(display, out _))
        {
            return;
        }
        _settingsDisplayDeviceName = display.DeviceName;
        _displayTransportChosen = false;
        _settingsMediaPanelId = null;
        _settingsMode = SettingsPanelMode.Display;
        SettingsPanelTitle.Text = LocalizationManager.Text(
            "螢幕設定",
            "Display settings");
        DisplaySettingsContent.Visibility = Visibility.Visible;
        TouchpadSettingsContent.Visibility = Visibility.Collapsed;
        MediaPanelSettingsContent.Visibility = Visibility.Collapsed;
        VirtualDeckSettingsContent.Visibility = Visibility.Collapsed;
        RemoveDisplayMenuItem.Header = LocalizationManager.Text(
            "移除顯示器",
            "Remove display");
        EnsurePreference(display);
        SettingsPanel.Visibility = Visibility.Visible;
        PopulateSettingsPanel();
        RenderDisplayTopology();
        UpdateTouchpadCard();
        UpdateMediaPanelCards();
        UpdateVirtualDeckCard();
    }

    private void CloseSettingsButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        CloseSettingsPanel();
    }

    private void CloseSettingsPanel()
    {
        _settingsDisplayDeviceName = null;
        _settingsMediaPanelId = null;
        _settingsMode = SettingsPanelMode.None;
        SettingsPanel.Visibility = Visibility.Collapsed;
        RenderDisplayTopology();
        UpdateTouchpadCard();
        UpdateMediaPanelCards();
        UpdateVirtualDeckCard();
    }

    private void PopulateSettingsPanel()
    {
        if (_settingsDisplayDeviceName == null)
        {
            return;
        }
        IReadOnlyList<DisplayInfo> displays = CurrentDisplays();
        RebindOwnedDisplays(displays);
        DisplayInfo? display = displays.FirstOrDefault(candidate =>
            candidate.DeviceName.Equals(
                _settingsDisplayDeviceName,
                StringComparison.OrdinalIgnoreCase));
        if (display == null || !IsOwnedDisplay(display, out _))
        {
            CloseSettingsPanel();
            return;
        }

        DisplayPreference preference = EnsurePreference(display);

        _updatingSettings = true;
        try
        {
            PopulateDeviceChoices(preference.DeviceSerial);
            PopulateResolutionChoices(display, preference);
            PopulateFpsChoices(
                GetPreferredDeviceRefreshRate(
                    DeviceComboBox.SelectedItem
                        as AdbDeviceInfo,
                    preference.Fps));
            int[] bitrates =
            {
                10, 20, 30, 40, 50, 60, 80, 100, 120, 150,
            };
            BitrateComboBox.ItemsSource = bitrates;
            BitrateComboBox.SelectedItem =
                bitrates.Contains(preference.BitrateMbps)
                    ? preference.BitrateMbps
                    : 120;
            CodecComboBox.ItemsSource = CodecChoices;
            CodecComboBox.SelectedItem =
                CodecChoices.First(choice =>
                    choice.Id.Equals(
                        NormalizeCodec(preference.Codec),
                        StringComparison.OrdinalIgnoreCase));
            TouchEnabledCheckBox.IsChecked =
                preference.TouchEnabled;
            GpuNameText.Text =
                VirtualDisplayController.GetDisplayGpuName(
                    display.MonitorDevicePath)
                ?? LocalizationManager.Text(
                    "無法辨識",
                    "Unknown");
            StreamProcessState? activeStream =
                GetActiveStream(display.DeviceName);
            if (activeStream == null)
            {
                SetStreamStatus(
                    StreamStatusKind.Idle,
                    LocalizationManager.Text("待機中", "Idle"));
            }
            else
            {
                SetStreamStatus(
                    StreamStatusKind.Live,
                    LocalizationManager.Text("串流中", "Streaming"),
                    activeStream.DeviceDisplayName);
            }
        }
        finally
        {
            _updatingSettings = false;
        }
        UpdateActionStates();
    }

    private void DeviceComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs eventArgs)
    {
        _ = sender;
        if (_updatingSettings || _settingsDisplayDeviceName == null)
        {
            return;
        }
        if (eventArgs.RemovedItems
                .OfType<AdbDeviceInfo>()
                .FirstOrDefault() is AdbDeviceInfo previousDevice
            && FpsComboBox.SelectedItem is int previousFps)
        {
            RememberDeviceRefreshRate(
                previousDevice.Serial,
                previousFps);
        }
        DisplayInfo? display = GetSettingsDisplay();
        if (display == null)
        {
            return;
        }

        ResolutionChoice? previousChoice =
            ResolutionComboBox.SelectedItem as ResolutionChoice;
        DisplayPreference preference = EnsurePreference(display);
        int preferredFps = GetPreferredDeviceRefreshRate(
            DeviceComboBox.SelectedItem as AdbDeviceInfo,
            preference.Fps);
        if (previousChoice != null)
        {
            preference = preference with
            {
                Width = previousChoice.Width,
                Height = previousChoice.Height,
                IsNative = previousChoice.IsNative,
            };
        }

        _updatingSettings = true;
        try
        {
            PopulateResolutionChoices(
                display,
                preference,
                previousChoice);
            PopulateFpsChoices(preferredFps);
        }
        finally
        {
            _updatingSettings = false;
        }
    }

    private void PopulateResolutionChoices(
        DisplayInfo display,
        DisplayPreference preference,
        ResolutionChoice? preferredChoice = null)
    {
        _selectedDisplayModes = _layout.GetSupportedModes(
            display.DeviceName);
        ResolutionChoice[] standardResolutions = _selectedDisplayModes
            .Where(mode =>
                SavedDisplaySettings.IsBuiltInResolution(
                    mode.Width,
                    mode.Height))
            .Select(mode => new ResolutionChoice(
                mode.Width,
                mode.Height,
                false))
            .Distinct()
            .OrderByDescending(resolution =>
                resolution.Width >= resolution.Height)
            .ThenByDescending(resolution =>
                (long)resolution.Width * resolution.Height)
            .ThenByDescending(resolution => resolution.Width)
            .ToArray();

        ResolutionChoice[] nativeResolutions =
            CreateNativeResolutionChoices(
                display,
                DeviceComboBox.SelectedItem as AdbDeviceInfo);
        ResolutionChoice[] resolutions = nativeResolutions.Length == 0
            ? standardResolutions
            : nativeResolutions
                .Concat(standardResolutions.Where(resolution =>
                    !nativeResolutions.Any(native =>
                        resolution.Width == native.Width
                        && resolution.Height == native.Height)))
                .ToArray();

        int preferredWidth =
            preferredChoice?.Width ?? preference.Width;
        int preferredHeight =
            preferredChoice?.Height ?? preference.Height;
        _resolutionPortrait = preferredHeight > preferredWidth;
        UpdateOrientationButtons();
        ResolutionChoice[] oriented = resolutions
            .Where(resolution => _resolutionPortrait
                ? resolution.Height > resolution.Width
                : resolution.Width >= resolution.Height)
            .ToArray();
        if (oriented.Length > 0)
        {
            resolutions = oriented;
        }

        ResolutionComboBox.ItemsSource = resolutions;
        bool preferNative =
            preferredChoice?.IsNative == true
            || (preferredChoice == null && preference.IsNative);
        bool preferLandscape = !_resolutionPortrait;
        ResolutionChoice? preferredNative =
            nativeResolutions.FirstOrDefault(resolution =>
                resolution.Width == preferredWidth
                && resolution.Height == preferredHeight)
            ?? nativeResolutions.FirstOrDefault(resolution =>
                (resolution.Width >= resolution.Height)
                    == preferLandscape)
            ?? nativeResolutions.FirstOrDefault();
        ResolutionComboBox.SelectedItem =
            (preferNative ? preferredNative : null)
            ?? resolutions.FirstOrDefault(resolution =>
                !resolution.IsNative
                && resolution.Width
                    == preferredWidth
                && resolution.Height
                    == preferredHeight)
            ?? resolutions.FirstOrDefault(resolution =>
                resolution.Width == display.Width
                && resolution.Height == display.Height)
            ?? resolutions.FirstOrDefault();
    }

    private static ResolutionChoice[] CreateNativeResolutionChoices(
        DisplayInfo display,
        AdbDeviceInfo? device)
    {
        if (device == null || !device.HasNativeResolution)
        {
            return Array.Empty<ResolutionChoice>();
        }
        int longer = Math.Max(
            device.NativeWidth,
            device.NativeHeight);
        int shorter = Math.Min(
            device.NativeWidth,
            device.NativeHeight);
        var landscape =
            new ResolutionChoice(longer, shorter, true);
        if (longer == shorter)
        {
            return new[] { landscape };
        }
        var portrait =
            new ResolutionChoice(shorter, longer, true);
        return display.Width >= display.Height
            ? new[] { landscape, portrait }
            : new[] { portrait, landscape };
    }

    private void OrientationButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = eventArgs;
        bool portrait = ReferenceEquals(sender, PortraitButton);
        if (_resolutionPortrait == portrait
            || _settingsDisplayDeviceName == null)
        {
            return;
        }
        DisplayInfo? display = GetSettingsDisplay();
        if (display == null)
        {
            return;
        }
        DisplayPreference preference = EnsurePreference(display);
        ResolutionChoice swapped =
            ResolutionComboBox.SelectedItem is ResolutionChoice current
                ? current with
                {
                    Width = current.Height,
                    Height = current.Width,
                }
                : new ResolutionChoice(
                    preference.Height,
                    preference.Width,
                    preference.IsNative);
        int preferredFps = FpsComboBox.SelectedItem is int fps
            ? fps
            : preference.Fps;
        _updatingSettings = true;
        try
        {
            PopulateResolutionChoices(display, preference, swapped);
            PopulateFpsChoices(preferredFps);
        }
        finally
        {
            _updatingSettings = false;
        }
    }

    private void UpdateOrientationButtons()
    {
        Brush active = (Brush)FindResource("SegmentSelectedBrush");
        Brush inactive = Brushes.Transparent;
        Brush activeText = (Brush)FindResource("TextBrush");
        Brush inactiveText = (Brush)FindResource("MutedTextBrush");
        LandscapeButton.Background =
            _resolutionPortrait ? inactive : active;
        PortraitButton.Background =
            _resolutionPortrait ? active : inactive;
        LandscapeButton.Foreground =
            _resolutionPortrait ? inactiveText : activeText;
        PortraitButton.Foreground =
            _resolutionPortrait ? activeText : inactiveText;
    }

    private void ResolutionComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (!_updatingSettings)
        {
            int preferredFps =
                FpsComboBox.SelectedItem is int current
                    ? current
                    : 120;
            PopulateFpsChoices(preferredFps);
        }
    }

    private void PopulateFpsChoices(int preferredFps)
    {
        if (ResolutionComboBox.SelectedItem is not ResolutionChoice resolution)
        {
            FpsComboBox.ItemsSource = Array.Empty<int>();
            return;
        }
        int? deviceMaximumRefreshRate =
            GetSelectedDeviceMaximumRefreshRate();
        int[] frameRates = resolution.IsNative
            ? SupportedRefreshRates.ToArray()
            : _selectedDisplayModes
                .Where(mode =>
                    mode.Width == resolution.Width
                    && mode.Height == resolution.Height)
                .Select(mode => mode.RefreshRate)
                .Distinct()
                .OrderByDescending(fps => fps)
                .ToArray();
        if (deviceMaximumRefreshRate is int maximumRefreshRate)
        {
            frameRates = frameRates
                .Where(fps => fps <= maximumRefreshRate)
                .ToArray();
        }
        FpsComboBox.ItemsSource = frameRates;
        if (frameRates.Length == 0)
        {
            FpsComboBox.SelectedItem = null;
            return;
        }
        int selectedFps = frameRates.Contains(preferredFps)
            ? preferredFps
            : frameRates
                .Where(fps => fps <= preferredFps)
                .DefaultIfEmpty(frameRates.Max())
                .Max();
        FpsComboBox.SelectedItem = selectedFps;
    }

    private int? GetSelectedDeviceMaximumRefreshRate()
    {
        return DeviceComboBox.SelectedItem is AdbDeviceInfo device
            ? GetDeviceMaximumRefreshRate(device)
            : null;
    }

    private int GetDeviceMaximumRefreshRate(
        string deviceSerial)
    {
        AdbDeviceInfo? device = _adbDevices.FirstOrDefault(
            candidate => candidate.Serial.Equals(
                deviceSerial,
                StringComparison.OrdinalIgnoreCase));
        return device == null
            ? int.MaxValue
            : GetDeviceMaximumRefreshRate(device);
    }

    private static int GetDeviceMaximumRefreshRate(
        AdbDeviceInfo device)
    {
        return device.HasMaximumRefreshRate
            ? device.MaximumRefreshRate
            : DefaultDeviceMaximumRefreshRate;
    }

    private int GetPreferredDeviceRefreshRate(
        AdbDeviceInfo? device,
        int fallback)
    {
        if (device == null)
        {
            return fallback;
        }
        return _displaySettingsStore.FindDeviceRefreshRate(
                device.Serial)
            ?? GetDeviceMaximumRefreshRate(device);
    }

    private DisplayPreference RestoreDeviceRefreshRate(
        DisplayPreference preference)
    {
        if (string.IsNullOrWhiteSpace(preference.DeviceSerial))
        {
            return preference;
        }
        AdbDeviceInfo? device = _adbDevices.FirstOrDefault(
            candidate => candidate.Serial.Equals(
                preference.DeviceSerial,
                StringComparison.OrdinalIgnoreCase));
        int fps = _displaySettingsStore.FindDeviceRefreshRate(
                preference.DeviceSerial)
            ?? (device == null
                ? preference.Fps
                : GetDeviceMaximumRefreshRate(device));
        return ClampPreferenceRefreshRate(
            preference with
            {
                Fps = fps,
            });
    }

    private void RememberDeviceRefreshRate(
        string deviceSerial,
        int refreshRate)
    {
        try
        {
            _displaySettingsStore.RememberDeviceRefreshRate(
                deviceSerial,
                refreshRate);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        catch (ArgumentOutOfRangeException)
        {
        }
    }

    private DisplayPreference ClampPreferenceRefreshRate(
        DisplayPreference preference)
    {
        if (string.IsNullOrWhiteSpace(preference.DeviceSerial))
        {
            return preference;
        }
        int maximumRefreshRate = GetDeviceMaximumRefreshRate(
            preference.DeviceSerial);
        if (preference.Fps <= maximumRefreshRate)
        {
            return preference;
        }
        int fps = SupportedRefreshRates
            .Where(candidate => candidate <= maximumRefreshRate)
            .DefaultIfEmpty(DefaultDeviceMaximumRefreshRate)
            .Max();
        return preference with
        {
            Fps = fps,
        };
    }

    private void PopulateDeviceChoices(string preferredSerial)
    {
        AdbDeviceInfo[] availableDevices = _adbDevices
            .Select(device =>
            {
                string assignmentKey = GetDeviceAssignmentKey(device);
                StreamProcessState[] localAssignments = _streamProcesses
                    .Values
                    .Where(state =>
                        state.IsRunning
                        && state.DeviceAssignmentKey.Equals(
                            assignmentKey,
                            StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                bool assignedToCurrentDisplay = localAssignments.Any(state =>
                    state.DisplayDeviceName.Equals(
                        _settingsDisplayDeviceName,
                        StringComparison.OrdinalIgnoreCase));
                bool assignedToAnotherDisplay = localAssignments.Any(state =>
                    !state.DisplayDeviceName.Equals(
                        _settingsDisplayDeviceName,
                        StringComparison.OrdinalIgnoreCase));
                bool streamingOnAnotherHost =
                    device.IsStreaming && localAssignments.Length == 0;
                return device with
                {
                    IsStreaming =
                        device.IsStreaming || localAssignments.Length > 0,
                    IsSelectable = assignedToCurrentDisplay
                        || (!assignedToAnotherDisplay
                            && !streamingOnAnotherHost),
                };
            })
            .ToArray();

        AdbDeviceInfo? assigned = availableDevices.FirstOrDefault(
            device => device.IsSelectable
                && device.Serial.Equals(
                    preferredSerial,
                    StringComparison.OrdinalIgnoreCase));
        if (_displayTransportChosen)
        {
            // Picked by hand: keep it, even with nothing on it yet. Falling
            // back here snapped the switch straight back, so it never moved.
        }
        else if (assigned != null)
        {
            _deviceTransport = assigned.Transport;
        }
        else if (!availableDevices.Any(
                     device => device.Transport == _deviceTransport))
        {
            _deviceTransport = availableDevices.FirstOrDefault()?.Transport
                ?? DeviceTransport.Usb;
        }
        UpdateTransportButtons(availableDevices);

        AdbDeviceInfo[] listedDevices = availableDevices
            .Where(device => device.Transport == _deviceTransport)
            .OrderBy(device => device.Model, StringComparer.CurrentCulture)
            .ToArray();
        DeviceComboBox.ItemsSource = listedDevices;
        DeviceComboBox.SelectedItem = listedDevices.FirstOrDefault(
            device => device.IsSelectable
                && device.Serial.Equals(
                    preferredSerial,
                    StringComparison.OrdinalIgnoreCase))
            ?? listedDevices.FirstOrDefault(device => device.IsSelectable);
    }

    private void UpdateTransportButtons(
        IReadOnlyList<AdbDeviceInfo> availableDevices) =>
        UpdateTransportButtons(UsbTransportButton, NetworkTransportButton,
            _deviceTransport, availableDevices);

    /// <summary>
    /// Paints one USB/Wi-Fi pair and says how many phones each side has.
    /// </summary>
    /// <remarks>
    /// The display section had this to itself, and the touchpad and the deck
    /// listed both transports at once -- the same phone twice, named only by
    /// a suffix, with no way to say which connection to use. They are the
    /// same choice, so they are the same control; each keeps its own side of
    /// it, because streaming a screen over Wi-Fi while the touchpad stays on
    /// USB is an ordinary thing to want.
    /// </remarks>
    private void UpdateTransportButtons(
        Button usbButton,
        Button networkButton,
        DeviceTransport transport,
        IReadOnlyList<AdbDeviceInfo> availableDevices)
    {
        bool usbSelected = transport == DeviceTransport.Usb;
        Brush active = (Brush)FindResource("SegmentSelectedBrush");
        Brush activeText = (Brush)FindResource("TextBrush");
        Brush inactiveText = (Brush)FindResource("MutedTextBrush");
        usbButton.Background = usbSelected ? active : Brushes.Transparent;
        networkButton.Background = usbSelected ? Brushes.Transparent : active;
        usbButton.Foreground = usbSelected ? activeText : inactiveText;
        networkButton.Foreground = usbSelected ? inactiveText : activeText;

        int usbCount = availableDevices.Count(device => device.IsUsb);
        int networkCount = availableDevices.Count - usbCount;
        usbButton.ToolTip = LocalizationManager.Text(
            $"USB：{usbCount} 台裝置",
            $"USB: {usbCount} device(s)");
        networkButton.ToolTip = LocalizationManager.Text(
            $"Wi-Fi：{networkCount} 台裝置",
            $"Wi-Fi: {networkCount} device(s)");
    }

    /// <summary>
    /// Set once USB or Wi-Fi is clicked, until the panel is opened again.
    /// </summary>
    private bool _displayTransportChosen;

    private void TransportButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = eventArgs;
        DeviceTransport transport =
            ReferenceEquals(sender, NetworkTransportButton)
                ? DeviceTransport.Network
                : DeviceTransport.Usb;
        if (_deviceTransport == transport
            || _settingsDisplayDeviceName == null)
        {
            return;
        }

        DisplayInfo? display = GetSettingsDisplay();
        if (display == null)
        {
            return;
        }

        _deviceTransport = transport;
        _displayTransportChosen = true;
        ResolutionChoice? previousChoice =
            ResolutionComboBox.SelectedItem as ResolutionChoice;
        DisplayPreference preference = EnsurePreference(display);
        _updatingSettings = true;
        try
        {
            PopulateDeviceChoices(string.Empty);
            PopulateResolutionChoices(display, preference, previousChoice);
            PopulateFpsChoices(
                GetPreferredDeviceRefreshRate(
                    DeviceComboBox.SelectedItem as AdbDeviceInfo,
                    preference.Fps));
        }
        finally
        {
            _updatingSettings = false;
        }
    }

    private async void ApplySettingsButton_Click(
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
            await RunTouchpadActionAsync(() =>
                ApplyTouchpadSettingsAsync(
                    HasActiveStream(TouchpadSessionKey)));
            return;
        }
        if (_settingsMode == SettingsPanelMode.MediaPanel)
        {
            string? sessionKey = SelectedMediaPanelSessionKey;
            await RunMediaPanelActionAsync(() =>
                ApplyMediaPanelSettingsAsync(
                    sessionKey != null && HasActiveStream(sessionKey)));
            return;
        }
        if (_settingsMode == SettingsPanelMode.VirtualDeck)
        {
            await RunVirtualDeckActionAsync(() =>
                ApplyVirtualDeckSettingsAsync(
                    HasActiveStream(VirtualDeckSessionKey)));
            return;
        }
        if (_settingsDisplayDeviceName == null)
        {
            return;
        }
        DisplayPreference? requested = ReadSettingsPanel();
        if (requested == null)
        {
            return;
        }
        await ApplyDisplaySettingsAsync(
            _settingsDisplayDeviceName,
            requested);
    }

    private async Task EnsureDisplayModeAvailableAsync(
        string deviceName,
        DisplayPreference requested)
    {
        bool IsAvailable()
        {
            return _layout.GetSupportedModes(deviceName)
                .Any(mode =>
                    mode.Width == requested.Width
                    && mode.Height == requested.Height
                    && mode.RefreshRate == requested.Fps);
        }

        if (IsAvailable())
        {
            return;
        }
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (IsAvailable())
            {
                return;
            }
            await Task.Delay(100);
        }
        if (!requested.IsNative)
        {
            throw new InvalidOperationException(
                $"ScreenBridge 驅動沒有提供 "
                    + $"{requested.Width}×{requested.Height} "
                    + $"@ {requested.Fps} Hz。");
        }
        throw new InvalidOperationException(
            $"Windows 未接受 {requested.Width}×"
                + $"{requested.Height} @ {requested.Fps} Hz "
                + "原生顯示模式。請重新套用裝置設定。");
    }

    private bool IsDisplayModeAvailable(
        string deviceName,
        DisplayPreference requested)
    {
        return _layout.GetSupportedModes(deviceName).Any(mode =>
            mode.Width == requested.Width
            && mode.Height == requested.Height
            && mode.RefreshRate == requested.Fps);
    }

    private async Task<MonitorReplacementProfile>
        CreateMonitorReplacementProfileAsync(
            DisplayPreference requested,
            SavedDisplaySettings? previousSettings,
            bool deviceChanged)
    {
        AdbDeviceInfo? device = _adbDevices.FirstOrDefault(candidate =>
            candidate.Serial.Equals(
                requested.DeviceSerial,
                StringComparison.OrdinalIgnoreCase));
        if (device == null)
        {
            throw new InvalidOperationException(
                "找不到剛才選取的 Android 裝置，請重新整理 USB 裝置。");
        }
        if (!device.HasNativeResolution || !device.HasPhysicalSize)
        {
            device = await ReadDisplayMetricsAsync(
                ToolLocator.FindAdb(),
                device);
            _adbDevices = _adbDevices
                .Select(candidate => candidate.Serial.Equals(
                        device.Serial,
                        StringComparison.OrdinalIgnoreCase)
                    ? device
                    : candidate)
                .ToArray();
        }
        if (!device.HasNativeResolution)
        {
            throw new InvalidOperationException(
                "無法讀取選取裝置的原生解析度，"
                    + "請確認 USB 偵錯仍保持連線後再試一次。");
        }

        int nativeWidth;
        int nativeHeight;
        if (requested.IsNative)
        {
            bool matchesDevice =
                device.NativeWidth == requested.Width
                    && device.NativeHeight == requested.Height
                || device.NativeWidth == requested.Height
                    && device.NativeHeight == requested.Width;
            if (!matchesDevice)
            {
                throw new InvalidOperationException(
                    "裝置回報的原生解析度已變更，"
                        + "請重新選擇一次原生解析度。");
            }
            nativeWidth = requested.Width;
            nativeHeight = requested.Height;
        }
        else
        {
            int longer = Math.Max(
                device.NativeWidth,
                device.NativeHeight);
            int shorter = Math.Min(
                device.NativeWidth,
                device.NativeHeight);
            bool landscape = requested.Width >= requested.Height;
            nativeWidth = landscape ? longer : shorter;
            nativeHeight = landscape ? shorter : longer;
        }

        int physicalWidthMm = device.HasPhysicalSize
            ? device.PhysicalWidthMm
            : !deviceChanged
                ? previousSettings?.PhysicalWidthMm ?? 0
                : 0;
        int physicalHeightMm = device.HasPhysicalSize
            ? device.PhysicalHeightMm
            : !deviceChanged
                ? previousSettings?.PhysicalHeightMm ?? 0
                : 0;
        (physicalWidthMm, physicalHeightMm) = OrientPhysicalSize(
            physicalWidthMm,
            physicalHeightMm,
            nativeWidth,
            nativeHeight);
        return new MonitorReplacementProfile(
            nativeWidth,
            nativeHeight,
            physicalWidthMm,
            physicalHeightMm);
    }

    private static MonitorReplacementProfile
        CreateMonitorRollbackProfile(
            DisplayInfo display,
            DisplayPreference preference,
            SavedDisplaySettings? settings)
    {
        int nativeWidth = settings?.NativeWidth ?? 0;
        int nativeHeight = settings?.NativeHeight ?? 0;
        if ((nativeWidth <= 0 || nativeHeight <= 0)
            && preference.IsNative)
        {
            nativeWidth = display.Width;
            nativeHeight = display.Height;
        }
        if (nativeWidth > 0 && nativeHeight > 0)
        {
            int longer = Math.Max(nativeWidth, nativeHeight);
            int shorter = Math.Min(nativeWidth, nativeHeight);
            bool landscape = display.Width >= display.Height;
            nativeWidth = landscape ? longer : shorter;
            nativeHeight = landscape ? shorter : longer;
        }
        else
        {
            nativeWidth = 0;
            nativeHeight = 0;
        }

        int physicalWidthMm = settings?.PhysicalWidthMm ?? 0;
        int physicalHeightMm = settings?.PhysicalHeightMm ?? 0;
        (physicalWidthMm, physicalHeightMm) = OrientPhysicalSize(
            physicalWidthMm,
            physicalHeightMm,
            display.Width,
            display.Height);
        return new MonitorReplacementProfile(
            nativeWidth,
            nativeHeight,
            physicalWidthMm,
            physicalHeightMm);
    }

    private async Task<string> ReplaceOwnedDisplayAsync(
        int monitorIndex,
        DisplayInfo previousDisplay,
        DisplayPreference previousPreference,
        DisplayPreference requested,
        MonitorReplacementProfile profile,
        MonitorReplacementProfile rollbackProfile,
        IReadOnlyList<OwnedDisplaySnapshot> otherDisplaySnapshots)
    {
        string displayAgent = ToolLocator.FindDisplayAgent();
        _displayController ??= await OpenDisplayControllerAsync(
            displayAgent,
            CancellationToken.None);

        string[] otherOwnedMonitorDevicePaths =
            _ownedMonitorDevicePaths
            .Where(entry => entry.Key != monitorIndex)
            .Select(entry => entry.Value)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .ToArray();
        bool replacementStarted = false;
        try
        {
            _displayController.ReplaceMonitor(
                monitorIndex,
                profile.NativeWidth,
                profile.NativeHeight,
                profile.PhysicalWidthMm,
                profile.PhysicalHeightMm);
            replacementStarted = true;

            DisplayInfo replacement =
                await _layout.WaitForScreenBridgeReplacementAsync(
                    CancellationToken.None,
                    otherOwnedMonitorDevicePaths,
                    profile.NativeWidth,
                    profile.NativeHeight,
                    requested.Fps);

            _ownedMonitorDevicePaths[monitorIndex] =
                replacement.MonitorDevicePath;
            RebindOwnedDisplays(_layout.GetActiveDisplays());

            await RestoreOwnedDisplaySnapshotsAsync(
                otherDisplaySnapshots);
            RebindOwnedDisplays(_layout.GetActiveDisplays());
            replacement = _layout.FindDisplayByMonitorDevicePath(
                    replacement.MonitorDevicePath)
                ?? throw new InvalidOperationException(
                    "Windows 在切換裝置後未保留 ScreenBridge 顯示器。");
            await EnsureDisplayModeAvailableAsync(
                replacement.DeviceName,
                requested);
            int centeredX = previousDisplay.X
                + (previousDisplay.Width - requested.Width) / 2;
            int centeredY = previousDisplay.Y
                + (previousDisplay.Height - requested.Height) / 2;
            replacement = _layout.RestoreDisplayState(
                replacement.DeviceName,
                requested.Width,
                requested.Height,
                requested.Fps,
                centeredX,
                centeredY,
                previousDisplay.Orientation,
                previousDisplay.FixedOutput);
            await Task.Delay(450);
            RebindOwnedDisplays(_layout.GetActiveDisplays());
            string activeDeviceName =
                _layout.FindDisplayByMonitorDevicePath(
                    replacement.MonitorDevicePath)
                ?.DeviceName
                ?? throw new InvalidOperationException(
                    "Windows 在套用顯示設定後未保留 ScreenBridge 顯示器。");
            _preferences[activeDeviceName] = requested;
            return activeDeviceName;
        }

        catch (Exception replacementError) when (replacementStarted)
        {
            try
            {
                await RollbackOwnedDisplayAsync(
                    monitorIndex,
                    previousDisplay,
                    previousPreference,
                    rollbackProfile,
                    otherDisplaySnapshots);
            }
            catch (Exception rollbackError)
            {
                bool slotReleased =
                    TryReleaseFailedMonitorSlot(monitorIndex);
                throw new InvalidOperationException(
                    replacementError.Message
                        + "\n\n切換失敗後也無法自動還原原本的 "
                        + $"ScreenBridge 顯示器：{rollbackError.Message}"
                        + (slotReleased
                            ? "\n\n失敗的顯示器插槽已安全釋放，"
                                + "可以重新按＋新增。"
                            : "\n\n驅動沒有釋放失敗的顯示器插槽，"
                                + "請重新啟動 ScreenBridge。"),
                    replacementError);
            }
            throw;
        }
    }

    private bool TryReleaseFailedMonitorSlot(int monitorIndex)
    {
        if (_displayController == null)
        {
            return false;
        }
        try
        {
            _displayController.RemoveMonitor(monitorIndex);
        }
        catch (COMException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }

        foreach (string deviceName in _ownedMonitorIndices
                     .Where(entry => entry.Value == monitorIndex)
                     .Select(entry => entry.Key)
                     .ToArray())
        {
            _ownedMonitorIndices.Remove(deviceName);
            _preferences.Remove(deviceName);
        }
        _ownedMonitorDevicePaths.Remove(monitorIndex);
        return true;
    }

    private async Task RollbackOwnedDisplayAsync(
        int monitorIndex,
        DisplayInfo previousDisplay,
        DisplayPreference previousPreference,
        MonitorReplacementProfile rollbackProfile,
        IReadOnlyList<OwnedDisplaySnapshot> otherDisplaySnapshots)
    {
        if (_displayController == null)
        {
            throw new InvalidOperationException(
                "ScreenBridge 顯示驅動控制器已關閉。");
        }
        string[] otherOwnedMonitorDevicePaths =
            _ownedMonitorDevicePaths
                .Where(entry => entry.Key != monitorIndex)
                .Select(entry => entry.Value)
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .ToArray();
        _displayController.ReplaceMonitor(
            monitorIndex,
            rollbackProfile.NativeWidth,
            rollbackProfile.NativeHeight,
            rollbackProfile.PhysicalWidthMm,
            rollbackProfile.PhysicalHeightMm);
        DisplayInfo restored =
            await _layout.WaitForScreenBridgeReplacementAsync(
                CancellationToken.None,
                otherOwnedMonitorDevicePaths,
                rollbackProfile.NativeWidth,
                rollbackProfile.NativeHeight,
                previousDisplay.RefreshRate);
        _ownedMonitorDevicePaths[monitorIndex] =
            restored.MonitorDevicePath;
        RebindOwnedDisplays(_layout.GetActiveDisplays());
        await RestoreOwnedDisplaySnapshotsAsync(
            otherDisplaySnapshots);
        RebindOwnedDisplays(_layout.GetActiveDisplays());

        restored = _layout.FindDisplayByMonitorDevicePath(
                restored.MonitorDevicePath)
            ?? throw new InvalidOperationException(
                "Windows 沒有保留還原後的 ScreenBridge 顯示器。");
        var previousMode = previousPreference with
        {
            Width = previousDisplay.Width,
            Height = previousDisplay.Height,
            Fps = previousDisplay.RefreshRate,
        };
        await EnsureDisplayModeAvailableAsync(
            restored.DeviceName,
            previousMode);
        restored = _layout.RestoreDisplayState(
            restored.DeviceName,
            previousDisplay.Width,
            previousDisplay.Height,
            previousDisplay.RefreshRate,
            previousDisplay.X,
            previousDisplay.Y,
            previousDisplay.Orientation,
            previousDisplay.FixedOutput);
        await Task.Delay(450);
        RebindOwnedDisplays(_layout.GetActiveDisplays());
        string activeDeviceName =
            _layout.FindDisplayByMonitorDevicePath(
                restored.MonitorDevicePath)
            ?.DeviceName
            ?? throw new InvalidOperationException(
                "Windows 在還原設定後移除了 ScreenBridge 顯示器。");
        _preferences[activeDeviceName] = previousPreference;
        _settingsDisplayDeviceName = activeDeviceName;
    }

    private async Task ApplyDisplaySettingsAsync(
        string deviceName,
        DisplayPreference requested,
        bool startStreamWhenStopped = false)
    {
        int? knownMonitorIndex =
            _ownedMonitorIndices.TryGetValue(
                deviceName,
                out int existingMonitorIndex)
                ? existingMonitorIndex
                : null;
        IReadOnlyList<DisplayInfo> displays =
            _layout.GetActiveDisplays();
        RebindOwnedDisplays(displays);
        if (knownMonitorIndex == null
            && _ownedMonitorIndices.TryGetValue(
                deviceName,
                out int reboundMonitorIndex))
        {
            knownMonitorIndex = reboundMonitorIndex;
        }
        DisplayInfo? current = knownMonitorIndex is int ownedIndex
            ? FindOwnedDisplay(displays, ownedIndex)
            : null;
        if (current == null)
        {
            throw new InvalidOperationException(
                "Windows 找不到選取的 ScreenBridge 顯示器。");
        }
        deviceName = current.DeviceName;
        _settingsDisplayDeviceName = deviceName;

        DisplayPreference previousPreference = EnsurePreference(current);
        bool restartStream = HasActiveStream(deviceName);
        bool shouldStartStream =
            restartStream || startStreamWhenStopped;
        string activeDeviceName = deviceName;
        string activeMonitorDevicePath =
            current.MonitorDevicePath;

        _busy = true;
        UpdateActionStates();
        try
        {
            if (shouldStartStream
                && string.IsNullOrWhiteSpace(
                    requested.DeviceSerial))
            {
                throw new InvalidOperationException(
                    "請先選擇要接收這個螢幕的 Android 裝置。");
            }
            if (!string.IsNullOrWhiteSpace(
                    requested.DeviceSerial))
            {
                EnsureDeviceAssignmentAvailable(
                    deviceName,
                    requested.DeviceSerial);
            }
            requested = ClampPreferenceRefreshRate(requested);

            bool deviceChanged =
                !GetDeviceAssignmentKey(
                    previousPreference.DeviceSerial).Equals(
                    GetDeviceAssignmentKey(
                        requested.DeviceSerial),
                    StringComparison.OrdinalIgnoreCase);
            bool modeChanged =
                current.Width != requested.Width
                || current.Height != requested.Height
                || current.RefreshRate != requested.Fps;
            bool modeAvailable =
                IsDisplayModeAvailable(deviceName, requested);
            bool requiresReplacement =
                deviceChanged
                    && !string.IsNullOrWhiteSpace(
                        requested.DeviceSerial)
                || requested.IsNative && !modeAvailable;

            int monitorIndex = -1;
            MonitorReplacementProfile? replacementProfile = null;
            MonitorReplacementProfile? rollbackProfile = null;
            IReadOnlyList<OwnedDisplaySnapshot>
                otherDisplaySnapshots =
                    Array.Empty<OwnedDisplaySnapshot>();
            if (requiresReplacement)
            {
                if (!_ownedMonitorIndices.TryGetValue(
                        deviceName,
                        out monitorIndex))
                {
                    throw new InvalidOperationException(
                        "無法識別這個虛擬螢幕的驅動插槽。"
                            + "請移除後重新新增螢幕。");
                }
                CaptureDisplaySettings(deviceName);
                SavedDisplaySettings? previousSettings =
                    _displaySettingsStore.Find(monitorIndex);
                replacementProfile =
                    await CreateMonitorReplacementProfileAsync(
                        requested,
                        previousSettings,
                        deviceChanged);
                rollbackProfile =
                    CreateMonitorRollbackProfile(
                        current,
                        previousPreference,
                        previousSettings);
                otherDisplaySnapshots =
                    CaptureOwnedDisplaySnapshots(monitorIndex);
            }
            else if (modeChanged)
            {
                await EnsureDisplayModeAvailableAsync(
                    deviceName,
                    requested);
            }
            if (restartStream)
            {
                await StopStreamingAsync(deviceName);
            }

            if (requiresReplacement)
            {
                SetStreamStatus(
                    StreamStatusKind.Busy,
                    LocalizationManager.Text(
                        "正在切換 Android 顯示器…",
                        "Switching the Android display…"));
                activeDeviceName = await ReplaceOwnedDisplayAsync(
                    monitorIndex,
                    current,
                    previousPreference,
                    requested,
                    replacementProfile!,
                    rollbackProfile!,
                    otherDisplaySnapshots);
                activeMonitorDevicePath =
                    _ownedMonitorDevicePaths[monitorIndex];
            }
            else
            {
                _preferences[activeDeviceName] = requested;
                if (modeChanged)
                {
                    SetStreamStatus(
                    StreamStatusKind.Busy,
                    LocalizationManager.Text(
                        "正在套用顯示模式…",
                        "Applying the display mode…"));
                    current = _layout.SetDisplayMode(
                        activeDeviceName,
                        requested.Width,
                        requested.Height,
                        requested.Fps);
                    activeMonitorDevicePath =
                        current.MonitorDevicePath;
                    await Task.Delay(400);
                }
            }

            RefreshDisplayTopology();
            activeDeviceName =
                _layout.FindDisplayByMonitorDevicePath(
                    activeMonitorDevicePath)
                ?.DeviceName
                ?? throw new InvalidOperationException(
                    "Windows 在套用設定後未保留選取的 "
                    + "ScreenBridge 顯示器。");
            CaptureDisplaySettings(activeDeviceName);
            if (shouldStartStream)
            {
                await StartStreamingAsync(
                    activeDeviceName,
                    requested);
            }
            PopulateSettingsPanel();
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
            RefreshDisplayTopology();
            MessageBox.Show(
                this,
                error.Message,
                "無法套用顯示設定",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _busy = false;
            UpdateActionStates();
        }
    }

    private DisplayPreference? ReadSettingsPanel()
    {
        if (ResolutionComboBox.SelectedItem is not ResolutionChoice resolution
            || FpsComboBox.SelectedItem is not int fps
            || BitrateComboBox.SelectedItem is not int bitrate
            || CodecComboBox.SelectedItem is not CodecChoice codec)
        {
            MessageBox.Show(
                this,
                "請選擇解析度、FPS 與串流頻寬。",
                "顯示設定不完整",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return null;
        }
        string serial =
            (DeviceComboBox.SelectedItem as AdbDeviceInfo)?.Serial
            ?? string.Empty;
        return new DisplayPreference(
            resolution.Width,
            resolution.Height,
            fps,
            bitrate,
            serial,
            resolution.IsNative,
            TouchEnabledCheckBox.IsChecked == true,
            codec.Id);
    }

    /// <summary>
    /// The display the settings panel is editing, after refreshing the
    /// owned-monitor bindings. Null when it is gone or was never ours.
    /// </summary>
    private DisplayInfo? GetSettingsDisplay()
    {
        IReadOnlyList<DisplayInfo> displays = CurrentDisplays();
        RebindOwnedDisplays(displays);
        return _settingsDisplayDeviceName != null
            && _ownedMonitorIndices.TryGetValue(
                _settingsDisplayDeviceName,
                out int monitorIndex)
                ? FindOwnedDisplay(displays, monitorIndex)
                : null;
    }
}
