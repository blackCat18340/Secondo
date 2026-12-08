using Secondo.Host.SmartHome;

namespace Secondo.App;

public partial class VirtualDeckEditor
{
    internal const string SmartHomePrefix = "smarthome:";
    internal const string SmartHomeDialPrefix = "smarthome-dial:";

    private IReadOnlyList<SmartHomeDevice> _smartHomeDevices = SmartHome.Known;
    private bool _smartHomeScanning;

    private IEnumerable<LibraryActionDefinition> SmartHomeEntries()
    {
        foreach (SmartHomeDevice device in _smartHomeDevices
            .Where(candidate => candidate.Readiness == SmartHomeReadiness.Ready)
            .OrderBy(candidate => candidate.Brand, StringComparer.CurrentCulture)
            .ThenBy(candidate => candidate.Name, StringComparer.CurrentCulture))
        {
            if (Primary(device) == null)
            {
                continue;
            }

            yield return new LibraryActionDefinition(
                SmartHomePrefix + device.Id,
                device.Name,
                DeviceIcon(device),
                "smarthome",
                "#FF70D4E2",
                Online: !device.Offline);
        }
    }

    internal static SmartHomeCapability? Primary(SmartHomeDevice device) =>
        device.Capability(SmartHomeCapabilities.PowerId)
        ?? device.Capabilities.FirstOrDefault(
            capability => capability.Control != SmartHomeControl.Reading)
        ?? device.Capabilities.FirstOrDefault();

    private static string DeviceIcon(SmartHomeDevice device) =>
        device.Has(SmartHomeCapabilities.BrightnessId) || device.Has("brighter") ? "lightbulb"
        : device.Has("acMode") ? "aircon"
        : device.Has("fanSpeed") || device.Has("fanHigh") ? "fan"
        : device.Has("channelUp") ? "tv"
        : device.Has("startClean") ? "vacuum"
        : device.Has("humidity") && device.Has(SmartHomeCapabilities.PowerId) ? "humidifier"
        : device.Has("lock") || device.Has("unlock") ? "lock"
        : device.Has("openState") ? "door"
        : device.Has("temperature") ? "temperature"
        : device.Has("press") ? "switch"
        : device.Has("position") || device.Has("tilt") || device.Has("moveDetected") ? "smarthome"
        : device.Has(SmartHomeCapabilities.PowerId) ? "smartplug"
        : "smarthome";

    private static string IconFor(
        SmartHomeDevice device,
        SmartHomeCapability capability)
    {
        if (capability.Id == SmartHomeCapabilities.LightModeId) return "lightmode";
        if (capability.IsColour) return "palette";
        if (capability.IsColourTemperature || capability.Id == "brightness") return "brightness";
        if (capability.Control == SmartHomeControl.Reading) return "monitor";
        if (capability.Id is "lock" or "unlock") return "lock";
        if (capability.Id is "position" or "tilt" || device.Has("position") || device.Has("tilt")) return "windowmove";
        if (capability.Id is "acMode" or "acFan" or "mode" or "fanSpeed" or "swing") return "settings";
        return device.Has(SmartHomeCapabilities.BrightnessId)
            ? "lightbulb"
            : "power";
    }


    private static ComboBoxItem Row(string label, string value) =>
        new() { Content = label, Tag = value };

    private static void SetPickerItems(ComboBox picker, IEnumerable<ComboBoxItem> choices)
    {
        ComboBoxItem[] items = choices.ToArray();
        if (picker.ItemsSource is IEnumerable<ComboBoxItem> existing && existing.Select(item => (item.Tag, item.Content))
            .SequenceEqual(items.Select(item => (item.Tag, item.Content)))) return;
        picker.ItemsSource = items;
    }

    private bool _populatingSmartHomePickers;

