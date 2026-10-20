using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Text.Json;
using Microsoft.Win32;
using ScreenBridge.Host.SmartHome;
using ScreenBridge.Host.Input;
using ScreenBridge.Audio;

namespace ScreenBridge.App;

public partial class VirtualDeckEditor
{
    private static string SmartHomeActionGlyph(VirtualDeckAction action)
    {
        SmartHomeDevice? device = SmartHome.Find(Setting(action, "device"));
        SmartHomeCapability? capability = device?.Capability(Setting(action, "capability"));
        return VirtualDeckGlyphs.For(device != null && capability != null ? IconFor(device, capability) : "smarthome");
    }

    /// <summary>
    /// Puts the component library away, and brings it back.
    /// </summary>
    /// <remarks>
    /// The deck is what is being edited, so the panels around it are
    /// temporary. The panel's width and the handle's position animate on
    /// the same curve, which is what makes the handle read as part of the
    /// panel's edge instead of a button that teleports.
    /// </remarks>
    private bool _libraryShut;
    private EditorLibraryMotion? _libraryMotion;

    private void LibraryHandle_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        _libraryShut = !_libraryShut;
        if (_libraryShut && LibraryPanel.IsKeyboardFocusWithin) LibraryHandle.Focus();
        ShowLibrary(animate: true);
    }

    private void ShowLibrary(bool animate)
    {
        LibraryHandleGlyph.Data = Geometry.Parse(_libraryShut ? "M 1,1 L 9,9 L 1,17" : "M 9,1 L 1,9 L 9,17");
        LibraryPanel.IsEnabled = !_libraryShut;
        _libraryMotion ??= new EditorLibraryMotion(LibraryPanel, LibraryHandleOffset);
        _libraryMotion.SetOpen(!_libraryShut, animate);
    }

    private void GridDimensions_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => ApplyTypedGridDimensions();
    private void GridDimensions_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { ApplyTypedGridDimensions(); e.Handled = true; }
    }
    private void ApplyTypedGridDimensions()
    {
        if (_updatingGridSize || _updatingInspector) return;
        if (int.TryParse(ColumnCountTextBox.Text, out int columns) && int.TryParse(RowCountTextBox.Text, out int rows)
            && columns is >= 1 and <= VirtualDeckLayout.MaximumColumns && rows is >= 1 and <= VirtualDeckLayout.MaximumRows)
        { ApplyGrid(columns, rows); return; }
        // Anything that is not a grid this deck can have goes back to the
        // grid it has, rather than silently becoming something else.
        ShowGridDimensions();
    }

    private void ShowGridDimensions()
    {
        ColumnCountTextBox.Text = _layout.Columns.ToString(CultureInfo.InvariantCulture);
        RowCountTextBox.Text = _layout.Rows.ToString(CultureInfo.InvariantCulture);
    }

    private void UpdateConditionFields()
    {
        string condition = SelectedTag(ConditionComboBox, "always");
        ConditionValueTextBox.Visibility = condition is "processRunning" or "foregroundProcess" or "fileExists" ? Visibility.Visible : Visibility.Collapsed;
        InvertConditionCheckBox.Visibility = condition == "always" ? Visibility.Collapsed : Visibility.Visible;
        ConditionValueTextBox.ToolTip = condition == "fileExists" ? LocalizationManager.Text("檔案路徑", "File path") : LocalizationManager.Text("程式名稱", "Process name");
    }
    private static ActionChoice Choice(string value, string zh, string en) =>
        new(LocalizationManager.Text(zh, en), value);

    private static string CapabilityLabel(SmartHomeCapability capability, SmartHomeDevice? device = null)
    {
        string label = capability.IsColour ? LocalizationManager.Text("顏色", "Colour")
            : capability.IsColourTemperature ? LocalizationManager.Text("色溫", "Colour temperature")
            : capability.Id switch
            {
                "power" when device?.Has("position") == true || device?.Has("tilt") == true => LocalizationManager.Text("開合", "Open / close"),
                "power" => LocalizationManager.Text("電源", "Power"),
                "lightMode" => LocalizationManager.Text("日光／彩光", "White / colour"),
                "brightness" => LocalizationManager.Text("亮度", "Brightness"),
                "position" => LocalizationManager.Text("位置", "Position"),
                "tilt" => LocalizationManager.Text("角度", "Tilt"),
                "humidity" => LocalizationManager.Text("濕度", "Humidity"),
                "temperature" or "acTemperature" => LocalizationManager.Text("溫度", "Temperature"),
                "acMode" or "mode" => LocalizationManager.Text("模式", "Mode"),
                "acFan" or "fanSpeed" => LocalizationManager.Text("風速", "Fan speed"),
                "swing" => LocalizationManager.Text("擺動", "Swing"),
                "lock" => LocalizationManager.Text("上鎖", "Lock"), "unlock" => LocalizationManager.Text("解鎖", "Unlock"),
                "startClean" => LocalizationManager.Text("開始清掃", "Start cleaning"),
                "dock" => LocalizationManager.Text("回充電座", "Return to dock"),
                "pause" => LocalizationManager.Text("暫停", "Pause"), "stop" => LocalizationManager.Text("停止", "Stop"),
                "play" => LocalizationManager.Text("播放", "Play"),
                "battery" => LocalizationManager.Text("電量", "Battery"),
                "openState" => LocalizationManager.Text("門窗", "Contact"),
                "moveDetected" => LocalizationManager.Text("偵測到移動", "Motion"),
                "status" => LocalizationManager.Text("狀態", "Status"),
                "channelUp" => LocalizationManager.Text("下一台", "Channel up"),
                "channelDown" => LocalizationManager.Text("上一台", "Channel down"),
                "volumeUp" => LocalizationManager.Text("提高音量", "Volume up"),
                "volumeDown" => LocalizationManager.Text("降低音量", "Volume down"),
                "fanLow" => LocalizationManager.Text("弱風", "Low speed"),
                "fanMiddle" => LocalizationManager.Text("中風", "Medium speed"),
                "fanHigh" => LocalizationManager.Text("強風", "High speed"),
                _ => MiotNames.Property(capability.PropertyType) ?? capability.Name,
            };
        return capability.Unit is { Length: > 0 } unit ? label + " (" + unit + ")" : label;
    }

    private static string SmartHomeOptionLabelText(string label)
    {
        (string Zh, string En) pair = label.ToLowerInvariant() switch
        {
            "自動" or "auto" => ("自動", "Auto"), "一般" or "normal" => ("一般", "Normal"),
            "冷氣" or "cool" => ("冷氣", "Cool"), "除濕" or "dry" => ("除濕", "Dry"),
            "送風" or "fan" => ("送風", "Fan"), "暖氣" or "heat" => ("暖氣", "Heat"),
            "睡眠" or "sleep" => ("睡眠", "Sleep"), "強力" or "pet" => ("強力", "Pet"),
            "弱" or "low" => ("弱", "Low"), "中" or "medium" => ("中", "Medium"), "強" or "high" => ("強", "High"),
            "暖白" or "warm white" => ("暖白", "Warm white"), "白" or "white" => ("白", "White"),
            "冷白" or "cool white" => ("冷白", "Cool white"), "紅" or "red" => ("紅", "Red"),
            "橙" or "orange" => ("橙", "Orange"), "黃" or "yellow" => ("黃", "Yellow"),
            "綠" or "green" => ("綠", "Green"), "藍" or "blue" => ("藍", "Blue"),
            "紫" or "purple" => ("紫", "Purple"), "粉" or "pink" => ("粉", "Pink"),
            _ => (label, label),
        };
        return LocalizationManager.Text(pair.Zh, pair.En);
    }

    private void ButtonDimensions_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (!_updatingInspector) ApplyButtonDimensions();
    }

    private void ButtonDimensions_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { ApplyButtonDimensions(); e.Handled = true; }
        else if (e.Key == Key.Escape) { RefreshButtonSizeChoices(); e.Handled = true; }
    }

    private void ApplyButtonDimensions()
    {
        if (_selected == null || _updatingInspector) return;
        if (!int.TryParse(ButtonWidthTextBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int width)
            || !int.TryParse(ButtonHeightTextBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int height)
            || width < 1 || height < 1 || width > _layout.Columns || height > _layout.Rows)
        {
            ButtonSizeErrorText.Text = LocalizationManager.Text(
                $"寬度 1–{_layout.Columns}，高度 1–{_layout.Rows}。",
                $"Width: 1–{_layout.Columns}. Height: 1–{_layout.Rows}.");
            ButtonSizeErrorText.Visibility = Visibility.Visible;
            return;
        }
        int column = Math.Min(_selected.Column, _layout.Columns - width);
        int row = Math.Min(_selected.Row, _layout.Rows - height);
        if (Overlaps(_selected, column, row, width, height))
        {
            ButtonSizeErrorText.Text = LocalizationManager.Text("這個尺寸會與其他按鈕重疊。", "This size overlaps another control.");
            ButtonSizeErrorText.Visibility = Visibility.Visible;
            return;
        }
        _selected.Column = column;
        _selected.Row = row;
        _selected.ColumnSpan = width;
        _selected.RowSpan = height;
        RefreshButtonSizeChoices();
        RenderDeck();
    }

    private static string FriendlyIconName(string name)
    {
        (string Zh, string En) label = name.ToLowerInvariant() switch
        {
            "hotkey" => ("鍵盤", "Keyboard"), "switch" => ("切換", "Switch"),
            "smarthome" => ("燈泡", "Light bulb"), "smartplug" => ("插座", "Power socket"),
            "brightness" => ("亮度", "Brightness"), "lightmode" => ("日光／彩光", "White / colour"),
            "play" => ("播放", "Play"), "pause" => ("暫停", "Pause"), "stop" => ("停止", "Stop"),
            "previous" => ("上一首", "Previous"), "next" => ("下一首", "Next"),
            "volume" => ("音量", "Volume"), "volumeup" => ("提高音量", "Volume up"), "volumedown" => ("降低音量", "Volume down"),
            "mic" => ("麥克風", "Microphone"), "mute" => ("靜音", "Mute"),
            "folder" => ("資料夾", "Folder"), "launch" => ("程式", "Application"), "url" => ("網站", "Website"),
            "back" => ("返回", "Back"), "home" => ("首頁", "Home"), "text" => ("文字", "Text"),
            "monitor" or "gauge" => ("監控", "Monitor"), "desktop" => ("桌面", "Desktop"),
            "heart" => ("收藏", "Favourite"), "shuffle" => ("隨機播放", "Shuffle"), "repeat" => ("重複播放", "Repeat"),
            "power" => ("電源", "Power"), "lock" => ("鎖定", "Lock"), "settings" => ("設定", "Settings"),
            "windowmove" => ("視窗位置", "Window placement"), "windowhotkey" => ("視窗快捷鍵", "Window shortcut"),
            "audiodevice" => ("音訊裝置", "Audio device"), "appvolume" => ("應用程式音量", "App volume"),
            "sleep" => ("睡眠", "Sleep"), "restart" => ("重新啟動", "Restart"), "shutdown" => ("關機", "Shut down"),
            "signout" => ("登出", "Sign out"), "displayoff" => ("關閉螢幕", "Displays off"), "display" => ("螢幕配置", "Display layout"),
            "midi" => ("MIDI", "MIDI"), "script" => ("命令", "Command"), "plugin" => ("外掛", "Plugin"),
            "jump" => ("跳頁", "Jump to page"), "tasklist" => ("工作管理員", "Task Manager"),
            "cloud" => ("雲端", "Cloud"), "layers" => ("圖層", "Layers"), "record" => ("錄製", "Record"),
            "broadcast" => ("直播", "Broadcast"), "replay" => ("重播", "Replay"), "transition" => ("轉場", "Transition"),
            "micoff" => ("麥克風靜音", "Microphone muted"), "micon" => ("開啟麥克風", "Microphone on"),
            "memory" => ("記憶體", "Memory"), "spotifyvolume" => ("Spotify 音量", "Spotify volume"),
            "seekforward" or "spotifyseek" => ("快轉", "Seek forward"), "seekback" => ("倒轉", "Seek back"),
            "save" => ("儲存", "Save"), "scene" => ("場景", "Scene"), "preview" => ("預覽", "Preview"),
            "visibility" => ("可見狀態", "Visibility"), "filter" => ("濾鏡", "Filter"), "screenshot" => ("截圖", "Screenshot"),
            "marker" => ("標記", "Marker"), "camera" => ("攝影機", "Camera"), "screenshare" => ("分享畫面", "Share screen"),
            "disconnect" => ("中斷連線", "Disconnect"), "soundboard-play" => ("播放音效", "Play sound"),
            "soundboard-stop" => ("停止音效", "Stop sounds"), "chip" => ("晶片", "Chip"), "delay" => ("延遲", "Delay"),
            "close" => ("關閉", "Close"), "spotify" => ("Spotify", "Spotify"),
            "spotifylike" => ("Spotify 收藏", "Spotify favourites"), "spotifyshuffle" => ("隨機播放", "Shuffle"),
            "spotifylist" => ("播放清單", "Playlist"), "spotifynow" => ("目前播放", "Now playing"),
            "spotifyrepeat" => ("重複播放", "Repeat"), "repeatone" => ("單曲循環", "Repeat one"),
            _ => (name, string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? " " + c : c.ToString())))
        };
        return LocalizationManager.Text(label.Zh, label.En.Length > 0 ? char.ToUpperInvariant(label.En[0]) + label.En[1..] : name);
    }

    private void UpdateStructuredActionEditor(VirtualDeckAction? action)
    {
        StructuredActionPanel.Children.Clear();
        StructuredActionPanel.Visibility = Visibility.Collapsed;
        ControlOperationPanel.Visibility = Visibility.Collapsed;
        if (_selected?.Control == VirtualDeckButton.TrackListControl)
        {
            UpdateTrackListEditor();
            return;
        }
        bool continuous = _selected?.Control is VirtualDeckButton.ColorControl or VirtualDeckButton.FaderControl or VirtualDeckButton.DialControl;
        bool reading = action?.Type == "monitor" || (action?.Type == "smarthome" && action.Value == SmartHomeOperations.Display);
        ActiveColourRow.Visibility = _selected != null && VirtualDeckButtonSemantics.HasToggleState(_selected) ? Visibility.Visible : Visibility.Collapsed;
        AdvancedActionExpander.Visibility = reading && _selected?.Actions.Count == 1 ? Visibility.Collapsed : Visibility.Visible;
        if (action == null) return;
        if (continuous && action.Type is "appvolume" or "brightness" or "spotify" or "midi")
            ActionValueLabel.Visibility = ActionChoiceComboBox.Visibility = ActionValueTextBox.Visibility = Visibility.Collapsed;

        TextBlock Label(string zh, string en) => new() { Text = LocalizationManager.Text(zh, en),
            Foreground = (Brush)FindResource("MutedTextBrush"), FontSize = TextScale.Caption, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 5) };
        TextBox Field(string key, string zh, string en, string fallback = "", int? minimum = null, int? maximum = null, bool multiline = false)
        {
            if (!action.Settings.ContainsKey(key) && fallback.Length > 0) action.Settings[key] = fallback;
            StructuredActionPanel.Children.Add(Label(zh, en));
            var box = new TextBox { Name = "Setting_" + key, Text = Setting(action, key, fallback), AcceptsReturn = multiline,
                MinHeight = multiline ? 80 : 0, MaxLength = multiline ? 16384 : 512, TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap };
            box.TextChanged += (_, _) =>
            {
                if (_updatingInspector) return;
                if (minimum is int min && maximum is int max && (!int.TryParse(box.Text, out int number) || number < min || number > max))
                { box.BorderBrush = new SolidColorBrush(Color.FromRgb(255, 107, 118)); box.ToolTip = $"{min}–{max}"; return; }
                box.ClearValue(Control.BorderBrushProperty);
                action.Settings[key] = box.Text;
                SyncLegacyAction();
            };
            StructuredActionPanel.Children.Add(box);
            return box;
        }
        ComboBox Select(string key, string zh, string en, string fallback, params string[] choices)
        {
            if (!action.Settings.ContainsKey(key) && fallback.Length > 0) action.Settings[key] = fallback;
            StructuredActionPanel.Children.Add(Label(zh, en));
            var combo = new ComboBox { Name = "Setting_" + key, IsEditable = true, MinHeight = 36, Text = Setting(action, key, fallback), ItemsSource = choices.Distinct().ToArray() };
            combo.LostKeyboardFocus += (_, _) => { action.Settings[key] = combo.Text; SyncLegacyAction(); };
            combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is string value) { action.Settings[key] = value; SyncLegacyAction(); } };
            StructuredActionPanel.Children.Add(combo);
            return combo;
        }
        void SelectFixed(string key, string zh, string en, string fallback, params ActionChoice[] choices)
        {
            StructuredActionPanel.Children.Add(Label(zh, en));
            var combo = new ComboBox { Name = "Setting_" + key, MinHeight = 36, ItemsSource = choices,
                ItemTemplate = (DataTemplate)FindResource("VirtualDeckNameChoiceTemplate"), SelectedValuePath = nameof(ActionChoice.Value),
                SelectedValue = Setting(action, key, fallback) };
            combo.SelectionChanged += (_, _) =>
            {
                if (combo.SelectedValue is string value) { action.Settings[key] = value; SyncLegacyAction(); }
            };
            if (!action.Settings.ContainsKey(key)) action.Settings[key] = fallback;
            StructuredActionPanel.Children.Add(combo);
        }
        void HideSecond() => ActionValue2Label.Visibility = ActionValue2TextBox.Visibility = Visibility.Collapsed;

        switch (action.Type.ToLowerInvariant())
        {
            case "midi":
                if (!action.Settings.ContainsKey("first")) action.Settings["first"] = Setting(action,
                    action.Value == "cc" ? "controller" : action.Value == "program" ? "program" : "note", action.Value == "note" ? "60" : "0");
                if (!action.Settings.ContainsKey("second")) action.Settings["second"] = Setting(action, "velocity", Setting(action, "value", "127"));
                Select("port", "輸出埠", "Output port", "", MidiOutput.Ports().ToArray());
                Field("channel", "通道（1–16）", "Channel (1–16)", "1", 1, 16);
                Field("first", action.Value == "cc" ? "控制器（0–127）" : action.Value == "program" ? "音色（0–127）" : "音符（0–127）",
                    action.Value == "cc" ? "Controller (0–127)" : action.Value == "program" ? "Program (0–127)" : "Note (0–127)", action.Value == "note" ? "60" : "0", 0, 127);
                if (action.Value != "program" && !continuous) Field("second", "力度／數值（0–127）", "Velocity / value (0–127)", "127", 0, 127);
                break;
            case "appvolume":
                HideSecond();
                Select("app", "應用程式", "Application", "", AppVolume.Playing().ToArray());
                if (!continuous && action.Value == "set") Field("level", "音量（0–100）", "Volume (0–100)", "100", 0, 100);
                else if (action.Value is "up" or "down") Field("step", "每次調整（1–100）", "Step (1–100)", "10", 1, 100);
                break;
            case "brightness":
                HideSecond();
                if (!continuous && action.Value == "set") Field("level", "亮度（0–100）", "Brightness (0–100)", "50", 0, 100);
                break;
            case "spotify":
                if (continuous) HideSecond();
                break;
            case "windowmove":
            case "windowplace":
                HideSecond();
                Field("window", "目標視窗（留空＝目前視窗）", "Target window (blank = active window)");
                Field("display", "螢幕編號（0＝目前螢幕）", "Display number (0 = current display)", "0", 0, 128);
                if (action.Type == "windowplace") ActionHintText.Text = LocalizationManager.Text("以像素或百分比設定，例如 0%,0%,50%,100%。", "Use pixels or percentages, e.g. 0%,0%,50%,100%.");
                break;
            case "audiodevice":
                HideSecond();
                ActionValueLabel.Visibility = ActionValueTextBox.Visibility = Visibility.Collapsed;
                var endpoints = AudioEndpointCatalog.PlaybackDevices().Concat(AudioEndpointCatalog.RecordingDevices()).Select(d => d.Name).ToArray();
                var target = Select("selectedDevice", "音訊裝置", "Audio device", action.Value, endpoints);
                target.LostKeyboardFocus += (_, _) => { action.Value = target.Text; SyncLegacyAction(); };
                target.SelectionChanged += (_, _) => { if (target.SelectedItem is string value) { action.Value = value; SyncLegacyAction(); } };
                SelectFixed("direction", "裝置類型", "Device type", "playback",
                    Choice("playback", "播放", "Playback"), Choice("recording", "錄音", "Recording"));
                Select("alternate", "互切裝置（可留空）", "Alternate device (optional)", "", endpoints);
                break;
            case "script":
                SelectFixed("shell", "命令殼層", "Shell", "powershell",
                    Choice("powershell", "PowerShell", "PowerShell"), Choice("cmd", "命令提示字元", "Command Prompt"));
                var folder = Field("workingDirectory", "工作資料夾（可留空）", "Working directory (optional)");
                var browse = new Button { Content = LocalizationManager.Text("選擇資料夾…", "Choose folder…"), Style = (Style)FindResource("RoundedButton"), Margin = new Thickness(0, 6, 0, 0) };
                browse.Click += (_, _) => { var dialog = new OpenFolderDialog(); if (dialog.ShowDialog(this) == true) folder.Text = dialog.FolderName; };
                StructuredActionPanel.Children.Add(browse);
                break;
            case "http":
                if (action.Value.TrimStart().StartsWith('{'))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(action.Value);
                        foreach (JsonProperty property in doc.RootElement.EnumerateObject())
                        {
                            string name = property.Name.ToLowerInvariant();
                            if (name == "url")
                            {
                                bool previous = _updatingInspector; _updatingInspector = true;
                                action.Value = ActionValueTextBox.Text = property.Value.GetString() ?? "";
                                _updatingInspector = previous;
                                SyncLegacyAction();
                            }
                            else
                            {
                                string key = name == "contenttype" ? "contentType" : name;
                                if (!action.Settings.ContainsKey(key)) action.Settings[key] = property.Value.ValueKind == JsonValueKind.String
                                    ? property.Value.GetString()! : property.Value.GetRawText();
                            }
                        }
                    }
                    catch (JsonException) { }
                }
                SelectFixed("method", "方法", "Method", "GET",
                    new ActionChoice("GET", "GET"), new ActionChoice("POST", "POST"), new ActionChoice("PUT", "PUT"),
                    new ActionChoice("PATCH", "PATCH"), new ActionChoice("DELETE", "DELETE"));
                Field("body", "內容（可留空）", "Body (optional)", multiline: true);
                Field("contentType", "內容類型", "Content type", "application/json");
                Field("headers", "標頭（JSON，可留空）", "Headers (JSON, optional)", multiline: true);
                ActionHintText.Text = "";
                break;
        }
        StructuredActionPanel.Visibility = StructuredActionPanel.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateControlOperationEditor(action);
    }
}
