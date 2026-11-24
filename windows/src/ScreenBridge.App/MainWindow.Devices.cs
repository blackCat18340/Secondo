using System.Text.RegularExpressions;

namespace ScreenBridge.App;

/// <summary>
/// Discovering Android devices over USB and Wi-Fi, reading their display characteristics, and tracking which device is assigned where.
/// </summary>
public partial class MainWindow
{
    private async Task RefreshConnectedDevicesAsync()
    {
        if (_refreshingDevices || _closing)
        {
            return;
        }
        _refreshingDevices = true;
        try
        {
            await RefreshNetworkDeviceStatusAsync();
            IReadOnlyList<NetworkDeviceInfo> networkDevices =
                GetCachedNetworkDevices(DateTime.UtcNow);
            string adb = ToolLocator.FindAdb();
            var adbClient = new AdbClient(adb);
            bool allowDaemonRestart = !_streamProcesses.Values.Any(
                state => state.IsRunning);
            IReadOnlyList<AdbDeviceDescriptor> detected =
                await adbClient.ListDevicesAsync(
                    TimeSpan.FromSeconds(25),
                    allowDaemonRestart,
                    CancellationToken.None);

            AdbDeviceDescriptor[] offline = detected
                .Where(device => device.State.Equals(
                    "offline",
                    StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (offline.Length > 0)
            {
                Task[] recoveryTasks = offline
                    .Select(async device =>
                    {
                        try
                        {
                            var deviceClient = new AdbClient(
                                adb,
                                device.Serial);
                            await deviceClient.WaitForDeviceAsync(
                                TimeSpan.FromSeconds(4),
                                allowDaemonRestart: false,
                                CancellationToken.None);
                        }
                        catch (IOException)
                        {
                        }
                        catch (TimeoutException)
                        {
                        }
                    })
                    .ToArray();
                await Task.WhenAll(recoveryTasks);
                detected = await adbClient.ListDevicesAsync(
                    TimeSpan.FromSeconds(5),
                    allowDaemonRestart: false,
                    CancellationToken.None);
            }

            AdbDeviceInfo[] devices = detected
                .Where(device => device.State.Equals(
                    "device",
                    StringComparison.OrdinalIgnoreCase))
                .Where(device =>
                    !device.Serial.StartsWith(
                        "emulator-",
                        StringComparison.OrdinalIgnoreCase)
                    && !device.Serial.Contains(
                        "_adb-tls-connect",
                        StringComparison.OrdinalIgnoreCase))
                .Select(device => new AdbDeviceInfo(
                    device.Serial,
                    device.Model))
                .ToArray();
            devices = await PopulateDisplayMetricsAsync(
                adb,
                devices);
            networkDevices =
                GetCachedNetworkDevices(DateTime.UtcNow);
            devices = await PopulatePhysicalDeviceIdsAsync(
                adb,
                devices,
                networkDevices);
            await MaintainUsbApplicationsAsync(adb, devices);
            devices = devices
                .Concat(networkDevices.Select(device =>
                    CreateNetworkDevice(device)))
                .Select(device =>
                {
                    string deviceKey =
                        GetDeviceAssignmentKey(device);
                    bool locallyStreaming =
                        _streamProcesses.Values.Any(state =>
                            state.IsRunning
                            && state.DeviceAssignmentKey.Equals(
                                deviceKey,
                                StringComparison.OrdinalIgnoreCase));
                    return locallyStreaming
                        ? device with
                        {
                            IsStreaming = true,
                        }
                        : device;
                })
                .ToArray();
            devices = NormalizePhysicalDeviceNames(devices);
            bool changed = !_adbDevices.SequenceEqual(devices);
            _adbDevices = devices;

            bool unauthorized = detected.Any(device =>
                device.State.Equals(
                    "unauthorized",
                    StringComparison.OrdinalIgnoreCase));
            bool reconnecting = detected.Any(device =>
                device.State.Equals(
                    "offline",
                    StringComparison.OrdinalIgnoreCase));
            _deviceStatus = devices.Length > 0
                ? DeviceStatusKind.Connected
                : unauthorized
                    ? DeviceStatusKind.Unauthorized
                    : reconnecting
                        ? DeviceStatusKind.Reconnecting
                        : DeviceStatusKind.Waiting;
            UpdateDeviceStatus();

            foreach (string key in _preferences.Keys.ToArray())
            {
                DisplayPreference preference = _preferences[key];
                if (string.IsNullOrWhiteSpace(
                        preference.DeviceSerial))
                {
                    continue;
                }
                _preferences[key] =
                    ClampPreferenceRefreshRate(preference);
            }
            if (changed && _settingsDisplayDeviceName != null)
            {
                IReadOnlyList<DisplayInfo> activeDisplays =
                    _layout.GetActiveDisplays();
                RebindOwnedDisplays(activeDisplays);
                _displays = activeDisplays;
                DisplayInfo? display = null;
                if (_settingsDisplayDeviceName != null
                    && _ownedMonitorIndices.TryGetValue(
                        _settingsDisplayDeviceName,
                        out int monitorIndex))
                {
                    display = FindOwnedDisplay(
                        activeDisplays,
                        monitorIndex);
                }
                if (display == null)
                {
                    CloseSettingsPanel();
                }
                else
                {
                    DisplayPreference preference =
                        EnsurePreference(display);
                    ResolutionChoice? selectedResolution =
                        ResolutionComboBox.SelectedItem
                            as ResolutionChoice;
                    int selectedFps =
                        FpsComboBox.SelectedItem is int fps
                            ? fps
                            : preference.Fps;
                    string preferredSerial =
                        (DeviceComboBox.SelectedItem
                            as AdbDeviceInfo)?.Serial
                        ?? preference.DeviceSerial;
                    string previousSelectedSerial = preferredSerial;
                    _updatingSettings = true;
                    try
                    {
                        PopulateDeviceChoices(preferredSerial);
                        AdbDeviceInfo? selectedDevice =
                            DeviceComboBox.SelectedItem
                                as AdbDeviceInfo;
                        if (selectedDevice != null)
                        {
                            bool selectedDeviceChanged =
                                !string.Equals(
                                    previousSelectedSerial,
                                    selectedDevice.Serial,
                                    StringComparison.OrdinalIgnoreCase);
                            bool resetNativeResolution =
                                selectedDeviceChanged
                                && (selectedResolution?.IsNative == true
                                    || preference.IsNative);
                            PopulateResolutionChoices(
                                display,
                                preference,
                                resetNativeResolution
                                    ? null
                                    : selectedResolution);
                            PopulateFpsChoices(
                                selectedDeviceChanged
                                    ? GetPreferredDeviceRefreshRate(
                                        selectedDevice,
                                        preference.Fps)
                                    : selectedFps);
                        }
                    }
                    finally
                    {
                        _updatingSettings = false;
                    }
                }
            }
            if (changed && _draggedCard == null)
            {
                RenderDisplayTopology();
            }
            // Whichever panel is open is the one looking at the list, so it
            // is the one that has to be rebuilt. The deck was; the touchpad
            // was not, so its refresh button changed nothing on screen.
            if (changed && _settingsMode == SettingsPanelMode.VirtualDeck)
            {
                PopulateVirtualDeckSettingsPanel();
            }
            if (changed && _settingsMode == SettingsPanelMode.Touchpad)
            {
                PopulateTouchpadSettingsPanel();
            }
            UpdateVirtualDeckCard();
            UpdateActionStates();
        }
        catch (FileNotFoundException)
        {
            _deviceStatus = DeviceStatusKind.IncompleteInstallation;
            UpdateDeviceStatus();
        }
        catch (Exception)
        {
            _deviceStatus = _adbDevices.Count > 0
                ? DeviceStatusKind.Reconfirming
                : DeviceStatusKind.Recovering;
            UpdateDeviceStatus();
        }
        finally
        {
            _refreshingDevices = false;
        }

        // Auto-start has to run off the device sweep; otherwise it only ever
        // fires right after Apply and never when the panel device appears.
        await TryAutoStartMediaPanelsAsync();
    }

    private async Task MaintainUsbApplicationsAsync(
        string adb,
        IReadOnlyList<AdbDeviceInfo> devices)
    {
        HashSet<string> connectedSerials = devices
            .Select(device => device.Serial)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string serial in _nextUsbUpdateCheckUtc.Keys
                     .Where(serial => !connectedSerials.Contains(serial))
                     .ToArray())
        {
            _nextUsbUpdateCheckUtc.Remove(serial);
        }

        DateTime now = DateTime.UtcNow;
        foreach (AdbDeviceInfo device in devices)
        {
            if (_closing
                || IsDeviceInUse(device)
                || (_nextUsbUpdateCheckUtc.TryGetValue(
                        device.Serial,
                        out DateTime nextCheck)
                    && now < nextCheck))
            {
                continue;
            }

            _nextUsbUpdateCheckUtc[device.Serial] =
                now.Add(UsbUpdateRetryInterval);
            var service = new AndroidPairingService(
                adb,
                device.Serial,
                allowDaemonRestart: false);
            try
            {
                int? installedVersion =
                    await service.GetInstalledVersionCodeAsync(
                        CancellationToken.None);
                bool remembered =
                    _pairingStore.Find(device.Serial) != null;
                if (installedVersion == null && !remembered)
                {
                    _nextUsbUpdateCheckUtc[device.Serial] =
                        DateTime.MaxValue;
                    continue;
                }
                if (installedVersion is int versionCode
                    && versionCode
                        >= AndroidPairingService.PackagedVersionCode)
                {
                    _nextUsbUpdateCheckUtc[device.Serial] =
                        DateTime.MaxValue;
                    continue;
                }

                _deviceStatus = DeviceStatusKind.Updating;
                UpdateDeviceStatus();
                await InstallCurrentUsbApplicationAsync(
                    device,
                    service,
                    restartApplication: true,
                    CancellationToken.None);
            }
            catch (Exception error) when (
                error is IOException
                or InvalidDataException
                or TimeoutException
                or UnauthorizedAccessException)
            {
                _nextUsbUpdateCheckUtc[device.Serial] =
                    DateTime.UtcNow.Add(UsbUpdateRetryInterval);
                DiagnosticLog.Error(
                    "UsbAndroidUpdateFailed",
                    $"The Android app on '{device.Model}' could not be updated.",
                    error,
                    CreateUsbUpdateLogContext(device));
            }
        }
    }

    private async Task InstallCurrentUsbApplicationAsync(
        AdbDeviceInfo device,
        AndroidPairingService service,
        bool restartApplication,
        CancellationToken cancellationToken)
    {
        DiagnosticLog.Info(
            "UsbAndroidUpdateStarting",
            $"Updating the Android app on '{device.Model}' to "
                + $"{AndroidPairingService.PackagedVersionName}.",
            CreateUsbUpdateLogContext(device));
        await service.InstallAsync(
            ToolLocator.FindAndroidApk(),
            cancellationToken);
        int? updatedVersion =
            await service.GetInstalledVersionCodeAsync(cancellationToken);
        if (updatedVersion is not int actualVersion
            || actualVersion < AndroidPairingService.PackagedVersionCode)
        {
            throw new IOException(
                LocalizationManager.Text(
                    "ADB 回報更新完成，但 Android ScreenBridge "
                        + "版本仍未更新。",
                    "ADB reported a successful update, but the Android ScreenBridge version did not change."));
        }
        if (restartApplication)
        {
            await service.RestartApplicationAsync(cancellationToken);
        }
        _nextUsbUpdateCheckUtc[device.Serial] = DateTime.MaxValue;
        DiagnosticLog.Info(
            "UsbAndroidUpdateCompleted",
            $"The Android app on '{device.Model}' is now "
                + $"{AndroidPairingService.PackagedVersionName}.",
            CreateUsbUpdateLogContext(device));
    }

    private bool IsDeviceInUse(AdbDeviceInfo device)
    {
        string deviceKey = GetDeviceAssignmentKey(device);
        return _streamProcesses.Values.Any(state =>
            state.IsRunning
            && (state.DeviceSerial.Equals(
                    device.Serial,
                    StringComparison.OrdinalIgnoreCase)
                || state.DeviceAssignmentKey.Equals(
                    deviceKey,
                    StringComparison.OrdinalIgnoreCase)));
    }

    private static DiagnosticLogContext CreateUsbUpdateLogContext(
        AdbDeviceInfo device)
    {
        return new DiagnosticLogContext
        {
            DeviceIdHash = DiagnosticLog.HashIdentifier(device.Serial),
            Transport = "usb",
        };
    }

    private static DiagnosticLogContext CreateNetworkUpdateLogContext(
        AdbDeviceInfo device)
    {
        return new DiagnosticLogContext
        {
            DeviceIdHash = DiagnosticLog.HashIdentifier(device.Serial),
            Transport = "Wi-Fi",
        };
    }

    /// <summary>
    /// Forgets what discovery last said about a device, so the next sweep
    /// reads its real state instead of a stale record.
    /// </summary>
    private void InvalidateNetworkDevice(AdbDeviceInfo device)
    {
        _networkDeviceCache.Remove(NetworkDeviceIdOf(device));
    }

    private async Task RefreshNetworkDeviceStatusAsync()
    {
        if (_refreshingNetworkStatus || _closing)
        {
            return;
        }
        _refreshingNetworkStatus = true;
        try
        {
            IReadOnlyList<NetworkDeviceInfo> discovered =
                await NetworkDeviceDiscovery.DiscoverAsync(
                    TimeSpan.FromMilliseconds(700),
                    CancellationToken.None);
            DateTime now = DateTime.UtcNow;
            UpdateNetworkDeviceCache(discovered, now);
            ApplyCachedNetworkDevices(now);
        }
        catch (Exception)
        {
            ApplyCachedNetworkDevices(DateTime.UtcNow);
        }
        finally
        {
            _refreshingNetworkStatus = false;
        }
    }

    private void UpdateNetworkDeviceCache(
        IReadOnlyList<NetworkDeviceInfo> devices,
        DateTime observedAt)
    {
        var observedDeviceIds = new HashSet<string>(
            devices.Select(device => device.DeviceId),
            StringComparer.OrdinalIgnoreCase);
        foreach (NetworkDeviceInfo device in devices)
        {
            _networkDeviceCache[device.DeviceId] =
                new NetworkDeviceSnapshot(device, observedAt);
        }
        foreach (string deviceId in _networkDeviceCache.Keys.ToArray())
        {
            NetworkDeviceSnapshot snapshot =
                _networkDeviceCache[deviceId];
            if (!observedDeviceIds.Contains(deviceId)
                && snapshot.Device.IsStreaming)
            {
                _networkDeviceCache[deviceId] = snapshot with
                {
                    Device = snapshot.Device with
                    {
                        IsStreaming = false,
                    },
                };
            }
        }
        foreach (string deviceId in _networkDeviceCache
                     .Where(entry =>
                         observedAt - entry.Value.LastSeen
                             > TimeSpan.FromSeconds(15))
                     .Select(entry => entry.Key)
                     .ToArray())
        {
            _networkDeviceCache.Remove(deviceId);
        }
    }

    private NetworkDeviceInfo[] GetCachedNetworkDevices(DateTime now)
    {
        UpdateNetworkDeviceCache(
            Array.Empty<NetworkDeviceInfo>(),
            now);
        return _networkDeviceCache.Values
            .Select(snapshot => snapshot.Device)
            .OrderBy(
                device => device.DeviceName,
                StringComparer.CurrentCulture)
            .ThenBy(
                device => device.DeviceId,
                StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private void ApplyCachedNetworkDevices(DateTime now)
    {
        NetworkDeviceInfo[] networkDevices =
            GetCachedNetworkDevices(now);
        var remoteStreamingKeys = new HashSet<string>(
            networkDevices
                .Where(device => device.IsStreaming)
                .Select(device =>
                    CreatePhysicalDeviceKey(device.DeviceId)),
            StringComparer.OrdinalIgnoreCase);
        var localStreamingKeys = new HashSet<string>(
            _streamProcesses.Values
                .Where(state => state.IsRunning)
                .Select(state => state.DeviceAssignmentKey),
            StringComparer.OrdinalIgnoreCase);

        AdbDeviceInfo[] devices = _adbDevices
            .Where(device => device.IsUsb)
            .Concat(networkDevices.Select(CreateNetworkDevice))
            .Select(device =>
            {
                string deviceKey = GetDeviceAssignmentKey(device);
                return device with
                {
                    IsStreaming =
                        remoteStreamingKeys.Contains(deviceKey)
                        || localStreamingKeys.Contains(deviceKey),
                };
            })
            .ToArray();
        devices = NormalizePhysicalDeviceNames(devices);
        if (_adbDevices.SequenceEqual(devices))
        {
            return;
        }

        _adbDevices = devices;
        if (devices.Length > 0)
        {
            _deviceStatus = DeviceStatusKind.Connected;
            UpdateDeviceStatus();
        }
        RefreshOpenDeviceChoices();
        UpdateActionStates();
    }

    private AdbDeviceInfo CreateNetworkDevice(
        NetworkDeviceInfo device)
    {
        // A device that refused an update because it already has this build
        // knows its own version better than its broadcast does. Older builds
        // advertise nothing useful here, so without this the prompt returns
        // every sweep no matter how many times it is answered.
        int versionCode = _devicesKnownCurrent.Contains(device.DeviceId)
            ? Math.Max(
                device.AppVersionCode,
                AndroidPairingService.PackagedVersionCode)
            : device.AppVersionCode;
        return new AdbDeviceInfo(
            $"network:{device.DeviceId}",
            device.DeviceName,
            device.NativeWidth,
            device.NativeHeight,
            device.PhysicalWidthMm,
            device.PhysicalHeightMm,
            device.MaximumRefreshRate,
            DeviceTransport.Network,
            device.Address,
            device.ControlPort,
            device.DeviceId,
            versionCode,
            device.AppVersionName,
            device.NetworkUpdateVersion,
            device.VirtualDeckProtocolVersion,
            device.IsStreaming) { Platform = device.Platform };
    }

    /// <summary>
    /// Records that a device told us it already runs this build, so the
    /// update prompt stops coming back for it.
    /// </summary>
    private void MarkDeviceCurrent(AdbDeviceInfo device)
    {
        _devicesKnownCurrent.Add(NetworkDeviceIdOf(device));
        InvalidateNetworkDevice(device);
    }

    private static string NetworkDeviceIdOf(AdbDeviceInfo device)
    {
        return device.Serial.StartsWith(
            "network:",
            StringComparison.OrdinalIgnoreCase)
            ? device.Serial["network:".Length..]
            : device.Serial;
    }

    private async Task<AdbDeviceInfo[]>
        PopulateDisplayMetricsAsync(
            string adb,
            IReadOnlyList<AdbDeviceInfo> devices)
    {
        Task<AdbDeviceInfo>[] tasks = devices
            .Select(async device =>
            {
                AdbDeviceInfo? cached = _adbDevices
                    .FirstOrDefault(existing =>
                        existing.Serial.Equals(
                            device.Serial,
                            StringComparison.OrdinalIgnoreCase)
                        && existing.HasNativeResolution
                        && existing.HasPhysicalSize
                        && existing.HasMaximumRefreshRate);
                if (cached != null)
                {
                    return device with
                    {
                        NativeWidth = cached.NativeWidth,
                        NativeHeight = cached.NativeHeight,
                        PhysicalWidthMm = cached.PhysicalWidthMm,
                        PhysicalHeightMm = cached.PhysicalHeightMm,
                        MaximumRefreshRate =
                            cached.MaximumRefreshRate,
                        PhysicalDeviceId =
                            cached.PhysicalDeviceId,
                    };
                }
                return await ReadDisplayMetricsAsync(
                    adb,
                    device);
            })
            .ToArray();
        return await Task.WhenAll(tasks);
    }

    private async Task<AdbDeviceInfo[]>
        PopulatePhysicalDeviceIdsAsync(
            string adb,
            IReadOnlyList<AdbDeviceInfo> usbDevices,
            IReadOnlyList<NetworkDeviceInfo> networkDevices)
    {
        Task<AdbDeviceInfo>[] tasks = usbDevices
            .Select(async device =>
            {
                string rememberedDeviceId =
                    _pairingStore.Find(device.Serial)?.DeviceId
                    ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(rememberedDeviceId))
                {
                    return device with
                    {
                        PhysicalDeviceId = rememberedDeviceId,
                    };
                }
                if (networkDevices.Count == 0)
                {
                    return device;
                }

                IReadOnlySet<string> addresses =
                    await ReadDeviceIpv4AddressesAsync(
                        adb,
                        device.Serial);
                NetworkDeviceInfo? matchingDevice =
                    networkDevices.FirstOrDefault(candidate =>
                        addresses.Contains(candidate.Address));
                return matchingDevice == null
                    ? device
                    : device with
                    {
                        PhysicalDeviceId = matchingDevice.DeviceId,
                    };
            })
            .ToArray();
        return await Task.WhenAll(tasks);
    }

    private AdbDeviceInfo[] NormalizePhysicalDeviceNames(
        IReadOnlyList<AdbDeviceInfo> devices)
    {
        var names = new Dictionary<string, string>(
            StringComparer.OrdinalIgnoreCase);
        foreach (IGrouping<string, AdbDeviceInfo> group in
                 devices.GroupBy(
                     GetDeviceAssignmentKey,
                     StringComparer.OrdinalIgnoreCase))
        {
            AdbDeviceInfo[] connections = group.ToArray();
            string name = connections
                .FirstOrDefault(device => !device.IsUsb)
                ?.Model
                ?? string.Empty;
            TrustedAndroidDevice? remembered = connections
                .Select(device => _pairingStore.Find(device.Serial))
                .FirstOrDefault(device => device != null);
            string physicalDeviceId = connections
                .Select(device => device.PhysicalDeviceId)
                .FirstOrDefault(deviceId =>
                    !string.IsNullOrWhiteSpace(deviceId))
                ?? string.Empty;
            remembered ??= string.IsNullOrWhiteSpace(physicalDeviceId)
                ? null
                : _pairingStore.FindByDeviceId(physicalDeviceId);
            if (string.IsNullOrWhiteSpace(name))
            {
                name = remembered?.DeviceName ?? string.Empty;
            }
            if (string.IsNullOrWhiteSpace(name))
            {
                name = connections[0].Model;
            }
            names[group.Key] = name;
        }
        return devices
            .Select(device => device with
            {
                Model = names[GetDeviceAssignmentKey(device)],
                IsStreaming = devices
                    .Where(candidate =>
                        GetDeviceAssignmentKey(candidate).Equals(
                            GetDeviceAssignmentKey(device),
                            StringComparison.OrdinalIgnoreCase))
                    .Any(candidate => candidate.IsStreaming),
            })
            .ToArray();
    }

    private void SetDeviceStreamingState(
        string deviceKey,
        bool isStreaming)
    {
        if (string.IsNullOrWhiteSpace(deviceKey))
        {
            return;
        }

        _adbDevices = _adbDevices
            .Select(device =>
                GetDeviceAssignmentKey(device).Equals(
                    deviceKey,
                    StringComparison.OrdinalIgnoreCase)
                    ? device with
                    {
                        IsStreaming = isStreaming,
                    }
                    : device)
            .ToArray();

        foreach (string deviceId in _networkDeviceCache.Keys.ToArray())
        {
            NetworkDeviceSnapshot snapshot =
                _networkDeviceCache[deviceId];
            if (!CreatePhysicalDeviceKey(deviceId).Equals(
                    deviceKey,
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            _networkDeviceCache[deviceId] = snapshot with
            {
                Device = snapshot.Device with
                {
                    IsStreaming = isStreaming,
                },
            };
        }

        RefreshOpenDeviceChoices();
    }

    private void RefreshOpenDeviceChoices()
    {
        if (_settingsDisplayDeviceName == null)
        {
            return;
        }
        string preferredSerial =
            (DeviceComboBox.SelectedItem as AdbDeviceInfo)?.Serial
            ?? _preferences.GetValueOrDefault(
                _settingsDisplayDeviceName)?.DeviceSerial
            ?? string.Empty;
        _updatingSettings = true;
        try
        {
            PopulateDeviceChoices(preferredSerial);
        }
        finally
        {
            _updatingSettings = false;
        }
    }

    private static async Task<IReadOnlySet<string>>
        ReadDeviceIpv4AddressesAsync(
            string adb,
            string serial)
    {
        var addresses = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);
        try
        {
            var adbClient = new AdbClient(adb, serial);
            AdbCommandResult result =
                await adbClient.ExecuteDeviceAsync(
                    TimeSpan.FromSeconds(6),
                    allowDaemonRestart: false,
                    CancellationToken.None,
                    "shell",
                    "ip",
                    "-o",
                    "-4",
                    "addr",
                    "show");
            if (!result.Succeeded)
            {
                return addresses;
            }
            foreach (Match match in Regex.Matches(
                         result.Output,
                         @"\binet\s+((?:\d{1,3}\.){3}\d{1,3})/",
                         RegexOptions.IgnoreCase
                             | RegexOptions.CultureInvariant))
            {
                addresses.Add(match.Groups[1].Value);
            }
        }
        catch (InvalidOperationException)
        {
        }
        catch (IOException)
        {
        }
        catch (SystemException)
        {
        }
        return addresses;
    }

    private static async Task<AdbDeviceInfo>
        ReadDisplayMetricsAsync(
            string adb,
            AdbDeviceInfo device)
    {
        try
        {
            var adbClient = new AdbClient(adb, device.Serial);
            AdbCommandResult result =
                await adbClient.ExecuteDeviceAsync(
                    TimeSpan.FromSeconds(6),
                    allowDaemonRestart: false,
                    CancellationToken.None,
                    "shell",
                    "wm",
                    "size");
            if (!result.Succeeded)
            {
                return device;
            }
            Match match = Regex.Match(
                result.Output,
                @"Physical size:\s*(\d+)\s*x\s*(\d+)",
                RegexOptions.IgnoreCase
                    | RegexOptions.CultureInvariant);
            if (!match.Success
                || !int.TryParse(
                    match.Groups[1].Value,
                    out int width)
                || !int.TryParse(
                    match.Groups[2].Value,
                    out int height)
                || width <= 0
                || height <= 0)
            {
                return device;
            }
            (
                int physicalWidthMm,
                int physicalHeightMm,
                int maximumRefreshRate) =
                await ReadDisplayCharacteristicsAsync(
                    adbClient,
                    width,
                    height);
            return device with
            {
                NativeWidth = width,
                NativeHeight = height,
                PhysicalWidthMm = physicalWidthMm,
                PhysicalHeightMm = physicalHeightMm,
                MaximumRefreshRate = maximumRefreshRate,
            };
        }
        catch (InvalidOperationException)
        {
            return device;
        }
        catch (IOException)
        {
            return device;
        }
        catch (SystemException)
        {
            return device;
        }
    }

    private static async Task<(
        int WidthMm,
        int HeightMm,
        int MaximumRefreshRate)>
        ReadDisplayCharacteristicsAsync(
            AdbClient adbClient,
            int widthPixels,
            int heightPixels)
    {
        AdbCommandResult result =
            await adbClient.ExecuteDeviceAsync(
                TimeSpan.FromSeconds(6),
                allowDaemonRestart: false,
                CancellationToken.None,
                "shell",
                "dumpsys",
                "display");
        if (!result.Succeeded)
        {
            return (0, 0, 0);
        }

        int maximumRefreshRate = ReadMaximumRefreshRate(
            result.Output,
            widthPixels,
            heightPixels);
        MatchCollection modes = Regex.Matches(
            result.Output,
            @"DisplayMode\{[^\r\n}]*\bwidth=(\d+),\s*"
                + @"height=(\d+),\s*xDpi=([0-9]+(?:\.[0-9]+)?),\s*"
                + @"yDpi=([0-9]+(?:\.[0-9]+)?)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        foreach (Match mode in modes)
        {
            if (int.TryParse(mode.Groups[1].Value, out int modeWidth)
                && int.TryParse(mode.Groups[2].Value, out int modeHeight)
                && modeWidth == widthPixels
                && modeHeight == heightPixels)
            {
                (int WidthMm, int HeightMm) size =
                    CalculatePhysicalSize(
                        widthPixels,
                        heightPixels,
                        mode.Groups[3].Value,
                        mode.Groups[4].Value);
                if (size.WidthMm > 0)
                {
                    return (
                        size.WidthMm,
                        size.HeightMm,
                        maximumRefreshRate);
                }
            }
        }

        Match deviceInfo = Regex.Match(
            result.Output,
            $@"DisplayDeviceInfo\{{[^\r\n]*?\b{widthPixels}\s*x\s*"
                + $@"{heightPixels}\b[^\r\n]*?,\s*"
                + @"([0-9]+(?:\.[0-9]+)?)\s*x\s*"
                + @"([0-9]+(?:\.[0-9]+)?)\s*dpi\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        (int WidthMm, int HeightMm) physicalSize =
            deviceInfo.Success
            ? CalculatePhysicalSize(
                widthPixels,
                heightPixels,
                deviceInfo.Groups[1].Value,
                deviceInfo.Groups[2].Value)
            : (0, 0);
        return (
            physicalSize.WidthMm,
            physicalSize.HeightMm,
            maximumRefreshRate);
    }

    private static int ReadMaximumRefreshRate(
        string displayInfo,
        int widthPixels,
        int heightPixels)
    {
        double maximum = 0;
        MatchCollection modes = Regex.Matches(
            displayInfo,
            @"\bwidth=(\d+),\s*height=(\d+),[^\r\n}]*?"
                + @"\b(?:fps|refreshRate|peakRefreshRate)="
                + @"([0-9]+(?:\.[0-9]+)?)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        foreach (Match mode in modes)
        {
            if (!int.TryParse(mode.Groups[1].Value, out int width)
                || !int.TryParse(
                    mode.Groups[2].Value,
                    out int height)
                || !(width == widthPixels
                        && height == heightPixels
                    || width == heightPixels
                        && height == widthPixels)
                || !double.TryParse(
                    mode.Groups[3].Value,
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out double refreshRate)
                || refreshRate is < 20 or > 500)
            {
                continue;
            }
            maximum = Math.Max(maximum, refreshRate);
        }

        if (maximum == 0)
        {
            Match supportedRates = Regex.Match(
                displayInfo,
                @"\bmSupportedRefreshRates=\[([^\]]+)\]",
                RegexOptions.IgnoreCase
                    | RegexOptions.CultureInvariant);
            if (supportedRates.Success)
            {
                foreach (Match rate in Regex.Matches(
                    supportedRates.Groups[1].Value,
                    @"[0-9]+(?:\.[0-9]+)?",
                    RegexOptions.CultureInvariant))
                {
                    if (double.TryParse(
                            rate.Value,
                            NumberStyles.Float,
                            CultureInfo.InvariantCulture,
                            out double refreshRate)
                        && refreshRate is >= 20 and <= 500)
                    {
                        maximum = Math.Max(maximum, refreshRate);
                    }
                }
            }
        }

        return maximum > 0
            ? checked((int)Math.Round(
                maximum,
                MidpointRounding.AwayFromZero))
            : 0;
    }

    private string? FindOtherDisplayAssignedToDevice(
        string displayDeviceName,
        string deviceSerial)
    {
        if (string.IsNullOrWhiteSpace(deviceSerial))
        {
            return null;
        }
        return FindOtherDisplayAssignedToDeviceKey(
            displayDeviceName,
            GetDeviceAssignmentKey(deviceSerial));
    }

    private string? FindOtherDisplayAssignedToDeviceKey(
        string displayDeviceName,
        string deviceKey)
    {
        if (string.IsNullOrWhiteSpace(deviceKey))
        {
            return null;
        }
        foreach (StreamProcessState state in _streamProcesses.Values)
        {
            if (state.IsRunning
                && !state.DisplayDeviceName.Equals(
                    displayDeviceName,
                    StringComparison.OrdinalIgnoreCase)
                && state.DeviceAssignmentKey.Equals(
                    deviceKey,
                    StringComparison.OrdinalIgnoreCase))
            {
                return state.DisplayDeviceName;
            }
        }
        return null;
    }

    private void EnsureDeviceAssignmentAvailable(
        string displayDeviceName,
        string deviceSerial)
    {
        EnsureDeviceAssignmentKeyAvailable(
            displayDeviceName,
            GetDeviceAssignmentKey(deviceSerial));
    }

    private void EnsureDeviceAssignmentKeyAvailable(
        string displayDeviceName,
        string deviceKey)
    {
        bool assignedLocally = _streamProcesses.Values.Any(state =>
            state.IsRunning
            && state.DeviceAssignmentKey.Equals(
                deviceKey,
                StringComparison.OrdinalIgnoreCase));
        bool reportedStreaming = _adbDevices.Any(device =>
            device.IsStreaming
            && GetDeviceAssignmentKey(device).Equals(
                deviceKey,
                StringComparison.OrdinalIgnoreCase));
        if (reportedStreaming && !assignedLocally)
        {
            throw new InvalidOperationException(
                LocalizationManager.Text(
                    "這個 Android 裝置目前正在其他電腦上串流。",
                    "This Android device is currently streaming "
                        + "to another computer."));
        }

        string? assignedDisplay =
            FindOtherDisplayAssignedToDeviceKey(
                displayDeviceName,
                deviceKey);
        if (assignedDisplay != null)
        {
            throw new InvalidOperationException(
                $"選取的 Android 裝置已指定給 {assignedDisplay}。"
                + "每個虛擬螢幕必須使用不同的 Android 裝置。");
        }
    }

    private string GetDeviceAssignmentKey(string deviceSerial)
    {
        if (string.IsNullOrWhiteSpace(deviceSerial))
        {
            return string.Empty;
        }
        AdbDeviceInfo? device = _adbDevices.FirstOrDefault(candidate =>
            candidate.Serial.Equals(
                deviceSerial,
                StringComparison.OrdinalIgnoreCase));
        if (device != null)
        {
            return GetDeviceAssignmentKey(device);
        }

        TrustedAndroidDevice? remembered = _pairingStore.Find(deviceSerial);
        if (!string.IsNullOrWhiteSpace(remembered?.DeviceId))
        {
            return CreatePhysicalDeviceKey(remembered.DeviceId);
        }
        const string networkPrefix = "network:";
        if (deviceSerial.StartsWith(
                networkPrefix,
                StringComparison.OrdinalIgnoreCase))
        {
            return CreatePhysicalDeviceKey(
                deviceSerial[networkPrefix.Length..]);
        }
        return $"connection:{deviceSerial}";
    }

    private string GetDeviceAssignmentKey(AdbDeviceInfo device)
    {
        string physicalDeviceId = device.PhysicalDeviceId;
        if (string.IsNullOrWhiteSpace(physicalDeviceId))
        {
            physicalDeviceId =
                _pairingStore.Find(device.Serial)?.DeviceId
                ?? string.Empty;
        }
        if (string.IsNullOrWhiteSpace(physicalDeviceId)
            && !device.IsUsb
            && device.Serial.StartsWith(
                "network:",
                StringComparison.OrdinalIgnoreCase))
        {
            physicalDeviceId = device.Serial["network:".Length..];
        }
        return string.IsNullOrWhiteSpace(physicalDeviceId)
            ? $"connection:{device.Serial}"
            : CreatePhysicalDeviceKey(physicalDeviceId);
    }

    private static string CreatePhysicalDeviceKey(string deviceId)
    {
        return $"device:{deviceId}";
    }

    private int AllocateAdbPort()
    {
        const int firstStreamPort = 27183;
        var usedPorts = new HashSet<int>(
            _streamProcesses.Values
                .Where(state => state.IsRunning)
                .Select(state => state.AdbPort));
        for (int offset = 0;
             offset <= VirtualDisplayController.MaximumMonitors;
             offset++)
        {
            int candidate = firstStreamPort + offset;
            if (!usedPorts.Contains(candidate))
            {
                return candidate;
            }
        }
        throw new InvalidOperationException(
            "所有 ScreenBridge USB 串流埠都在使用中。");
    }

    /// <summary>
    /// The phones one feature may pick from, on the transport it is set to.
    /// </summary>
    /// <remarks>
    /// The display section has always worked this way: one transport at a
    /// time, the row naming the model and where it is reachable, and a phone
    /// already busy elsewhere left visible but not choosable. The touchpad
    /// and the deck listed USB and Wi-Fi together instead, so the same phone
    /// appeared twice, told apart only by a suffix, and a row that could not
    /// be used was merely faint -- it still took the click.
    ///
    /// Initialization follows the saved device and falls back to an available
    /// transport. Refreshing an explicitly selected transport keeps it, even
    /// when its device list is empty.
    /// </remarks>
    private AdbDeviceInfo[] BuildDeviceChoices(
        string sessionKey,
        string preferredSerial,
        ref DeviceTransport transport,
        bool initializeTransport = true)
    {
        StreamProcessState? active = GetActiveStream(sessionKey);
        AdbDeviceInfo[] available = _adbDevices
            .Select(device =>
            {
                string deviceKey = GetDeviceAssignmentKey(device);
                bool current = active != null
                    && active.DeviceAssignmentKey.Equals(
                        deviceKey,
                        StringComparison.OrdinalIgnoreCase);
                bool usedLocally = _streamProcesses.Values.Any(state =>
                    state.IsRunning
                    && !state.DisplayDeviceName.Equals(
                        sessionKey,
                        StringComparison.OrdinalIgnoreCase)
                    && state.DeviceAssignmentKey.Equals(
                        deviceKey,
                        StringComparison.OrdinalIgnoreCase));
                bool usedElsewhere = device.IsStreaming && !current;
                return device with
                {
                    IsSelectable = current
                        || (device.IsSelectable && !usedLocally && !usedElsewhere),
                };
            })
            .ToArray();

        if (initializeTransport)
        {
            AdbDeviceInfo? assigned = available.FirstOrDefault(
                device => device.IsSelectable
                    && device.Serial.Equals(preferredSerial, StringComparison.OrdinalIgnoreCase));
            if (assigned != null)
            {
                transport = assigned.Transport;
            }
            else
            {
                DeviceTransport current = transport;
                if (!available.Any(device => device.Transport == current))
                {
                    transport = available.FirstOrDefault()?.Transport ?? DeviceTransport.Usb;
                }
            }
        }

        DeviceTransport listed = transport;
        return available
            .Where(device => device.Transport == listed)
            .OrderByDescending(device => device.Serial.Equals(
                preferredSerial, StringComparison.OrdinalIgnoreCase))
            .ThenBy(device => device.Model, StringComparer.CurrentCulture)
            .ToArray();
    }

    /// <summary>
    /// Lists the devices a USB/Wi-Fi switch just chose and selects the first
    /// usable one, without the selection counting as a settings change.
    /// </summary>
    private void ShowDeviceChoices(ComboBox combo, AdbDeviceInfo[] devices)
    {
        _updatingSettings = true;
        try
        {
            combo.ItemsSource = devices;
            combo.SelectedItem = devices.FirstOrDefault(device => device.IsSelectable);
        }
        finally { _updatingSettings = false; }
    }
}
