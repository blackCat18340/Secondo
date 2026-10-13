using Ellipse = System.Windows.Shapes.Ellipse;

namespace ScreenBridge.App;

/// <summary>
/// Media panel accessory mode: library, settings panel, chooser flyout, and host session.
/// </summary>
public partial class MainWindow
{
    private void MediaPanelCardButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        eventArgs.Handled = true;
        if (_busy || _mediaPanelPreferences.Count == 0)
        {
            return;
        }
        if (_mediaPanelPreferences.Count == 1)
        {
            OpenMediaPanelSettingsPanel(_mediaPanelPreferences[0].Id);
            return;
        }
        MediaPanelListPopup.IsOpen = !MediaPanelListPopup.IsOpen;
    }

    private void OpenMediaPanelSettingsPanel(string panelId)
    {
        if (FindMediaPanel(panelId) == null)
        {
            return;
        }
        _settingsDisplayDeviceName = null;
        _settingsMediaPanelId = panelId;
        _settingsMode = SettingsPanelMode.MediaPanel;
        SettingsPanelTitle.Text = LocalizationManager.Text(
            "媒體面板設定",
            "Media panel settings");
        DisplaySettingsContent.Visibility = Visibility.Collapsed;
        TouchpadSettingsContent.Visibility = Visibility.Collapsed;
        MediaPanelSettingsContent.Visibility = Visibility.Visible;
        VirtualDeckSettingsContent.Visibility = Visibility.Collapsed;
        SettingsPanel.Visibility = Visibility.Visible;
        RemoveDisplayMenuItem.Header = LocalizationManager.Text(
            "移除媒體面板",
            "Remove media panel");
        PopulateMediaPanelSettingsPanel();
        RenderDisplayTopology();
        UpdateTouchpadCard();
        UpdateMediaPanelCards();
        UpdateVirtualDeckCard();
    }

    private void PopulateMediaPanelSettingsPanel()
    {
        MediaPanelPreference? preference = SelectedMediaPanel;
        if (preference == null)
        {
            CloseSettingsPanel();
            return;
        }
        _updatingSettings = true;
        try
        {
            MediaPanelNameTextBox.Text = preference.Name;
            _mediaPanelLayout = AdoptLegacyPaths(preference.Layout);
            RefreshLayoutSummary();
            MediaPanelAutoStartCheckBox.IsChecked =
                preference.AutoStart;

            IReadOnlyList<AndroidDeviceChoice> devices =
                BuildMediaPanelDeviceChoices(preference);
            MediaPanelDeviceComboBox.ItemsSource = devices;
            MediaPanelDeviceComboBox.SelectedValue =
                preference.DeviceSerial;
            if (MediaPanelDeviceComboBox.SelectedItem == null
                && devices.Count > 0)
            {
                MediaPanelDeviceComboBox.SelectedItem =
                    devices.FirstOrDefault(device => device.IsSelectable)
                    ?? devices[0];
            }

            StreamProcessState? active =
                GetActiveStream(MediaPanelSessionKey(preference.Id));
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
                        ? LocalizationManager.Text(
                            "媒體面板已就緒",
                            "Media panel ready")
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

    private IReadOnlyList<AndroidDeviceChoice>
        BuildMediaPanelDeviceChoices(MediaPanelPreference preference)
    {
        string sessionKey = MediaPanelSessionKey(preference.Id);
        StreamProcessState? active =
            GetActiveStream(sessionKey);
        return _adbDevices
            .Where(device => device.IsUsb)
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
                            sessionKey,
                            StringComparison.OrdinalIgnoreCase)
                        && state.DeviceAssignmentKey.Equals(
                            deviceKey,
                            StringComparison.OrdinalIgnoreCase));
                bool assignedToAnotherMediaPanel =
                    _mediaPanelPreferences.Any(candidate =>
                        !candidate.Id.Equals(
                            preference.Id,
                            StringComparison.OrdinalIgnoreCase)
                        && candidate.DeviceSerial.Equals(
                            device.Serial,
                            StringComparison.OrdinalIgnoreCase));
                bool streamingElsewhere =
                    device.IsStreaming && !isCurrentSession;
                bool selectable = isCurrentSession
                    || (device.IsSelectable
                        && !usedByAnotherLocalSession
                        && !assignedToAnotherMediaPanel
                        && !streamingElsewhere);
                string suffix = assignedToAnotherMediaPanel
                    ? LocalizationManager.Text(
                        "（已指派給其他媒體面板）",
                        " (Assigned to another media panel)")
                    : device.IsStreaming
                        ? LocalizationManager.Text(
                            "（使用中）",
                            " (In use)")
                        : string.Empty;
                return new AndroidDeviceChoice(
                    device.Serial,
                    device.DisplayName + suffix,
                    device.IsStreaming,
                    selectable);
            })
            .OrderByDescending(device => device.Serial.Equals(
                preference.DeviceSerial,
                StringComparison.OrdinalIgnoreCase))
            .ThenBy(device => device.DisplayName)
            .ToArray();
    }

    private MediaPanelPreference ReadMediaPanelSettingsPanel()
    {
        MediaPanelPreference preference = SelectedMediaPanel
            ?? throw new InvalidOperationException(
                LocalizationManager.Text(
                    "找不到媒體面板設定。",
                    "The media panel settings are unavailable."));
        string name = MediaPanelNameTextBox.Text.Trim();
        if (name.Length == 0)
        {
            name = LocalizationManager.Text("媒體面板", "Media Panel");
        }
        string deviceSerial = (MediaPanelDeviceComboBox.SelectedItem
                as AndroidDeviceChoice)?.Serial
            ?? string.Empty;
        if (deviceSerial.Length > 0
            && _mediaPanelPreferences.Any(candidate =>
                !candidate.Id.Equals(
                    preference.Id,
                    StringComparison.OrdinalIgnoreCase)
                && candidate.DeviceSerial.Equals(
                    deviceSerial,
                    StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException(
                LocalizationManager.Text(
                    "這台 Android 裝置已指派給另一個媒體面板。",
                    "This Android device is already assigned to another media panel."));
        }

        return preference with
        {
            Name = name,
            DeviceSerial = deviceSerial,
            Layout = _mediaPanelLayout,
            AutoStart = MediaPanelAutoStartCheckBox.IsChecked == true,
        };
    }


    /// <summary>
    /// Shows what the panel will display without opening the editor: the
    /// bottom layer's thumbnail plus how many layers sit on top of it.
    /// </summary>
    private void RefreshLayoutSummary()
    {
        MediaPreviewImage.Source = null;
        int count = _mediaPanelLayout.Layers.Count;
        int widgets = _mediaPanelLayout.Widgets.Count;
        if (count == 0 && widgets > 0)
        {
            MediaPreviewGlyph.Text = "\uE9D9";
            MediaFileNameText.Text = LocalizationManager.Text(
                $"{widgets} 個監控元件", $"{widgets} monitoring widgets");
            MediaFileInfoText.Text = LocalizationManager.Text(
                "電腦狀態", "Computer status");
            MediaDropZone.ToolTip = string.Join(Environment.NewLine,
                _mediaPanelLayout.Widgets.Select(widget => widget.Title));
            return;
        }
        if (count == 0)
        {
            MediaPreviewGlyph.Text = "\uE91B";
            MediaFileNameText.Text =
                (string)FindResource("MediaPanel.NoMedia");
            MediaFileInfoText.Text =
                (string)FindResource("MediaPanel.OpenLibraryHint");
            MediaDropZone.ToolTip =
                (string)FindResource("MediaPanel.OpenLibraryHint");
            return;
        }

        MediaLayer bottom = _mediaPanelLayout.Layers[0];
        var item = new MediaLibraryItem(bottom.Path);
        MediaFileNameText.Text = count == 1
            ? item.FileName
            : LocalizationManager.Text(
                $"{item.FileName} 等 {count} 個圖層",
                $"{item.FileName} and {count - 1} more");
        MediaFileInfoText.Text = LocalizationManager.Text(
            _mediaPanelLayout.IsPortrait ? "直向" : "橫向",
            _mediaPanelLayout.IsPortrait ? "Portrait" : "Landscape")
            + (_mediaPanelLayout.IsFlipped ? " · 180\u00b0" : string.Empty);
        if (widgets > 0)
        {
            MediaFileInfoText.Text += LocalizationManager.Text(
                $" · {widgets} 個監控元件", $" · {widgets} monitoring widgets");
        }
        MediaDropZone.ToolTip = string.Join(
            Environment.NewLine,
            _mediaPanelLayout.Layers.Select(layer =>
                Path.GetFileName(layer.Path)));
        MediaPreviewGlyph.Text = item.IsVideo ? "\uE714" : "\uE91B";
        MediaPreviewImage.Source = item.Thumbnail;
    }

    /// <summary>
    /// Pulls any layer that still points outside the library into it, which
    /// is how panels created before the library existed keep working.
    /// </summary>
    private MediaLayout AdoptLegacyPaths(MediaLayout layout)
    {
        var adopted = new List<MediaLayer>(layout.Layers.Count);
        foreach (MediaLayer layer in layout.Layers)
        {
            if (MediaLibraryStore.IsInLibrary(layer.Path))
            {
                if (File.Exists(layer.Path))
                {
                    adopted.Add(layer);
                }
                continue;
            }
            try
            {
                if (File.Exists(layer.Path))
                {
                    adopted.Add(layer with
                    {
                        Path = _mediaLibraryStore.Import(layer.Path),
                    });
                }
            }
            catch (Exception error) when (
                error is IOException
                    or UnauthorizedAccessException
                    or InvalidOperationException)
            {
                DiagnosticLog.Warning(
                    "MediaLayerDropped",
                    $"A media panel layer could not be imported: "
                        + error.Message);
            }
        }
        return layout with
        {
            Layers = adopted,
        };
    }

    private void ImportMediaFile(string sourcePath)
    {
        try
        {
            string stored = _mediaLibraryStore.Import(sourcePath);
            _mediaPanelLayout = _mediaPanelLayout with
            {
                Layers = _mediaPanelLayout.Layers
                    .Append(new MediaLayer
                    {
                        Path = stored,
                        Cover = _mediaPanelLayout.Layers.Count == 0,
                        Width = 0.4,
                    })
                    .ToArray(),
            };
            RefreshLayoutSummary();
            UpdateActionStates();
        }
        catch (Exception error) when (
            error is IOException
                or UnauthorizedAccessException
                or InvalidOperationException)
        {
            SetStreamStatus(StreamStatusKind.Error, error.Message);
        }
    }

    private void MediaDropZone_DragOver(
        object sender,
        DragEventArgs eventArgs)
    {
        _ = sender;
        bool accepted = MediaLibraryStore.GetDroppedFile(eventArgs) != null;
        eventArgs.Effects = accepted
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        MediaDropZone.BorderBrush = accepted
            ? (Brush)FindResource("AccentBrush")
            : (Brush)FindResource("BorderBrush");
        eventArgs.Handled = true;
    }

    private void MediaDropZone_DragLeave(
        object sender,
        DragEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        MediaDropZone.BorderBrush = (Brush)FindResource("BorderBrush");
    }

    private void MediaDropZone_Drop(
        object sender,
        DragEventArgs eventArgs)
    {
        _ = sender;
        MediaDropZone.BorderBrush = (Brush)FindResource("BorderBrush");
        if (MediaLibraryStore.GetDroppedFile(eventArgs) is string file)
        {
            ImportMediaFile(file);
        }
        eventArgs.Handled = true;
    }

    private void OpenMediaLibrary_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        eventArgs.Handled = true;
        AdbDeviceInfo? panelDevice = _adbDevices.FirstOrDefault(
            device => device.Serial.Equals(
                (MediaPanelDeviceComboBox.SelectedItem
                    as AndroidDeviceChoice)?.Serial
                    ?? SelectedMediaPanel?.DeviceSerial
                    ?? string.Empty,
                StringComparison.OrdinalIgnoreCase));
        var editor = new MediaLayoutEditor(
            _mediaLibraryStore,
            _mediaPanelLayout,
            panelDevice?.NativeWidth ?? 0,
            panelDevice?.NativeHeight ?? 0)
        {
            Owner = this,
        };
        bool accepted = ModalBlur.ShowDialog(editor, RootLayout) == true;
        if (accepted)
        {
            _mediaPanelLayout = editor.Result.Normalized();
        }
        RemoveMissingMediaReferences();
        RefreshLayoutSummary();
        UpdateActionStates();
    }

    private void RemoveMissingMediaReferences()
    {
        bool changed = false;
        for (int index = 0; index < _mediaPanelPreferences.Count; index++)
        {
            MediaPanelPreference preference = _mediaPanelPreferences[index];
            MediaLayer[] present = preference.Layout.Layers
                .Where(Exists)
                .ToArray();
            if (present.Length == preference.Layout.Layers.Count)
            {
                continue;
            }
            _mediaPanelPreferences[index] = preference with
            {
                Layout = preference.Layout with
                {
                    Layers = present,
                },
            };
            changed = true;
        }
        if (changed)
        {
            _mediaPanelSettingsStore.SaveAll(_mediaPanelPreferences);
        }
        _mediaPanelLayout = _mediaPanelLayout with
        {
            Layers = _mediaPanelLayout.Layers.Where(Exists).ToArray(),
        };
    }

    /// <summary>
    /// A layer outside the library is left alone: it may live on a drive
    /// that is simply not mounted right now.
    /// </summary>
    private static bool Exists(MediaLayer layer)
    {
        return !MediaLibraryStore.IsInLibrary(layer.Path)
            || File.Exists(layer.Path);
    }

    /// <summary>
    /// Hands the composition to the host as a file. A layout carries an
    /// arbitrary number of full paths, which outgrows what a command line
    /// can hold safely.
    /// </summary>
    private static string WriteLayoutFile(string sessionId, MediaLayout layout)
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "ScreenBridge");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, $"layout-{sessionId}.json");
        JsonStore.Write(
            path,
            new
            {
                orientation = layout.Orientation,
                layers = layout.Layers.Select(layer => new
                {
                    path = layer.Path,
                    centerX = layer.CenterX,
                    centerY = layer.CenterY,
                    width = layer.Width,
                    cover = layer.Cover,
                    fit = layer.Fit,
                    opacity = layer.Opacity,
                    rotation = layer.Rotation,
                }).ToArray(),
                widgets = layout.Widgets.Select(MediaWidgetData.From).ToArray(),
            });
        return path;
    }

    private async Task RunMediaPanelActionAsync(Func<Task> action)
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
            UpdateMediaPanelCards();
            if (_settingsMode == SettingsPanelMode.MediaPanel)
            {
                PopulateMediaPanelSettingsPanel();
            }
            UpdateActionStates();
        }
    }

    private async Task ApplyMediaPanelSettingsAsync(bool restartSession)
    {
        MediaPanelPreference preference = ReadMediaPanelSettingsPanel();
        string sessionKey = MediaPanelSessionKey(preference.Id);
        _mediaPanelsStoppedByUser.Remove(preference.Id);
        _mediaPanelAutoStartFailures.Remove(preference.Id);
        _nextMediaPanelAutoStartUtc.Remove(preference.Id);
        ReplaceMediaPanel(preference);
        _mediaPanelSettingsStore.SaveAll(_mediaPanelPreferences);
        UpdateMediaPanelCards();
        if (!restartSession)
        {
            if (preference.AutoStart)
            {
                await TryAutoStartMediaPanelsAsync();
            }
            return;
        }
        await StopStreamingAsync(sessionKey);
        await StartMediaPanelAsync(preference);
    }

    private async Task StartMediaPanelAsync(
        MediaPanelPreference preference)
    {
        string sessionKey = MediaPanelSessionKey(preference.Id);
        if (HasActiveStream(sessionKey))
        {
            return;
        }
        if (preference.Layout.IsEmpty)
        {
            throw new InvalidOperationException(
                LocalizationManager.Text(
                    "請先在版面中加入至少一個圖層。",
                    "Add at least one layer to the layout first."));
        }
        if (string.IsNullOrWhiteSpace(preference.DeviceSerial))
        {
            throw new InvalidOperationException(
                LocalizationManager.Text(
                    "請先選擇 USB Android 裝置。",
                    "Select a USB Android device first."));
        }
        if (_mediaPanelPreferences.Any(candidate =>
                !candidate.Id.Equals(
                    preference.Id,
                    StringComparison.OrdinalIgnoreCase)
                && candidate.DeviceSerial.Equals(
                    preference.DeviceSerial,
                    StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException(
                LocalizationManager.Text(
                    "這台 Android 裝置已指派給另一個媒體面板。",
                    "This Android device is already assigned to another media panel."));
        }

        AdbDeviceInfo? selectedDevice = _adbDevices.FirstOrDefault(
            device => device.IsUsb
                && device.Serial.Equals(
                    preference.DeviceSerial,
                    StringComparison.OrdinalIgnoreCase));
        if (selectedDevice == null)
        {
            throw new InvalidOperationException(
                LocalizationManager.Text(
                    "選擇的 USB Android 裝置已中斷連線。",
                    "The selected USB Android device is no longer connected."));
        }

        EnsureDeviceAssignmentAvailable(
            sessionKey,
            selectedDevice.Serial);
        string selectedDeviceKey = GetDeviceAssignmentKey(selectedDevice);
        PairingCredential pairing = await EnsureAndroidReadyAsync(
            selectedDevice,
            preference.Width,
            preference.Height);
        selectedDeviceKey = CreatePhysicalDeviceKey(pairing.DeviceId);
        EnsureDeviceAssignmentKeyAvailable(
            sessionKey,
            selectedDeviceKey);

        int adbPort = AllocateAdbPort();
        ProcessStartInfo startInfo = CreateHostStartInfo(out string sessionId);
        AddArguments(
            startInfo,
            "media",
            "--host-id",
            pairing.HostId,
            "--pairing-token",
            pairing.PairingToken,
            "--media-layout",
            WriteLayoutFile(sessionId, preference.Layout),
            "--media-name",
            preference.Name,
            "--width",
            preference.Width.ToString(CultureInfo.InvariantCulture),
            "--height",
            preference.Height.ToString(CultureInfo.InvariantCulture));
        AddTransportArguments(
            startInfo,
            selectedDevice,
            selectedDevice.Serial,
            adbPort);

        _ = StartHostSession(
            startInfo,
            sessionKey,
            selectedDevice,
            selectedDevice.Serial,
            selectedDeviceKey,
            adbPort,
            sessionId,
            "MediaPanelStarted",
            $"Media panel '{preference.Name}' was started.");
        if (string.Equals(
                _settingsMediaPanelId,
                preference.Id,
                StringComparison.OrdinalIgnoreCase))
        {
            SetStreamStatus(
                StreamStatusKind.Busy,
                LocalizationManager.Text("正在同步媒體", "Syncing media"),
                selectedDevice.DisplayName);
        }
        UpdateMediaPanelCards();
        UpdateActionStates();
    }

    private void UpdateMediaPanelCards()
    {
        if (MediaPanelCardButton == null || MediaPanelListPanel == null)
        {
            return;
        }

        _mediaPanelCardButtons.Clear();
        MediaPanelListPanel.Children.Clear();
        MediaPanelCardButton.Visibility = _mediaPanelPreferences.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        MediaPanelCardButton.IsEnabled = !_busy;
        if (_mediaPanelPreferences.Count == 0)
        {
            MediaPanelListPopup.IsOpen = false;
            return;
        }

        bool panelSelected = _settingsMode == SettingsPanelMode.MediaPanel;
        StreamProcessState? worst = null;
        bool anyReady = false;
        foreach (MediaPanelPreference preference in _mediaPanelPreferences)
        {
            StreamProcessState? active =
                GetActiveStream(MediaPanelSessionKey(preference.Id));
            if (active == null)
            {
                continue;
            }
            anyReady |= active.IsReady;
            if (active.FailureStatus != null)
            {
                worst = active;
            }
        }

        foreach (MediaPanelPreference preference in _mediaPanelPreferences)
        {
            MediaPanelListPanel.Children.Add(
                CreateMediaPanelListEntry(
                    preference,
                    GetActiveStream(MediaPanelSessionKey(preference.Id))));
        }

        MediaPanelCardText.Text = _mediaPanelPreferences.Count == 1
            ? _mediaPanelPreferences[0].Name
            : LocalizationManager.Text(
                $"{_mediaPanelPreferences.Count} 個面板",
                $"{_mediaPanelPreferences.Count} panels");
        MediaPanelCardButton.Background = panelSelected
            ? SelectedDisplayBrush
            : ScreenBridgeDisplayBrush;
        MediaPanelCardButton.BorderBrush = panelSelected
            ? AccentBorderBrush
            : ScreenBridgeBorderBrush;

        SolidColorBrush? statusBrush = worst != null
            ? StatusErrorBrush
            : anyReady
                ? ConnectedBrush
                : _mediaPanelPreferences.Any(preference =>
                    GetActiveStream(MediaPanelSessionKey(preference.Id))
                        != null)
                    ? WaitingBrush
                    : null;
        MediaPanelCardButton.Effect = statusBrush == null
            ? null
            : CreateStatusGlow(statusBrush.Color);
        MediaPanelCardButton.ToolTip = _mediaPanelPreferences.Count == 1
            ? MediaPanelStatusText(_mediaPanelPreferences[0])
            : LocalizationManager.Text(
                "選擇要設定的媒體面板",
                "Choose a media panel");
    }

    private string MediaPanelStatusText(MediaPanelPreference preference)
    {
        StreamProcessState? active =
            GetActiveStream(MediaPanelSessionKey(preference.Id));
        if (active == null)
        {
            return LocalizationManager.Text(
                $"{preference.Name} · 尚未連線",
                $"{preference.Name} · Not connected");
        }
        return active.FailureStatus
            ?? (active.IsReady
                ? LocalizationManager.Text(
                    $"{active.DeviceDisplayName} · 已就緒",
                    $"{active.DeviceDisplayName} · Ready")
                : LocalizationManager.Text(
                    $"{active.DeviceDisplayName} · 同步中",
                    $"{active.DeviceDisplayName} · Syncing"));
    }

    private Button CreateMediaPanelListEntry(
        MediaPanelPreference preference,
        StreamProcessState? active)
    {
        bool selected = _settingsMode == SettingsPanelMode.MediaPanel
            && string.Equals(
                _settingsMediaPanelId,
                preference.Id,
                StringComparison.OrdinalIgnoreCase);
        var button = new Button
        {
            Tag = preference.Id,
            Style = (Style)FindResource("PanelListItem"),
            IsEnabled = !_busy,
            ToolTip = MediaPanelStatusText(preference),
        };
        button.Click += MediaPanelListEntry_Click;

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = GridLength.Auto,
        });
        row.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = new GridLength(1, GridUnitType.Star),
        });

        var dot = new Ellipse
        {
            Width = 7,
            Height = 7,
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Fill = active == null
                ? StatusIdleBrush
                : active.FailureStatus != null
                    ? StatusErrorBrush
                    : active.IsReady
                        ? ConnectedBrush
                        : WaitingBrush,
        };
        row.Children.Add(dot);

        var label = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)FindResource(
                selected ? "TextBrush" : "MutedTextBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Text = preference.Name,
        };
        Grid.SetColumn(label, 1);
        row.Children.Add(label);

        button.Content = row;
        _mediaPanelCardButtons[MediaPanelSessionKey(preference.Id)] = button;
        return button;
    }

    private void MediaPanelListEntry_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        eventArgs.Handled = true;
        MediaPanelListPopup.IsOpen = false;
        if (!_busy
            && sender is Button { Tag: string panelId }
            && FindMediaPanel(panelId) != null)
        {
            OpenMediaPanelSettingsPanel(panelId);
        }
    }

    private async Task TryAutoStartMediaPanelsAsync()
    {
        if (_startingMediaPanel || _busy || _closing)
        {
            return;
        }
        _startingMediaPanel = true;
        try
        {
            foreach (MediaPanelPreference preference in
                     _mediaPanelPreferences.ToArray())
            {
                string sessionKey = MediaPanelSessionKey(preference.Id);
                DateTime nextStart = _nextMediaPanelAutoStartUtc.TryGetValue(
                        preference.Id,
                        out DateTime retry)
                    ? retry
                    : DateTime.MinValue;
                if (_mediaPanelsStoppedByUser.Contains(preference.Id)
                    || DateTime.UtcNow < nextStart
                    || !preference.AutoStart
                    || HasActiveStream(sessionKey)
                    || string.IsNullOrWhiteSpace(preference.DeviceSerial)
                    || preference.Layout.IsEmpty
                    || !_adbDevices.Any(device =>
                        device.IsUsb
                        && device.IsSelectable
                        && !device.IsStreaming
                        && device.Serial.Equals(
                            preference.DeviceSerial,
                            StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                try
                {
                    await StartMediaPanelAsync(preference);
                    _nextMediaPanelAutoStartUtc.Remove(preference.Id);
                    _mediaPanelAutoStartFailures.Remove(preference.Id);
                }
                catch (Exception error)
                {
                    int failures = _mediaPanelAutoStartFailures.TryGetValue(
                            preference.Id,
                            out int previousFailures)
                        ? previousFailures + 1
                        : 1;
                    _mediaPanelAutoStartFailures[preference.Id] = failures;
                    _nextMediaPanelAutoStartUtc[preference.Id] =
                        failures >= MaximumAutoStartFailures
                            ? DateTime.MaxValue
                            : DateTime.UtcNow.AddSeconds(15);
                    DiagnosticLog.Warning(
                        "MediaPanelAutoStartFailed",
                        $"Media panel '{preference.Name}' could not start "
                            + $"automatically: {error.Message}");
                }
            }
        }
        finally
        {
            _startingMediaPanel = false;
            UpdateMediaPanelCards();
            UpdateActionStates();
        }
    }

    private MediaPanelPreference? SelectedMediaPanel =>
        _settingsMediaPanelId == null
            ? null
            : FindMediaPanel(_settingsMediaPanelId);

    private string? SelectedMediaPanelSessionKey =>
        SelectedMediaPanel is MediaPanelPreference preference
            ? MediaPanelSessionKey(preference.Id)
            : null;

    private MediaPanelPreference? FindMediaPanel(string panelId)
    {
        return _mediaPanelPreferences.FirstOrDefault(preference =>
            preference.Id.Equals(
                panelId,
                StringComparison.OrdinalIgnoreCase));
    }

    private void ReplaceMediaPanel(MediaPanelPreference preference)
    {
        int index = _mediaPanelPreferences.FindIndex(candidate =>
            candidate.Id.Equals(
                preference.Id,
                StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            throw new InvalidOperationException(
                "The media panel no longer exists.");
        }
        _mediaPanelPreferences[index] = preference;
    }

    private static string MediaPanelSessionKey(string panelId)
    {
        return MediaPanelSessionPrefix + panelId;
    }

    private static bool IsMediaPanelSession(string sessionKey)
    {
        return sessionKey.StartsWith(
            MediaPanelSessionPrefix,
            StringComparison.OrdinalIgnoreCase);
    }
}
