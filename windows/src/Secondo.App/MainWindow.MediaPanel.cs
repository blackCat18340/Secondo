using System.Windows.Threading;

namespace Secondo.App;

/// <summary>
/// Media panel accessory mode: library, settings panel, one card per panel, and host session.
/// </summary>
public partial class MainWindow
{
    private void MediaPanelCard_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        eventArgs.Handled = true;
        if (!_busy
            && sender is Button { Tag: string panelId }
            && FindMediaPanel(panelId) != null)
        {
            OpenMediaPanelSettingsPanel(panelId);
        }
    }

    /// <summary>
    /// Adds a panel that lives only in memory until it is first applied,
    /// started or given a layout, so backing out leaves nothing behind.
    /// </summary>
    private void AddMediaPanel()
    {
        // One unsaved panel at a time: adding again replaces it.
        _mediaPanelPreferences.RemoveAll(candidate => candidate.Id.Equals(
            _mediaPanelDraftId,
            StringComparison.OrdinalIgnoreCase));
        string baseName = LocalizationManager.Text("媒體面板", "Media Panel");
        string name = baseName;
        for (int number = 2;
             _mediaPanelPreferences.Any(candidate => candidate.Name.Equals(
                 name,
                 StringComparison.OrdinalIgnoreCase));
             number++)
        {
            name = $"{baseName} {number}";
        }
        var preference = new MediaPanelPreference { Name = name };
        _mediaPanelPreferences.Add(preference);
        _mediaPanelDraftId = preference.Id;
        OpenMediaPanelSettingsPanel(preference.Id);
        UpdateActionStates();
        // The new card may land past the end of a full row.
        Dispatcher.BeginInvoke(
            DispatcherPriority.Loaded,
            () => _mediaPanelCardButtons.GetValueOrDefault(
                MediaPanelSessionKey(preference.Id))?.BringIntoView());
    }

    private void DropAbandonedMediaPanelDraft()
    {
        if (_mediaPanelDraftId == null
            || string.Equals(
                _mediaPanelDraftId,
                _settingsMediaPanelId,
                StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        string draftId = _mediaPanelDraftId;
        _mediaPanelDraftId = null;
        _mediaPanelPreferences.RemoveAll(candidate => candidate.Id.Equals(
            draftId,
            StringComparison.OrdinalIgnoreCase));
    }

    private void SaveMediaPanel(MediaPanelPreference preference)
    {
        ReplaceMediaPanel(preference);
        if (string.Equals(
                preference.Id,
                _mediaPanelDraftId,
                StringComparison.OrdinalIgnoreCase))
        {
            _mediaPanelDraftId = null;
        }
        SaveMediaPanels();
    }

    private void SaveMediaPanels()
    {
        _mediaPanelSettingsStore.SaveAll(_mediaPanelPreferences
            .Where(candidate => !candidate.Id.Equals(
                _mediaPanelDraftId,
                StringComparison.OrdinalIgnoreCase))
            .ToArray());
    }

    /// <summary>What Apply does: saves the panel, restarting it if it runs.</summary>
    private Task SaveMediaPanelSettingsAsync()
    {
        string? sessionKey = SelectedMediaPanelSessionKey;
        if (_busy)
        {
            // A start or stop is under way and owns the session; only save.
            if (sessionKey != null)
            {
                SaveMediaPanel(ReadMediaPanelSettingsPanel());
                UpdateMediaPanelCards();
            }
            return Task.CompletedTask;
        }
        return RunMediaPanelActionAsync(() =>
            ApplyMediaPanelSettingsAsync(
                sessionKey != null && HasActiveStream(sessionKey)));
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
        ShowStreamStatusIn(MediaPanelConnectionRows);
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
                bool streamingElsewhere =
                    device.IsStreaming && !isCurrentSession;
                bool selectable = isCurrentSession
                    || (device.IsSelectable
                        && !usedByAnotherLocalSession
                        && !streamingElsewhere);
                string suffix = device.IsStreaming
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
        string deviceSerial = (MediaPanelDeviceComboBox.SelectedItem
                as AndroidDeviceChoice)?.Serial
            ?? string.Empty;

        return preference with
        {
            Name = name.Length > 0 ? name : preference.Name,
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
            _ = SaveMediaPanelSettingsAsync();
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
        if (accepted)
        {
            // The editor's Done is the panel's save too, so leaving the
            // panel afterwards cannot lose the layout.
            _ = SaveMediaPanelSettingsAsync();
        }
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
            SaveMediaPanels();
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
            "Secondo");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, $"layout-{sessionId}.json");
        JsonStore.Write(path, layout.ToSessionData());
        return path;
    }

    private async Task ApplyMediaPanelSettingsAsync(bool restartSession)
    {
        MediaPanelPreference preference = ReadMediaPanelSettingsPanel();
        string sessionKey = MediaPanelSessionKey(preference.Id);
        _mediaPanelsStoppedByUser.Remove(preference.Id);
        _mediaPanelAutoStartFailures.Remove(preference.Id);
        _nextMediaPanelAutoStartUtc.Remove(preference.Id);
        SaveMediaPanel(preference);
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
                    "請先選擇接收裝置。",
                    "Select a receiver device first."));
        }

        // Panels may share a phone; only one can run on it at a time, which
        // EnsureDeviceAssignmentAvailable enforces like for every other mode.
        AdbDeviceInfo? selectedDevice = _adbDevices.FirstOrDefault(
            device => device.Serial.Equals(
                    preference.DeviceSerial,
                    StringComparison.OrdinalIgnoreCase));
        if (selectedDevice == null)
        {
            throw new InvalidOperationException(
                LocalizationManager.Text(
                    "選擇的裝置已中斷連線。",
                    "The selected device is no longer connected."));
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

        int adbPort = selectedDevice.IsUsb ? AllocateAdbPort() : 0;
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
        RememberSession(sessionKey, () => StartSavedMediaPanelAsync(preference.Id));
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

    /// <summary>
    /// How a dropped panel comes back. It reads the panel when it runs, not
    /// when the session started: a layout saved while the phone was away is
    /// what the phone must show, not the one it had before.
    /// </summary>
    private Task StartSavedMediaPanelAsync(string panelId)
    {
        return FindMediaPanel(panelId) is MediaPanelPreference current
            ? StartMediaPanelAsync(current)
            : Task.CompletedTask;
    }

    private void UpdateMediaPanelCards()
    {
        if (MediaPanelCards == null)
        {
            return;
        }
        DropAbandonedMediaPanelDraft();

        // Cards are reused across updates so focus and hover survive a
        // status change; the row is only rebuilt when panels come or go.
        Button[] cards = _mediaPanelPreferences
            .Select(preference => _mediaPanelCardButtons.GetValueOrDefault(
                    MediaPanelSessionKey(preference.Id))
                ?? CreateMediaPanelCard(preference.Id))
            .ToArray();
        if (!cards.SequenceEqual(MediaPanelCards.Children.OfType<Button>()))
        {
            MediaPanelCards.Children.Clear();
            _mediaPanelCardButtons.Clear();
            for (int index = 0; index < cards.Length; index++)
            {
                MediaPanelCards.Children.Add(cards[index]);
                _mediaPanelCardButtons[MediaPanelSessionKey(
                    _mediaPanelPreferences[index].Id)] = cards[index];
            }
        }

        for (int index = 0; index < cards.Length; index++)
        {
            MediaPanelPreference preference = _mediaPanelPreferences[index];
            Button card = cards[index];
            bool selected = _settingsMode == SettingsPanelMode.MediaPanel
                && string.Equals(
                    _settingsMediaPanelId,
                    preference.Id,
                    StringComparison.OrdinalIgnoreCase);
            StreamProcessState? active =
                GetActiveStream(MediaPanelSessionKey(preference.Id));
            card.IsEnabled = !_busy;
            card.Background = selected
                ? SelectedDisplayBrush
                : SecondoDisplayBrush;
            card.BorderBrush = selected
                ? AccentBorderBrush
                : SecondoBorderBrush;
            ((Panel)card.Content).Children.OfType<TextBlock>().First().Text =
                preference.Name;
            ShowCardStatus(
                card,
                active == null
                    ? null
                    : active.FailureStatus != null
                        ? StatusErrorBrush
                        : active.IsReady
                            ? ConnectedBrush
                            : WaitingBrush);
            card.ToolTip = MediaPanelStatusText(preference);
        }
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

    private Button CreateMediaPanelCard(string panelId)
    {
        var card = (Button)FindResource("MediaPanelCard");
        card.Tag = panelId;
        card.Click += MediaPanelCard_Click;
        return card;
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
                        device.IsSelectable
                        && !device.IsStreaming
                        && device.Serial.Equals(
                            preference.DeviceSerial,
                            StringComparison.OrdinalIgnoreCase)
                        // Another panel on the same phone has it for now.
                        && !_streamProcesses.Values.Any(state =>
                            state.IsRunning
                            && state.DeviceAssignmentKey.Equals(
                                GetDeviceAssignmentKey(device),
                                StringComparison.OrdinalIgnoreCase))))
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