    private void ShowSmartHomeSettings()
    {
        SmartHomeText.UseEnglish = LocalizationManager.IsEnglish;
        if (SelectedAction() is not VirtualDeckAction action
            || !action.Type.Equals("smarthome", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        action.Settings.TryGetValue("device", out string? deviceId);
        SmartHomeDevice? device = deviceId == null ? null : SmartHome.Find(deviceId);
        AddLightModeButton.Visibility = device?.SupportsLightMode == true
            && Setting(action, "capability") != SmartHomeCapabilities.LightModeId
                ? Visibility.Visible : Visibility.Collapsed;
        SmartHomeDeviceGlyph.Data = GlyphGeometryConverter.For(VirtualDeckGlyphs.For(device == null ? "smarthome" : DeviceIcon(device)));
        AddLightModeText.Text = LocalizationManager.Text("新增日光／彩光切換", "Add white / colour toggle");
        AddLightModeButton.Tag = GlyphGeometryConverter.For(VirtualDeckGlyphs.For("lightmode"));
        _populatingSmartHomePickers = true;
        try
        {
            if (device == null)
            {
                SmartHomeDeviceName.Text = LocalizationManager.Text(
                    "找不到這個裝置", "This device is missing");
                SmartHomeDeviceNote.Text = LocalizationManager.Text(
                    "重新掃描，或確認裝置仍在同一個網路上。",
                    "Scan again, or check that it is still on this network.");
                SmartHomeCapabilityComboBox.ItemsSource = null;
                SmartHomeCapabilityComboBox.IsEnabled = false;
                SmartHomeOperationComboBox.ItemsSource = null;
                SmartHomeOperationComboBox.IsEnabled = false;
                HideSmartHomeParameterEditors();
                return;
            }

            SmartHomeDeviceName.Text = device.Name;
            SmartHomeDeviceNote.Text = device.Model.Length > 0
                ? device.Brand + " · " + device.Model
                : device.Brand;
            SmartHomeCapabilityLabel.Text = LocalizationManager.Text("功能", "Function");
            SmartHomeOperationLabel.Text = LocalizationManager.Text("操作", "Operation");
            SmartHomeCapabilityComboBox.IsEnabled = true;
            SmartHomeOperationComboBox.IsEnabled = true;
            SetPickerItems(SmartHomeCapabilityComboBox, device.AvailableCapabilities
                .Select(capability => Row(CapabilityLabel(capability, device), capability.Id)));

            action.Settings.TryGetValue("capability", out string? capabilityId);
            SmartHomeCapability? capability = capabilityId == null
                ? Primary(device)
                : device.Capability(capabilityId);
            capability ??= Primary(device);
            SmartHomeCapabilityComboBox.SelectedValue = capability?.Id;
            if (capability != null)
            {
                PopulateSmartHomeOperation(action, capability);
            }
        }
        finally
        {
            _populatingSmartHomePickers = false;
        }
    }

    private static IReadOnlyList<ComboBoxItem> OperationsFor(
        SmartHomeCapability capability) => capability.IsColour
            ? [Row(LocalizationManager.Text("選色器", "Colour picker"), SmartHomeOperations.Choose)]
            : capability.Control switch
        {
            SmartHomeControl.Toggle =>
            [
                Row(LocalizationManager.Text("切換開／關", "Toggle"), SmartHomeOperations.Toggle),
                Row(LocalizationManager.Text("開啟", "Turn on"), SmartHomeOperations.TurnOn),
                Row(LocalizationManager.Text("關閉", "Turn off"), SmartHomeOperations.TurnOff),
            ],
            SmartHomeControl.Level =>
            [
                Row(LocalizationManager.Text("滑桿", "Slider"), SmartHomeOperations.Fader),
                Row(LocalizationManager.Text("旋鈕", "Knob"), VirtualDeckButton.DialControl),
                Row(LocalizationManager.Text("設為指定值", "Set value"), SmartHomeOperations.Set),
                Row(LocalizationManager.Text("增加", "Increase"), SmartHomeOperations.Increase),
                Row(LocalizationManager.Text("減少", "Decrease"), SmartHomeOperations.Decrease),
            ],
            SmartHomeControl.Choice =>
                [Row(LocalizationManager.Text("選擇值", "Choose value"), SmartHomeOperations.Choose)],
            SmartHomeControl.Action =>
                [Row(LocalizationManager.Text("執行", "Run"), SmartHomeOperations.Run)],
            _ => [Row(LocalizationManager.Text("顯示讀數", "Display reading"), SmartHomeOperations.Display)],
        };

    private void PopulateSmartHomeOperation(
        VirtualDeckAction action,
        SmartHomeCapability capability)
    {
        IReadOnlyList<ComboBoxItem> operations = capability.Id == SmartHomeCapabilities.LightModeId
            ? new[] { Row(LocalizationManager.Text("切換日光／彩光", "Toggle white / colour"), SmartHomeOperations.Toggle),
                Row(LocalizationManager.Text("彩光", "Colour"), "rgb"),
                Row(LocalizationManager.Text("日光", "White"), "white") }
            : OperationsFor(capability);
        SetPickerItems(SmartHomeOperationComboBox, operations);
        SmartHomeOperationLabel.Text = capability.Id == SmartHomeCapabilities.LightModeId
            ? LocalizationManager.Text("模式", "Mode") : LocalizationManager.Text("動作", "Action");
        SmartHomeOperationLabel.Visibility = SmartHomeOperationComboBox.Visibility = operations.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        action.Settings.TryGetValue("operation", out string? operation);
        operation ??= action.Value.Length > 0 ? action.Value : null;
        if (capability.Id == SmartHomeCapabilities.LightModeId)
            operation = operation switch { "on" => "rgb", "off" => "white", _ => operation };
        if (capability.Control == SmartHomeControl.Level
            && operation == SmartHomeOperations.Set
            && !action.Settings.ContainsKey("amount"))
        {
            operation = SmartHomeOperations.Fader;
        }
        operation ??= SmartHomeOperations.DefaultFor(capability);
        if (!operations.Any(item => Equals(item.Tag, operation)))
        {
            operation = SmartHomeOperations.DefaultFor(capability);
        }
        SmartHomeOperationComboBox.SelectedValue = operation == SmartHomeOperations.Fader
            && _selected?.Control == VirtualDeckButton.DialControl ? VirtualDeckButton.DialControl : operation;
        PopulateSmartHomeParameters(action, capability, operation);
    }

    private void PopulateSmartHomeParameters(
        VirtualDeckAction action,
        SmartHomeCapability capability,
        string operation)
    {
        HideSmartHomeParameterEditors();
        if (capability.Id == SmartHomeCapabilities.LightModeId) return;
        if (capability.IsColour)
        {
            SmartHomeColorPickerHost.Visibility = Visibility.Visible;
            SmartHomeColorPickerHost.Children.Clear();
            var picker = new VirtualDeckColorFace(VirtualDeckColor.Initial(_selected!));
            picker.ColorChanged += color =>
            {
                if (_selected == null) return;
                if (StepOwnsKeyLook(action)) _selected.Color = color;
                if (VirtualDeckColor.TryParse(color, out int rgb))
                    action.Settings["option"] = VirtualDeckColor.Channels(rgb);
                RenderDeck();
            };
            SmartHomeColorPickerHost.Children.Add(picker);
            return;
        }
        if (capability.Control == SmartHomeControl.Choice)
        {
            SmartHomeOptionLabel.Text = LocalizationManager.Text("值", "Value");
            SmartHomeOptionLabel.Visibility = Visibility.Visible;
            SmartHomeOptionComboBox.Visibility = Visibility.Visible;
            SmartHomeOptionComboBox.ItemsSource = capability.Options
                .Select(option => Row(SmartHomeOptionLabelText(option.Label), option.Value))
                .ToList();
            action.Settings.TryGetValue("option", out string? option);
            SmartHomeOptionComboBox.SelectedValue =
                option ?? capability.Options.FirstOrDefault()?.Value;
            return;
        }

        if (capability.Control != SmartHomeControl.Level
            || operation == SmartHomeOperations.Fader)
        {
            return;
        }
        SmartHomeAmountLabel.Text = operation == SmartHomeOperations.Set
            ? LocalizationManager.Text("指定值", "Value")
            : LocalizationManager.Text("變更量", "Amount");
        SmartHomeAmountLabel.Visibility = Visibility.Visible;
        SmartHomeAmountTextBox.Visibility = Visibility.Visible;
        SmartHomeAmountHint.Visibility = Visibility.Visible;
        SmartHomeAmountHint.Text = capability.Format(capability.Minimum) + "–"
            + capability.Format(capability.Maximum) + (capability.Unit ?? string.Empty)
            + " · " + LocalizationManager.Text("步進 ", "Step ")
            + capability.Format(capability.Step);
        action.Settings.TryGetValue("amount", out string? amount);
        SmartHomeAmountTextBox.Text = amount
            ?? (operation == SmartHomeOperations.Set
                ? capability.Value ?? capability.Format(capability.Minimum)
                : capability.Format(capability.Step));
    }

    private void HideSmartHomeParameterEditors()
    {
        SmartHomeOptionLabel.Visibility = Visibility.Collapsed;
        SmartHomeOptionComboBox.Visibility = Visibility.Collapsed;
        SmartHomeAmountLabel.Visibility = Visibility.Collapsed;
        SmartHomeAmountTextBox.Visibility = Visibility.Collapsed;
        SmartHomeAmountHint.Visibility = Visibility.Collapsed;
        SmartHomeColorPickerHost.Visibility = Visibility.Collapsed;
        SmartHomeColorPickerHost.Children.Clear();
    }

    private void SmartHomeCapability_SelectionChanged(
        object sender,
        SelectionChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_updatingInspector || _populatingSmartHomePickers
            || SelectedAction() is not VirtualDeckAction action
            || SmartHomeCapabilityComboBox.SelectedValue is not string capabilityId)
        {
            return;
        }
        action.Settings.TryGetValue("device", out string? deviceId);
        SmartHomeDevice? device = deviceId == null ? null : SmartHome.Find(deviceId);
        SmartHomeCapability? capability = device?.Capability(capabilityId);
        if (device == null || capability == null)
        {
            return;
        }
        action.Settings["capability"] = capability.Id;
        if (capability.Consequential) action.Press = VirtualDeckAction.LongPress;
        action.Settings["operation"] = SmartHomeOperations.DefaultFor(capability);
        _ = action.Settings.Remove("option");
        _ = action.Settings.Remove("amount");
        ApplySmartHomeChoice(action, device, capability);
    }

    private void SmartHomeOperation_SelectionChanged(
        object sender,
        SelectionChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_updatingInspector || _populatingSmartHomePickers
            || SelectedAction() is not VirtualDeckAction action
            || SmartHomeOperationComboBox.SelectedValue is not string operation)
        {
            return;
        }
        action.Settings.TryGetValue("device", out string? deviceId);
        action.Settings.TryGetValue("capability", out string? capabilityId);
        SmartHomeDevice? device = deviceId == null ? null : SmartHome.Find(deviceId);
        SmartHomeCapability? capability = capabilityId == null
            ? null : device?.Capability(capabilityId);
        if (device == null || capability == null)
        {
            return;
        }
        bool knob = operation == VirtualDeckButton.DialControl;
        if (knob) operation = SmartHomeOperations.Fader;
        action.Settings["operation"] = operation;
        if (capability.Control == SmartHomeControl.Choice)
        {
            action.Settings["option"] = capability.Options.FirstOrDefault()?.Value ?? string.Empty;
        }
        if (capability.Control == SmartHomeControl.Level
            && operation != SmartHomeOperations.Fader)
        {
            action.Settings["amount"] = operation == SmartHomeOperations.Set
                ? capability.Value ?? capability.Format(capability.Minimum)
                : capability.Format(capability.Step);
        }
        else
        {
            _ = action.Settings.Remove("amount");
        }
        ApplySmartHomeChoice(action, device, capability,
            operation == SmartHomeOperations.Fader ? knob ? VirtualDeckButton.DialControl : VirtualDeckButton.FaderControl : null);
    }

    private void SmartHomeOption_SelectionChanged(
        object sender,
        SelectionChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_updatingInspector || _populatingSmartHomePickers
            || SelectedAction() is not VirtualDeckAction action
            || SmartHomeOptionComboBox.SelectedValue is not string option)
        {
            return;
        }
        action.Settings["option"] = option;
        ApplyCurrentSmartHomeChoice(action);
    }

    private void SmartHomeAmount_TextChanged(object sender, TextChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_updatingInspector || _populatingSmartHomePickers
            || SelectedAction() is not VirtualDeckAction action
            || !double.TryParse(
                SmartHomeAmountTextBox.Text,
                NumberStyles.Float,
                CultureInfo.CurrentCulture,
                out double amount))
        {
            return;
        }
        action.Settings["amount"] = amount.ToString(CultureInfo.InvariantCulture);
        ApplyCurrentSmartHomeChoice(action);
    }

    private void ApplyCurrentSmartHomeChoice(VirtualDeckAction action)
    {
        action.Settings.TryGetValue("device", out string? deviceId);
        action.Settings.TryGetValue("capability", out string? capabilityId);
        SmartHomeDevice? device = deviceId == null ? null : SmartHome.Find(deviceId);
        SmartHomeCapability? capability = capabilityId == null
            ? null : device?.Capability(capabilityId);
        if (device != null && capability != null)
        {
            ApplySmartHomeChoice(action, device, capability);
        }
    }

    private void ApplySmartHomeChoice(
        VirtualDeckAction action,
        SmartHomeDevice device,
        SmartHomeCapability capability,
        string? control = null)
    {
        string operation = action.Settings.TryGetValue("operation", out string? stored)
            ? stored
            : SmartHomeOperations.DefaultFor(capability);
        action.Value = operation;
        bool ownsKey = StepOwnsKeyLook(action);
        string generatedTitle = capability.Control == SmartHomeControl.Toggle
            && capability.Id == SmartHomeCapabilities.PowerId
                ? device.Name
                : device.Name + " · " + CapabilityLabel(capability, device);
        if (ownsKey && (_selected!.Title == device.Name || _selected.Title == action.Settings.GetValueOrDefault("generatedTitle")))
            _selected.Title = generatedTitle;
        action.Settings["generatedTitle"] = generatedTitle;
        string generatedIcon = IconFor(device, capability);
        if (ownsKey && (_selected!.Icon == IconFor(device, Primary(device)!) || _selected.Icon == action.Settings.GetValueOrDefault("generatedIcon")))
            _selected.Icon = generatedIcon;
        action.Settings["generatedIcon"] = generatedIcon;
        if (!ownsKey)
        {
            SyncLegacyAction();
            RenderDeck();
            UpdateInspector();
            return;
        }
        _selected!.Toggle = capability.Control == SmartHomeControl.Toggle;
        bool fader = operation == SmartHomeOperations.Fader;
        string previousControl = _selected.Control;
        _selected.Control = fader
            ? control ?? (_selected.Control == VirtualDeckButton.DialControl ? VirtualDeckButton.DialControl : VirtualDeckButton.FaderControl)
            : capability.IsColour ? VirtualDeckButton.ColorControl : VirtualDeckButton.KeyControl;
        ConfigureSmartHomeColor(_selected, action, capability);
        KeepDialSquare(_selected);
        if (previousControl != _selected.Control
            && (fader && _selected.Control != VirtualDeckButton.DialControl || capability.IsColour)
            && _selected.ColumnSpan == 1 && _selected.RowSpan == 1)
        {
            int oldWidth = _selected.ColumnSpan, oldHeight = _selected.RowSpan;
            _selected.ColumnSpan = capability.IsColour ? 2 : 1;
            _selected.RowSpan = 2;
            if (_selected.Column + _selected.ColumnSpan > _layout.Columns
                || _selected.Row + _selected.RowSpan > _layout.Rows
                || Overlaps(_selected, _selected.Column, _selected.Row, _selected.ColumnSpan, _selected.RowSpan))
            {
                if (TryFindOpenPosition(_selected, out int column, out int row))
                    (_selected.Column, _selected.Row) = (column, row);
                else (_selected.ColumnSpan, _selected.RowSpan) = (oldWidth, oldHeight);
            }
        }
        SyncLegacyAction();
        RenderDeck();
        UpdateInspector();
    }

    private void AddLightMode_Click(object sender, RoutedEventArgs e)
    {
        if (_page == null || SelectedAction() is not VirtualDeckAction action
            || SmartHome.Find(Setting(action, "device")) is not { SupportsLightMode: true } device) return;
        VirtualDeckButton? existing = _page.Buttons.FirstOrDefault(key => key.Actions.Any(candidate =>
            candidate.Type == "smarthome" && Setting(candidate, "device") == device.Id
                && Setting(candidate, "capability") == SmartHomeCapabilities.LightModeId));
        if (existing != null)
        {
            _selected = existing;
            UpdateInspector();
            RenderDeck();
            return;
        }
        VirtualDeckButton? key = SmartHomeButton(SmartHomePrefix + device.Id + "#" + SmartHomeCapabilities.LightModeId);
        if (key == null) return;
        if (!TryFindOpenPosition(key, out int column, out int row))
        {
            ReportNoRoom(1, 1, occupied: false);
            return;
        }
        key.Title = LocalizationManager.Text("日光／彩光", "White / colour");
        key.Actions[0].Settings["generatedTitle"] = key.Title;
        key.Column = column;
        key.Row = row;
        _page.Buttons.Add(key);
        _selected = key;
        SelectSound(null);
        UpdateInspector();
        RenderDeck();
    }

    private void AppendSmartHomeLibrary()
    {
        _libraryActions = [.. _libraryActions, .. SmartHomeEntries()];
    }

    private void RefreshSmartHomeLabels()
    {
        if (SmartHomeScanButton == null || SmartHomeLibraryStatus == null)
        {
            return;
        }

        SmartHomeScanText.Text = _smartHomeScanning
            ? LocalizationManager.Text("掃描中…", "Scanning…")
            : LocalizationManager.Text("掃描", "Scan");
        SmartHomeScanButton.ToolTip = LocalizationManager.Text("掃描同一網路的裝置", "Scan for devices on this network");
        SmartHomeScanButton.IsEnabled = !_smartHomeScanning;

        if (SmartHomeAccountButton != null)
        {
            SmartHomeAccountText.Text = LocalizationManager.Text("管理", "Manage");
            SmartHomeAccountButton.ToolTip = LocalizationManager.Text("管理裝置與品牌帳號", "Manage devices and brand accounts");
            SmartHomeAccountButton.IsEnabled = !_smartHomeScanning;
        }

        int ready = _smartHomeDevices.Count(
            device => device.Readiness == SmartHomeReadiness.Ready);
        int pending = _smartHomeDevices.Count(
            device => device.Readiness == SmartHomeReadiness.NeedsCredential);

        if (_smartHomeDevices.Count == 0)
        {
            SmartHomeLibraryStatus.Text = LocalizationManager.Text(
                "尚未掃描",
                "No scan yet");
            return;
        }

        var lines = new List<string>
        {
            string.Format(
                CultureInfo.CurrentCulture,
                LocalizationManager.Text("{0} 台可用", "{0} ready"),
                ready),
        };
        if (pending > 0)
        {
            lines.Add(string.Format(
                CultureInfo.CurrentCulture,
                LocalizationManager.Text("{0} 台待設定", "{0} need setup"),
                pending));
        }
        SmartHomeLibraryStatus.Text = string.Join(
            " · ",
            lines);
    }

    private void SmartHomeAccount_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        var window = new SmartHomeSetupWindow { Owner = this };
        _ = window.ShowDialog();
        if (!window.Changed)
        {
            return;
        }

        _smartHomeDevices = SmartHome.Known;
        InitializeActionLibrary();
        RefreshSmartHomeLabels();
    }

    private async void SmartHomeScan_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_smartHomeScanning)
        {
            return;
        }

        _smartHomeScanning = true;
        RefreshSmartHomeLabels();
        try
        {
            using var window = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            _smartHomeDevices = await SmartHome.ScanAsync(window.Token)
                .ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            _ = MessageBox.Show(
                this,
                LocalizationManager.Text(
                    "掃描超過時間就停了。",
                    "The scan ran out of time."),
                LocalizationManager.Text("掃描", "Scan"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        catch (Exception error)
        {
            _ = MessageBox.Show(
                this,
                error.Message,
                LocalizationManager.Text("掃描", "Scan"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            _smartHomeScanning = false;
        }

        InitializeActionLibrary();
        RefreshSmartHomeLabels();
        SmartHomeDeckControls.Normalize(_layout);
        RenderDeck();
        UpdateInspector();
        ShowSmartHomeSummary();
    }

    private void ShowSmartHomeSummary()
    {
        if (_smartHomeDevices.Count == 0)
        {
            _ = MessageBox.Show(
                this,
                LocalizationManager.Text(
                    "這個網路上沒有找到任何智慧家庭裝置。",
                    "No smart home devices answered on this network."),
                LocalizationManager.Text("掃描結果", "Scan result"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var report = new System.Text.StringBuilder();
        foreach (IGrouping<SmartHomeReadiness, SmartHomeDevice> group in _smartHomeDevices
            .GroupBy(device => device.Readiness)
            .OrderBy(group => group.Key))
        {
            _ = report.AppendLine(Heading(group.Key));
            foreach (SmartHomeDevice device in group)
            {
                _ = report.AppendLine("    " + device.Name + "  —  " + device.Describe());
            }
            _ = report.AppendLine();
        }

        _ = MessageBox.Show(
            this,
            report.ToString().TrimEnd(),
            LocalizationManager.Text("掃描結果", "Scan result"),
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private static string Heading(SmartHomeReadiness readiness) => readiness switch
    {
        SmartHomeReadiness.Ready => LocalizationManager.Text(
            "可直接控制", "Ready to control"),
        SmartHomeReadiness.NeedsCredential => LocalizationManager.Text(
            "找到了，缺憑證", "Found, needs a key"),
        _ => LocalizationManager.Text("只認得出來", "Identified only"),
    };

    private VirtualDeckButton? SmartHomeButton(string libraryId)
    {
        bool dial = libraryId.StartsWith(
            SmartHomeDialPrefix,
            StringComparison.OrdinalIgnoreCase);
        if (!dial && !libraryId.StartsWith(
                SmartHomePrefix,
                StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string rest = libraryId[(dial
            ? SmartHomeDialPrefix.Length
            : SmartHomePrefix.Length)..];

        int hash = rest.IndexOf('#');
        string deviceId = hash < 0 ? rest : rest[..hash];
        string? chosen = null;
        string? capabilityId = null;
        if (hash >= 0)
        {
            string tail = rest[(hash + 1)..];
            capabilityId = tail;
            int equals = tail.IndexOf('=');
            if (equals >= 0)
            {
                capabilityId = tail[..equals];
                chosen = tail[(equals + 1)..];
            }
        }

        SmartHomeDevice? device = SmartHome.Find(deviceId);
        if (device == null)
        {
            return null;
        }

        SmartHomeCapability? capability = capabilityId == null
            ? Primary(device)
            : device.Capability(capabilityId);
        if (capability == null)
        {
            return null;
        }

        var action = new VirtualDeckAction
        {
            Type = "smarthome",
            Value = SmartHomeOperations.DefaultFor(capability),
        };
        action.Settings["device"] = deviceId;
        action.Settings["capability"] = capability.Id;
        action.Settings["operation"] = action.Value;
        if (chosen != null)
        {
            action.Settings["option"] = chosen;
        }

        if (capability.Consequential)
        {
            action.Press = VirtualDeckAction.LongPress;
        }

        string title = capability.Control == SmartHomeControl.Toggle
            && capability.Id == SmartHomeCapabilities.PowerId
                ? device.Name
                : device.Name + " · " + (chosen != null
                    ? capability.OptionLabel(chosen)
                    : CapabilityLabel(capability, device));
        action.Settings["generatedTitle"] = title;
        action.Settings["generatedIcon"] = IconFor(device, capability);

        var button = new VirtualDeckButton
        {
            Title = title,
            Icon = IconFor(device, capability),
            Action = action.Type,
            Value = action.Value,
            Color = VirtualDeckSettingsStore.SmartHomeInk,
            Toggle = capability.Control == SmartHomeControl.Toggle,
            Control = action.Value == SmartHomeOperations.Fader
                ? VirtualDeckButton.FaderControl
                : capability.IsColour ? VirtualDeckButton.ColorControl : VirtualDeckButton.KeyControl,
        };
        if (action.Value == SmartHomeOperations.Fader)
        {
            button.RowSpan = 2;
        }
        if (capability.IsColour) (button.ColumnSpan, button.RowSpan) = (2, 2);
        ConfigureSmartHomeColor(button, action, capability);
        button.Actions.Add(action);
        return button;
    }

    private static void ConfigureSmartHomeColor(VirtualDeckButton button,
        VirtualDeckAction action, SmartHomeCapability capability)
    {
        SmartHomeDeckControls.ConfigureColor(button, action, capability);
    }
}
